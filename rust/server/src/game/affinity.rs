use super::economy::{RuleViolation, check, numbers};
use super::progression::reward_pairs;
use super::*;
use rusqlite::params;
#[derive(Debug)]
struct AffinityError(i32);
impl std::fmt::Display for AffinityError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Affinity native error {}", self.0)
    }
}
impl std::error::Error for AffinityError {}
fn valid_date(s: &str) -> bool {
    s.len() == 10
        && s.is_ascii()
        && s.as_bytes()[4] == b'-'
        && s.as_bytes()[7] == b'-'
        && super::events::valid_day(&s.replace('-', ""))
}
impl Game {
    fn affinity_check(&self, condition: bool, suffix: &str) -> Result<()> {
        if condition {
            Ok(())
        } else {
            Err(AffinityError(
                self.catalog()
                    .code(&format!("ENM_TEXT_AFFINITY_{suffix}"))?,
            )
            .into())
        }
    }
    fn affinity_constant(&self, name: &str) -> Result<i64> {
        let key = i(&self.content.domain("affinity")["common_keys"], name);
        self.content
            .table("affinity", "p_affinitycommon")
            .iter()
            .find(|r| i(r, "Key") == key)
            .map(|r| i(r, "Value"))
            .context("Affinity constant missing")
    }
    fn affinity_level(&self, character: i64, level: i64) -> Result<&Value> {
        self.content
            .table("affinity", "p_affinitylevel")
            .iter()
            .find(|r| i(r, "CharacterID") == character && i(r, "Level") == level)
            .context("Affinity level missing")
    }
    fn affinity_daily(&self) -> Result<(String, i64)> {
        let day = super::gacha::day(crate::now() as i64, 0);
        let today = format!("{}-{}-{}", &day[..4], &day[4..6], &day[6..]);
        self.db()?.execute(
            "INSERT OR IGNORE INTO qy_affinity_day VALUES(?1,?2,0)",
            params![self.role()?, today],
        )?;
        let row = query(
            self.db()?,
            "SELECT day,used FROM qy_affinity_day WHERE role=?1",
            [self.role()?],
        )?
        .remove(0);
        let previous = row["day"]
            .as_str()
            .context("Stored affinity date missing")?;
        let used = i(&row, "used");
        ensure!(
            valid_date(previous)
                && (0..=self.affinity_constant("MaxGiftLimitAllCharacter")?).contains(&used),
            "Stored affinity daily quota invalid"
        );
        if today.as_str() > previous {
            self.db()?.execute(
                "UPDATE qy_affinity_day SET day=?1,used=0 WHERE role=?2",
                params![today, self.role()?],
            )?;
            Ok((today, 0))
        } else {
            Ok((previous.to_owned(), used))
        }
    }
    fn affinity_character(&self, uid: i64) -> Result<i64> {
        let row = query(
            self.db()?,
            "SELECT character FROM qy_character WHERE role=?1 AND instance=?2",
            params![self.role()?, uid],
        )?;
        let id = row.first().map_or(0, |r| i(r, "character"));
        self.affinity_check(
            numbers(self.content.domain("affinity"), "characters").contains(&id),
            "INVALID_CHARUID",
        )?;
        Ok(id)
    }
    fn affinity_unlocked(&self, character: i64, level: i64, field: &str) -> HashSet<i64> {
        self.content
            .table("affinity", "p_affinitylevel")
            .iter()
            .filter(|r| i(r, "CharacterID") == character && i(r, "Level") <= level)
            .flat_map(|r| numbers(r, field))
            .collect()
    }
    fn affinity_validate_reads(&self, data: &Value, character: i64) -> Result<()> {
        let red = &data["red_point_info"];
        let stage = i(self.affinity_level(character, i(data, "level"))?, "Stage");
        ensure!(
            (0..=stage).contains(&i(red, "read_stage"))
                && i(data, "assistant_pos") == 0
                && i(data, "cover_photo_id") == 0
                && rows(data, "unlocked_memoir_photos").is_empty()
                && rows(data, "completed_date_task_ids").is_empty()
                && [
                    "completed_couple_action_ids",
                    "read_memoir_photos",
                    "read_memoir_events"
                ]
                .iter()
                .all(|k| rows(red, k).is_empty()),
            "Stored affinity contains unsupported progress"
        );
        for (field, authored) in [
            ("read_intel_ids", "UnlockIntel"),
            ("read_voice_ids", "UnlockVoices"),
        ] {
            let ids = numbers(red, field);
            let allowed = self.affinity_unlocked(character, i(data, "level"), authored);
            ensure!(
                ids.len() <= 4096
                    && ids.iter().collect::<HashSet<_>>().len() == ids.len()
                    && ids.iter().all(|id| allowed.contains(id)),
                "Stored affinity read identity locked"
            );
        }
        Ok(())
    }
    fn affinity_read(&self, uid: i64) -> Result<Value> {
        let character = self.affinity_character(uid)?;
        let (day, _) = self.affinity_daily()?;
        let first = json!({"char_uid":uid,"level":1,"exp":0,"claimed_reward_level":0,"total_gift_count":0,"red_point_info":{}});
        self.db()?.execute(
            "INSERT OR IGNORE INTO qy_affinity VALUES(?1,?2,?3,?4,0,0)",
            params![
                self.role()?,
                uid,
                self.catalog().encode("msg.AffinityInfo", &first)?,
                day
            ],
        )?;
        let row = query(
            self.db()?,
            "SELECT data,day,used,gift_exp FROM qy_affinity WHERE role=?1 AND uid=?2",
            params![self.role()?, uid],
        )?
        .remove(0);
        let mut data = self
            .catalog()
            .decode("msg.AffinityInfo", &blob(&row["data"])?)?;
        let definition = self.affinity_level(character, i(&data, "level"))?;
        let previous = row["day"]
            .as_str()
            .context("Stored affinity date missing")?;
        let limit = self.affinity_constant("MaxGiftLimitPerCharacter")?;
        ensure!(
            i(&data, "char_uid") == uid
                && i(&data, "exp") >= 0
                && if i(definition, "Exp") == 0 {
                    i(&data, "exp") == 0
                } else {
                    i(&data, "exp") < i(definition, "Exp")
                },
            "Stored affinity level invalid"
        );
        ensure!(
            (0..=i(&data, "level")).contains(&i(&data, "claimed_reward_level"))
                && i(&data, "total_gift_count") >= 0
                && (0..=limit).contains(&i(&row, "used"))
                && (0..self.affinity_constant("ReturnGiftAffinityThreshold")?)
                    .contains(&i(&row, "gift_exp"))
                && valid_date(previous)
                && previous <= day.as_str(),
            "Stored affinity quota invalid"
        );
        self.affinity_validate_reads(&data, character)?;
        let mut used = i(&row, "used");
        if previous != day {
            self.db()?.execute(
                "UPDATE qy_affinity SET day=?1,used=0 WHERE role=?2 AND uid=?3",
                params![day, self.role()?, uid],
            )?;
            used = 0;
        }
        data["remaining_day_gift_cnt"] = json!(limit - used);
        data["remaining_extra_day_gift_cnt"] = json!(0);
        Ok(data)
    }
    fn affinity_save(&self, data: &Value) -> Result<()> {
        self.db()?.execute(
            "UPDATE qy_affinity SET data=?1 WHERE role=?2 AND uid=?3",
            params![
                self.catalog().encode("msg.AffinityInfo", data)?,
                self.role()?,
                i(data, "char_uid")
            ],
        )?;
        Ok(())
    }
    fn affinity_quotas(&self) -> Result<Vec<Value>> {
        let rows = query(
            self.db()?,
            "SELECT type,task,action,character,remaining,given FROM qy_affinity_task_gift WHERE role=?1 ORDER BY type,task,action LIMIT 4097",
            [self.role()?],
        )?;
        ensure!(rows.len() <= 4096, "Affinity quota count exceeds bound");
        for r in &rows {
            let expected_character = i(r, "character").to_string();
            let expected_count = (i(r, "remaining") + i(r, "given")).to_string();
            let action = self
                .content
                .actions
                .get(&(i(r, "type"), i(r, "action")))
                .context("Stored quota action missing")?;
            ensure!(
                i(action, "server_target_type") == 53
                    && self
                        .content
                        .steps
                        .get(&(i(r, "type"), i(action, "origin_step")))
                        .is_some_and(|s| i(s, "origin_task_id") == i(r, "task"))
                    && numbers(self.content.domain("affinity"), "characters")
                        .contains(&i(r, "character"))
                    && action["server_param1"].as_str() == Some(expected_character.as_str())
                    && i(r, "remaining") >= 0
                    && i(r, "given") >= 0
                    && action["server_param2"].as_str() == Some(expected_count.as_str()),
                "Stored quota differs from authored action"
            );
        }
        Ok(rows)
    }
    fn affinity_snapshot(&self) -> Result<Value> {
        let mut owned = Vec::new();
        let characters = numbers(self.content.domain("affinity"), "characters");
        for c in self.characters()?.iter().take(257) {
            if characters.contains(&i(c, "character_id")) {
                owned.push(self.affinity_read(i(c, "inst_id"))?);
            }
        }
        let mut quotas = std::collections::BTreeMap::new();
        for r in self.affinity_quotas()? {
            *quotas.entry(i(&r, "character")).or_insert(0i64) += i(&r, "remaining");
        }
        Ok(
            json!({"affinity_list":owned,"total_remaining_day_gift_cnt":self.affinity_constant("MaxGiftLimitAllCharacter")?-self.affinity_daily()?.1,"task_gift_quota_list":quotas.iter().map(|(id,count)|json!({"char_id":id,"cnt":count})).collect::<Vec<_>>(),"daily_invite_remaining_cnt":0}),
        )
    }
    pub(super) fn affinity_grant_quota(
        &self,
        kind: i64,
        task: i64,
        action: &Value,
    ) -> Result<Vec<Envelope>> {
        let character =
            super::quest_actions::positive(action["server_param1"].as_str().unwrap_or(""))?;
        let count = super::quest_actions::positive(action["server_param2"].as_str().unwrap_or(""))?;
        check(
            numbers(self.content.domain("affinity"), "characters").contains(&character)
                && (1..=100).contains(&count)
                && i(action, "server_target_type") == 53
                && self
                    .content
                    .steps
                    .get(&(kind, i(action, "origin_step")))
                    .is_some_and(|s| i(s, "origin_task_id") == task),
            "Authored affinity quota invalid",
        )?;
        let changed = self.db()?.execute(
            "INSERT OR IGNORE INTO qy_affinity_task_gift VALUES(?1,?2,?3,?4,?5,?6,0)",
            params![self.role()?, kind, task, i(action, "ID"), character, count],
        )?;
        self.affinity_quotas()?;
        Ok(if changed == 0 {
            vec![]
        } else {
            vec![self.r("SC_AFFINITY_INFO_UPDATE_NTF", self.affinity_snapshot()?)?]
        })
    }
    pub(super) fn affinity_has_gift(&self, kind: i64, task: i64, character: i64) -> Result<bool> {
        Ok(self.affinity_quotas()?.iter().any(|r| {
            i(r, "type") == kind
                && i(r, "task") == task
                && i(r, "character") == character
                && i(r, "given") > 0
        }))
    }
    pub(super) fn affinity(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if !matches!(
            name,
            "CS_REQ_AFFINITY_INFO"
                | "CS_REQ_AFFINITY_GIFT"
                | "CS_REQ_AFFINITY_REWARD"
                | "CS_REQ_AFFINITY_READ_STAGE"
                | "CS_REQ_AFFINITY_READ_INTEL"
                | "CS_REQ_AFFINITY_READ_VOICE"
        ) {
            return Ok(None);
        }
        let response = name.replacen("CS_REQ_", "SC_RES_", 1);
        let result=self.economic_tx(||{
            if name=="CS_REQ_AFFINITY_INFO"{let mut data=self.affinity_snapshot()?;data["result"]=json!(0);return Ok(vec![self.r(&response,data)?])}
            let uid=i(r,"char_uid");let character=self.affinity_character(uid)?;let mut data=self.affinity_read(uid)?;
            if name=="CS_REQ_AFFINITY_REWARD"{let claimed=i(&data,"claimed_reward_level");self.affinity_check(claimed<i(&data,"level"),"ALREADY_CLAIMED")?;let mut rewards=Vec::new();for level in claimed+1..=i(&data,"level"){rewards.extend(reward_pairs(self.affinity_level(character,level)?,"Reward")?);}let mut changes=Vec::new();for chunk in rewards.chunks(128){changes.extend(self.grant_assets(chunk,&format!("affinity-level-reward:{uid}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TASK_ACTION_ADD")?)?);}data["claimed_reward_level"]=data["level"].clone();self.affinity_save(&data)?;let mut out=vec![self.r(&response,json!({"result":0,"affinity_info":data,"items":rewards.iter().map(|(id,count)|json!({"item_id":id,"count":count})).collect::<Vec<_>>()}))?];out.extend(changes);return Ok(out)}
            if name!="CS_REQ_AFFINITY_GIFT"{let mut result=json!({"result":0,"char_uid":uid});let mut red=data.get("red_point_info").filter(|v|v.is_object()).cloned().unwrap_or_else(||json!({}));if name=="CS_REQ_AFFINITY_READ_STAGE"{let stage=i(r,"read_stage");check((0..=i(self.affinity_level(character,i(&data,"level"))?,"Stage")).contains(&stage),"Affinity stage locked")?;red["read_stage"]=json!(stage.max(i(&red,"read_stage")));result["read_stage"]=red["read_stage"].clone();}else{let intel=name=="CS_REQ_AFFINITY_READ_INTEL";let field=if intel{"read_intel_ids"}else{"read_voice_ids"};let ids=numbers(r,if intel{"intel_ids"}else{"voice_ids"});let allowed=self.affinity_unlocked(character,i(&data,"level"),if intel{"UnlockIntel"}else{"UnlockVoices"});check(ids.len()<=256&&ids.iter().collect::<HashSet<_>>().len()==ids.len()&&ids.iter().all(|id|allowed.contains(id)),"Affinity read identities invalid or locked")?;let mut all=numbers(&red,field);all.extend(ids);all.sort_unstable();all.dedup();red[field]=json!(all);result[field]=red[field].clone();}data["red_point_info"]=red;self.affinity_validate_reads(&data,character)?;self.affinity_save(&data)?;return Ok(vec![self.r(&response,result)?])}
            check(r["is_invite"]!=true,"Affinity invite session unavailable")?;let items=rows(r,"items");check((1..=128).contains(&items.len())&&items.iter().map(|r|i(r,"item_id")).collect::<HashSet<_>>().len()==items.len(),"Invalid gift list")?;let mut count=0i64;let mut gain=0i64;for item in items{let quantity=i(item,"count");let d=self.content.row("affinity","p_affinitygift",i(item,"item_id"));check((1..=10000).contains(&quantity)&&d.is_some(),"Gift identity or quantity invalid")?;let d=d.unwrap();let limits=numbers(d,"LimitCharacters");self.affinity_check(limits.is_empty()||limits.contains(&character),"GIFT_CHARACTER_LIMITED")?;count=count.checked_add(quantity).context("Gift count overflow")?;let unit=i(d,"BasicValue")+if numbers(d,"PreferCharacters").contains(&character){i(d,"ExtraValue")}else{0};gain=gain.checked_add(unit.checked_mul(quantity).context("Gift gain overflow")?).context("Gift gain sum overflow")?;}
            let quota=self.affinity_quotas()?.into_iter().filter(|r|i(r,"character")==character&&i(r,"remaining")>0).collect::<Vec<_>>();let free=count.min(quota.iter().map(|r|i(r,"remaining")).sum());let normal=count-free;let (_,used)=self.affinity_daily()?;self.affinity_check(normal<=self.affinity_constant("MaxGiftLimitAllCharacter")?-used,"NOT_ENOUGH_TOTAL_GIFT_CNT")?;self.affinity_check(normal<=i(&data,"remaining_day_gift_cnt"),"NOT_ENOUGH_GIFT_CNT")?;let old:i64=self.db()?.query_row("SELECT gift_exp FROM qy_affinity WHERE role=?1 AND uid=?2",params![self.role()?,uid],|r|r.get(0))?;check(old.checked_add(gain).is_some_and(|n|n<self.affinity_constant("ReturnGiftAffinityThreshold").unwrap_or(0)),"Unresolved return-gift threshold")?;
            let mut level=i(&data,"level");let mut exp=i(&data,"exp").checked_add(gain).context("Affinity experience overflow")?;for _ in 0..256{let d=self.affinity_level(character,level)?;let required=i(d,"Exp");self.affinity_check(required>0,"STAGE_MAX_LEVEL")?;if exp<required{break}self.affinity_check(i(d,"BreakTaskId")==0&&self.affinity_level(character,level+1).is_ok(),"STAGE_MAX_LEVEL")?;exp-=required;level+=1;if i(self.affinity_level(character,level)?,"Exp")==0{exp=0;break}}
            let changes=self.exchange(&items.iter().map(|r|(i(r,"item_id"),i(r,"count"))).collect::<Vec<_>>(),&[],&format!("affinity-gift:{uid}"),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TASK_ACTION_COST")?)?;let mut remaining=free;for q in quota{let amount=remaining.min(i(&q,"remaining"));if amount==0{break}self.db()?.execute("UPDATE qy_affinity_task_gift SET remaining=remaining-?1,given=given+?1 WHERE role=?2 AND type=?3 AND task=?4 AND action=?5",params![amount,self.role()?,i(&q,"type"),i(&q,"task"),i(&q,"action")])?;remaining-=amount;}
            data["level"]=json!(level);data["exp"]=json!(exp);data["total_gift_count"]=json!(i(&data,"total_gift_count").checked_add(count).context("Gift lifetime count overflow")?);self.affinity_save(&data)?;self.db()?.execute("UPDATE qy_affinity SET used=used+?1,gift_exp=gift_exp+?2 WHERE role=?3 AND uid=?4",params![normal,gain,self.role()?,uid])?;self.db()?.execute("UPDATE qy_affinity_day SET used=used+?1 WHERE role=?2",params![normal,self.role()?])?;let after=self.affinity_read(uid)?;let task_count:i64=self.affinity_quotas()?.iter().filter(|r|i(r,"character")==character).map(|r|i(r,"remaining")).sum();let mut out=vec![self.r(&response,json!({"result":0,"affinity_info":after,"total_remaining_day_gift_cnt":self.affinity_constant("MaxGiftLimitAllCharacter")?-self.affinity_daily()?.1,"items":[],"task_gift_cnt":task_count}))?];out.extend(changes);Ok(out)
        });
        let output = match result {
            Ok(v) => v,
            Err(e) if e.downcast_ref::<AffinityError>().is_some() => vec![self.r(
                &response,
                json!({"result":e.downcast_ref::<AffinityError>().unwrap().0}),
            )?],
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                tracing::warn!(event="AFFINITY_OPERATION_REJECTED",operation=name,reason=%e);
                vec![self.r(
                    &response,
                    json!({"result":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}),
                )?]
            }
            Err(e) => return Err(e),
        };
        Ok(Some(output))
    }
}
