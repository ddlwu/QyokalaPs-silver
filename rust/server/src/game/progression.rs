use super::economy::{check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn has_unlock(&self, kind: &str, id: i64) -> Result<bool> {
        Ok(!query(
            self.db()?,
            "SELECT 1 AS present FROM qy_unlock WHERE role=?1 AND kind=?2 AND id=?3",
            params![self.role()?, kind, id],
        )?
        .is_empty())
    }
    pub(super) fn unlock(&self, kind: &str, id: i64) -> Result<bool> {
        Ok(self.db()?.execute(
            "INSERT OR IGNORE INTO qy_unlock VALUES(?1,?2,?3)",
            params![self.role()?, kind, id],
        )? == 1)
    }
    pub(super) fn exchange(
        &self,
        costs: &[(i64, i64)],
        rewards: &[(i64, i64)],
        source: &str,
        reason: i32,
    ) -> Result<Vec<Envelope>> {
        check(
            costs.len() <= 128 && rewards.len() <= 128,
            "Exchange exceeds bound",
        )?;
        self.economic_tx(|| {
            let mut out = Vec::new();
            for &(item, count) in costs {
                self.spend(item, count, source, reason, &mut out)?;
            }
            out.extend(self.grant_assets(rewards, source, reason)?);
            self.batch(out)
        })
    }
    pub(super) fn event_progress(&self, kind: i64, args: &[Value]) -> Result<Option<i64>> {
        let e = &self.content.systems["enums"]["GlobalEventSub"];
        let matches = |name: &str| e[name].as_i64() == Some(kind);
        let first = if args.len() == 1 {
            args[0].as_str().and_then(|s| {
                if !s.is_empty() && s.len() <= 15 && s.bytes().all(|b| b.is_ascii_digit()) {
                    s.parse::<i64>().ok()
                } else {
                    None
                }
            })
        } else {
            None
        };
        if matches("GES_PlayerLv") {
            return Ok(Some(i(&self.level()?, "team_level")));
        }
        if matches("GES_WorldLv") {
            return Ok(Some(i(&self.level()?, "world_level_max")));
        }
        if matches("GES_PlayerLogin") {
            return Ok(Some(1));
        }
        if let Some(id) = first {
            if matches("GES_WorldSkillNodeLevel")
                && self
                    .content
                    .row("menus", "p_worldskilltreenodetable", id)
                    .is_some()
            {
                return Ok(Some(
                    query(
                        self.db()?,
                        "SELECT level FROM qy_world_skill_node WHERE role=?1 AND node=?2",
                        params![self.role()?, id],
                    )?
                    .first()
                    .map_or(0, |r| i(r, "level")),
                ));
            }
            if (matches("GES_RoleLvUp") || matches("GES_MotiveLvUp")) && id > 0 {
                return Ok(Some(
                    if matches("GES_RoleLvUp") {
                        self.characters()?
                    } else {
                        self.instances(false)?
                    }
                    .iter()
                    .filter(|r| i(r, "level") >= id)
                    .count() as i64,
                ));
            }
            if matches("GES_TeleportPoint") {
                return Ok(Some(i64::from(
                    !query(
                        self.db()?,
                        "SELECT 1 AS present FROM qy_savepoint WHERE role=?1 AND id=?2",
                        params![self.role()?, id],
                    )?
                    .is_empty(),
                )));
            }
            if matches("GES_RookieGuideStart") || matches("GES_RookieGuideComplete") {
                if !self.content.guide_steps.contains_key(&id) {
                    return Ok(None);
                }
                let s = query(
                    self.db()?,
                    "SELECT started,completed FROM qy_guide_state WHERE role=?1 AND guide=?2",
                    params![self.role()?, id],
                )?;
                return Ok(Some(i64::from(s.first().is_some_and(|r| {
                    i(r, "completed") != 0
                        || !matches("GES_RookieGuideComplete") && i(r, "started") != 0
                }))));
            }
            if matches("GES_HasCharacter") {
                return Ok(Some(i64::from(
                    self.characters()?
                        .iter()
                        .any(|r| i(r, "character_id") == id),
                )));
            }
            if matches("GES_Task") {
                let tasks: Vec<_> = self
                    .content
                    .tasks
                    .keys()
                    .filter(|(_, t)| *t == id)
                    .collect();
                if tasks.len() == 1 {
                    return Ok(Some(i64::from(
                        self.quest(tasks[0].0, id)?
                            .is_some_and(|(_, finished)| finished),
                    )));
                }
            }
            if matches("GES_TaskStep") || matches("GES_AcceptTaskStep") {
                let definitions: Vec<_> = self
                    .content
                    .steps
                    .iter()
                    .filter(|((_, s), _)| *s == id)
                    .collect();
                if definitions.len() == 1 {
                    let (&(k, _), d) = definitions[0];
                    let task = i(d, "origin_task_id");
                    let Some((state, finished)) = self.quest(k, task)? else {
                        return Ok(Some(0));
                    };
                    if finished {
                        return Ok(Some(1));
                    }
                    let steps = numbers(
                        self.content
                            .tasks
                            .get(&(k, task))
                            .context("Quest definition missing")?,
                        "steps",
                    );
                    if let (Some(current), Some(requested)) = (
                        steps
                            .iter()
                            .position(|s| *s == i(&state["current_step"], "step_id")),
                        steps.iter().position(|s| *s == id),
                    ) {
                        return Ok(Some(i64::from(if matches("GES_AcceptTaskStep") {
                            current >= requested
                        } else {
                            current > requested
                        })));
                    }
                }
            }
        }
        if matches("GES_AccumulativedTeleportPoint") && args.is_empty() {
            return Ok(Some(self.db()?.query_row(
                "SELECT COUNT(*) FROM qy_savepoint WHERE role=?1",
                [self.role()?],
                |r| r.get(0),
            )?));
        }
        Ok(None)
    }
    pub(super) fn feature_data(&self) -> Result<Vec<Value>> {
        for f in rows(&self.content.systems["tables"], "p_unlockfeaturetable") {
            let mut ready = true;
            for n in 1..=3 {
                let kind = i(f, &format!("SubType{n}"));
                if kind == 0 {
                    continue;
                }
                let p = self.event_progress(kind, rows(f, &format!("Args{n}")))?;
                if p.is_none_or(|v| v < i(f, &format!("NeedCount{n}"))) {
                    ready = false;
                    break;
                }
            }
            if ready {
                self.unlock("feature", i(f, "ID"))?;
            }
        }
        let read = self.unlocks("feature_read")?;
        Ok(self
            .unlocks("feature")?
            .into_iter()
            .filter(|id| {
                rows(&self.content.systems["tables"], "p_unlockfeaturetable")
                    .iter()
                    .any(|f| i(f, "ID") == *id)
            })
            .map(|id| json!({"feature_id":id,"is_read":read.contains(&id)}))
            .collect())
    }
    pub(super) fn progression(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let out=match name{
        "CS_UNLOCK_DATA_GET"=>vec![self.r("SC_UNLOCK_DATA_GET",json!({"result":0,"unlock_condition_list":self.unlocks("condition")?,"unlock_feature_list":self.feature_data()?}))?],
        "CS_UNLOCK_FEATURE_PLAY_ANIMATION_REQ"=>{let id=i(r,"feature_id");let valid=self.feature_data()?.iter().any(|f|i(f,"feature_id")==id);if valid{self.unlock("feature_read",id)?;}vec![self.r("SC_UNLOCK_FEATURE_PLAY_ANIMATION_RSP",json!({"result":if valid{0}else{self.invalid()?}}))?]},
        "CS_CHANGE_WORLD_LEVEL"=>{let target=i(r,"world_level");let before=self.level()?;if target>i(&before,"world_level_max")||self.content.row("economy","p_worldleveltable",target).is_none(){vec![self.r("SC_CHANGE_WORLD_LEVEL",json!({"result":self.invalid()?,"world_level":i(&before,"world_level_cur")}))?]}else{self.set_feature_bytes(&format!("world_current_{}",self.role()?),target.to_string().as_bytes())?;vec![self.r("SC_CHANGE_WORLD_LEVEL",json!({"result":0,"world_level":target}))?,self.r("SC_PLAYER_LEVEL_DATA_NTF",json!({"result":0,"before_list":before,"update_list":self.level()?}))?]}},
        _=>return Ok(None)};
        Ok(Some(out))
    }
}
pub(super) fn reward_pairs(value: &Value, key: &str) -> Result<Vec<(i64, i64)>> {
    let r = rows(value, key);
    check(r.len() <= 128, "Reward list exceeds bound")?;
    r.iter()
        .map(|v| {
            let s = v.as_str().context("Reward is not a string")?;
            let (id, count) = s.split_once('=').context("Invalid reward item pair")?;
            let id = super::quest_actions::positive(id)?;
            let count = super::quest_actions::positive(count)?;
            check(
                id <= i64::from(u32::MAX) && count <= 1_000_000,
                "Reward quantity exceeds bound",
            )?;
            Ok((id, count))
        })
        .collect()
}
