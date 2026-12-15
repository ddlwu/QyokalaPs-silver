use super::economy::{RuleViolation, check, numbers};
use super::progression::reward_pairs;
use super::*;
use rusqlite::params;
fn same_items(a: &[Value], b: &[Value]) -> bool {
    fn normal(v: &[Value]) -> Option<Vec<(i64, i64)>> {
        if v.len() > 128 {
            return None;
        }
        let mut out = v
            .iter()
            .map(|v| (i(v, "item_id"), i(v, "count")))
            .collect::<Vec<_>>();
        if out.iter().any(|(id, n)| *id <= 0 || *n <= 0)
            || out.iter().map(|(id, _)| *id).collect::<HashSet<_>>().len() != out.len()
        {
            return None;
        }
        out.sort_unstable();
        Some(out)
    }
    normal(a).zip(normal(b)).is_some_and(|(a, b)| a == b)
}
impl Game {
    fn letter_state(&self, s: &str) -> Result<i64> {
        Ok(i64::from(self.content.enum_value(
            "EnmLetterState",
            &format!("ENM_LETTER_STATE_{s}"),
        )?))
    }
    fn letter_definition(&self, id: i64) -> Result<&Value> {
        rows(self.content.domain("quest_letters"), "letters")
            .iter()
            .find(|r| i(r, "ID") == id)
            .ok_or_else(|| RuleViolation("Authored letter unavailable".into()).into())
    }
    fn letter_option(&self, template: i64, option: i64) -> Option<&Value> {
        rows(self.content.domain("quest_letters"), "options")
            .iter()
            .find(|r| i(r, "TempId") == template && i(r, "OptionId") == option)
    }
    fn letter_owned(&self, id: i64) -> Result<Option<Value>> {
        let definition = self.letter_definition(id)?;
        let rows = query(
            self.db()?,
            "SELECT data FROM qy_letter WHERE role=?1 AND id=?2",
            params![self.role()?, id],
        )?;
        let Some(row) = rows.first() else {
            return Ok(None);
        };
        let data = self
            .catalog()
            .decode("msg.LetterData", &blob(&row["data"])?)?;
        let state = i(&data, "state");
        let unread = self.letter_state("UNREAD")?;
        let read = self.letter_state("READ")?;
        let replied = self.letter_state("REPLIED")?;
        ensure!(
            i(&data, "id") == id
                && (unread..=replied).contains(&state)
                && ["recv_time", "read_time", "reply_time"]
                    .iter()
                    .all(|key| (0..=i64::from(u32::MAX)).contains(&i(&data, key)))
                && (i(&data, "read_time") == 0 || i(&data, "read_time") >= i(&data, "recv_time"))
                && (i(&data, "reply_time") == 0 || i(&data, "reply_time") >= i(&data, "read_time")),
            "Stored letter state invalid"
        );
        ensure!(
            !(state == unread && (i(&data, "read_time") != 0 || i(&data, "reply_time") != 0)
                || state >= read && i(&data, "read_time") == 0
                || state != replied
                    && (i(&data, "option_id") != 0
                        || !rows_of(&data, "commit_items").is_empty()
                        || i(&data, "reply_time") != 0)
                || data["is_rewarded"] == true
                    && (state < read || rows_of(definition, "Reward").is_empty())),
            "Stored letter fields contradict state"
        );
        if state == replied {
            let option = self
                .letter_option(i(definition, "ReplyTemp"), i(&data, "option_id"))
                .context("Stored letter option unavailable")?;
            let expected = reward_pairs(option, "CommitItem")?
                .iter()
                .map(|(id, count)| json!({"item_id":id,"count":count}))
                .collect::<Vec<_>>();
            ensure!(
                i(&data, "reply_time") > 0
                    && (i(option, "OptionType") != 1 || rows_of(&data, "commit_items").is_empty())
                    && (i(option, "OptionType") != 2
                        || same_items(rows_of(&data, "commit_items"), &expected)),
                "Stored reply differs from authored option"
            );
        }
        Ok(Some(data))
    }
    fn save_letter(&self, data: &Value) -> Result<()> {
        self.db()?.execute("INSERT INTO qy_letter VALUES(?1,?2,?3) ON CONFLICT(role,id) DO UPDATE SET data=excluded.data",params![self.role()?,i(data,"id"),self.catalog().encode("msg.LetterData",data)?])?;
        Ok(())
    }
    pub(super) fn letter_condition(&self, id: i64, option: Option<i64>) -> Result<bool> {
        let d = self.letter_definition(id)?;
        if let Some(id) = option {
            check(
                id == 0 || self.letter_option(i(d, "ReplyTemp"), id).is_some(),
                "Letter condition option unavailable",
            )?;
        }
        let state = self.letter_owned(id)?;
        Ok(if let Some(option) = option {
            state.is_some_and(|s| {
                i(&s, "state") == self.letter_state("REPLIED").unwrap_or(-1)
                    && (option == 0 || i(&s, "option_id") == option)
            })
        } else {
            state.is_some_and(|s| i(&s, "state") >= self.letter_state("READ").unwrap_or(i64::MAX))
        })
    }
    pub(super) fn deliver_letters(&self) -> Result<Vec<Envelope>> {
        let received = query(
            self.db()?,
            "SELECT id FROM qy_letter WHERE role=?1 LIMIT 4097",
            [self.role()?],
        )?;
        let tasks = query(
            self.db()?,
            "SELECT type,task FROM offline_quest WHERE role=?1 LIMIT 2049",
            [self.role()?],
        )?;
        ensure!(
            received.len() <= 4096 && tasks.len() <= 2048,
            "Letter trigger state exceeds bound"
        );
        let mut out = Vec::new();
        for d in rows(self.content.domain("quest_letters"), "letters")
            .iter()
            .filter(|r| i(r, "Event") == 3 && i(r, "Delay") == 0)
        {
            let args = numbers(d, "TriggerIntArgs");
            let id = i(d, "ID");
            if args.len() != 2
                || !tasks
                    .iter()
                    .any(|r| i(r, "type") == args[0] && i(r, "task") == args[1])
                || received.iter().any(|r| i(r, "id") == id)
            {
                continue;
            }
            let data =
                json!({"id":id,"state":self.letter_state("UNREAD")?,"recv_time":crate::now()});
            self.save_letter(&data)?;
            out.push(self.r("SC_LETTER_RECV_NTF", json!({"letter_data":data}))?);
        }
        Ok(out)
    }
    pub(super) fn letters(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if !matches!(
            name,
            "CS_LETTER_ALL_REQ"
                | "CS_LETTER_READ_REQ"
                | "CS_LETTER_REPLY_REQ"
                | "CS_LETTER_GET_REWARD_REQ"
                | "CS_LETTER_MARK_PAGE_OPENED_REQ"
        ) {
            return Ok(None);
        }
        let mut notifications = self.deliver_letters()?;
        let response = name.replacen("CS_", "SC_", 1).replace("_REQ", "_RSP");
        let id = i(r, "letter_id");
        if name == "CS_LETTER_ALL_REQ" {
            let data = query(
                self.db()?,
                "SELECT id FROM qy_letter WHERE role=?1 ORDER BY id LIMIT 4097",
                [self.role()?],
            )?;
            ensure!(data.len() <= 4096, "Stored letter count exceeds bound");
            let owned = data
                .iter()
                .map(|r| self.letter_owned(i(r, "id"))?.context("Letter disappeared"))
                .collect::<Result<Vec<_>>>()?;
            return Ok(Some(vec![self.r(&response,json!({"result":0,"letter_datas":owned,"has_opened_page":!self.feature_bytes(&format!("letter_page_{}",self.role()?))?.is_empty()}))?]));
        }
        if name == "CS_LETTER_MARK_PAGE_OPENED_REQ" {
            self.set_feature_bytes(&format!("letter_page_{}", self.role()?), &[1])?;
            let mut out = vec![self.r(&response, json!({"result":0}))?];
            out.extend(notifications);
            return Ok(Some(out));
        }
        let code;
        let mut reply = json!({"result":0,"letter_id":id});
        let definition = self.letter_definition(id);
        if definition.is_err() {
            code = self.catalog().code("ENM_TEXT_LETTER_NOT_EXIST")?;
        } else if let Some(mut owned) = self.letter_owned(id)? {
            let definition = definition?;
            let result =
                self.economic_tx(|| {
                    let mut changes = Vec::new();
                    let mut error = 0;
                    let mut denied = |suffix: &str| -> Result<()> {
                        error = self.catalog().code(&format!("ENM_TEXT_LETTER_{suffix}"))?;
                        Ok(())
                    };
                    if name == "CS_LETTER_READ_REQ" {
                        if i(&owned, "state") == self.letter_state("UNREAD")? {
                            owned["state"] = json!(self.letter_state("READ")?);
                            owned["read_time"] =
                                json!((crate::now() as i64).max(i(&owned, "recv_time")));
                            self.save_letter(&owned)?;
                        }
                    } else if name == "CS_LETTER_REPLY_REQ" {
                        let option = i(r, "option_id");
                        let items = rows(r, "commit_items");
                        if let Some(d) = self.letter_option(i(definition, "ReplyTemp"), option) {
                            if i(&owned, "state") == self.letter_state("REPLIED")? {
                                if i(&owned, "option_id") != option
                                    || !same_items(items, rows(&owned, "commit_items"))
                                {
                                    denied("ALREADY_REPLIED")?;
                                }
                            } else if i(&owned, "state") != self.letter_state("READ")? {
                                error = self.invalid()?;
                            } else {
                                check(
                                    i(d, "OptionType") != 3 && [0, 2].contains(&i(d, "Event")),
                                    "Letter affinity/trigger behavior unavailable",
                                )?;
                                let expected = reward_pairs(d, "CommitItem")?;
                                let view = expected
                                    .iter()
                                    .map(|(id, count)| json!({"item_id":id,"count":count}))
                                    .collect::<Vec<_>>();
                                if i(d, "OptionType") == 1 && !items.is_empty()
                                    || i(d, "OptionType") == 2 && !same_items(items, &view)
                                {
                                    denied("NOT_ALLOW_ITEM")?;
                                } else {
                                    if !expected.is_empty() {
                                        changes.extend(self.exchange(
                                            &expected,
                                            &[],
                                            &format!("letter-reply:{id}:{option}"),
                                            self.content.enum_value(
                                                "EnmItemReason",
                                                "ENM_ITEM_CHANGE_TASK_ACTION_COST",
                                            )?,
                                        )?);
                                    }
                                    if i(d, "Event") == 2 {
                                        let args = numbers(d, "TriggerIntArgs");
                                        check(args.len() == 2, "Letter quest trigger unavailable")?;
                                        if self.quest(args[0], args[1])?.is_none() {
                                            changes.push(self.quest_notification(
                                                self.quest_begin(args[0], args[1])?,
                                                "ETASK_ACTION_UPDATE_TYPE_NEW",
                                            )?);
                                        }
                                    }
                                    owned["state"] = json!(self.letter_state("REPLIED")?);
                                    owned["reply_time"] =
                                        json!((crate::now() as i64).max(i(&owned, "read_time")));
                                    owned["option_id"] = json!(option);
                                    owned["commit_items"] = json!(items);
                                    self.save_letter(&owned)?;
                                }
                            }
                        } else {
                            denied("OPTION_NOT_EXIST")?;
                        }
                    } else {
                        let rewards = reward_pairs(definition, "Reward")?;
                        if rewards.is_empty() {
                            denied("NOT_EXIST_REWARD")?;
                        } else if owned["is_rewarded"] == true {
                        } else if i(&owned, "state") < self.letter_state("READ")? {
                            error = self.invalid()?;
                        } else if i(definition, "ReplyTemp") != 0
                            && i(&owned, "state") != self.letter_state("REPLIED")?
                        {
                            denied("NOT_REPLIED")?;
                        } else {
                            changes.extend(self.exchange(
                                &[],
                                &rewards,
                                &format!("letter-reward:{id}"),
                                self.content.enum_value(
                                    "EnmItemReason",
                                    "ENM_ITEM_CHANGE_TASK_ACTION_ADD",
                                )?,
                            )?);
                            owned["is_rewarded"] = json!(true);
                            self.save_letter(&owned)?;
                        }
                    }
                    Ok((error, changes))
                });
            match result {
                Ok((e, changes)) => {
                    code = e;
                    if code == 0 {
                        notifications.extend(changes);
                    }
                }
                Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                    code = self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?;
                    tracing::warn!(event="LETTER_OPERATION_PENDING",letter_id=id,reason=%e);
                }
                Err(e) => return Err(e),
            }
            if name == "CS_LETTER_REPLY_REQ" {
                reply["letter_data"] = self.letter_owned(id)?.context("Letter disappeared")?;
            }
        } else {
            code = self.catalog().code("ENM_TEXT_LETTER_NOT_RECV")?;
        }
        reply["result"] = json!(code);
        let mut out = vec![self.r(&response, reply)?];
        out.extend(notifications);
        Ok(Some(out))
    }
}
fn rows_of<'a>(v: &'a Value, key: &str) -> &'a [Value] {
    rows(v, key)
}
