use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn recover_interrupted_battles(&self) -> Result<usize> {
        // Matching-build P_TaskActions target types; retained from Quests.cs recovery checks.
        const WAIT_BATTLE: i64 = 1001;
        const START_BATTLE: i64 = 1014;
        let mut recovered = 0;
        for row in query(
            self.db()?,
            "SELECT type,task,step FROM offline_quest WHERE role=?1 AND finished=0",
            [self.role()?],
        )? {
            let kind = i(&row, "type");
            let task = i(&row, "task");
            let current = i(&row, "step");
            let steps = numbers(
                self.content
                    .tasks
                    .get(&(kind, task))
                    .context("Recovery quest missing")?,
                "steps",
            );
            let index = steps
                .iter()
                .position(|s| *s == current)
                .context("Recovery step outside quest")?;
            let mut interval = None;
            for end in index..steps.len().min(index + 257) {
                let Some(s) = self.content.steps.get(&(kind, steps[end])) else {
                    continue;
                };
                let rollback = i(s, "rollback_step_when_fail");
                if rollback <= 0
                    || !numbers(s, "actions").iter().any(|id| {
                        self.content
                            .actions
                            .get(&(kind, *id))
                            .is_some_and(|a| i(a, "target_type") == WAIT_BATTLE)
                    })
                {
                    continue;
                }
                let start = steps
                    .iter()
                    .position(|id| *id == rollback)
                    .context("Recovery rollback step missing")?;
                ensure!(
                    start < end
                        && end - start <= 256
                        && self
                            .content
                            .steps
                            .get(&(kind, rollback))
                            .is_some_and(|s| i(s, "origin_task_id") == task),
                    "Recovery rollback interval invalid"
                );
                if start > index {
                    continue;
                }
                let starts = steps[start..=index]
                    .iter()
                    .flat_map(|step| {
                        self.content
                            .steps
                            .get(&(kind, *step))
                            .map(|s| numbers(s, "actions"))
                            .unwrap_or_default()
                    })
                    .filter(|id| {
                        self.content
                            .actions
                            .get(&(kind, *id))
                            .is_some_and(|a| i(a, "target_type") == START_BATTLE)
                    })
                    .collect::<HashSet<_>>();
                let started=query(self.db()?,"SELECT action,progress FROM offline_quest_action WHERE role=?1 AND type=?2 AND task=?3",params![self.role()?,kind,task])?.iter().any(|a|i(a,"progress")>0&&starts.contains(&i(a,"action")));
                if end != index && !started {
                    continue;
                }
                interval = Some((start, end));
                break;
            }
            if let Some((start, end)) = interval {
                let actions = steps[start..=end]
                    .iter()
                    .flat_map(|id| {
                        self.content
                            .steps
                            .get(&(kind, *id))
                            .map(|s| numbers(s, "actions"))
                            .unwrap_or_default()
                    })
                    .collect::<HashSet<_>>();
                ensure!(actions.len() <= 4096, "Recovery action count exceeds bound");
                for action in &actions {
                    for table in [
                        "offline_quest_action",
                        "qy_quest_signal",
                        "qy_quest_pending",
                    ] {
                        self.db()?.execute(&format!("DELETE FROM {table} WHERE role=?1 AND type=?2 AND task=?3 AND action=?4"),params![self.role()?,kind,task,action])?;
                    }
                }
                self.db()?.execute("UPDATE offline_quest SET step=?1 WHERE role=?2 AND type=?3 AND task=?4 AND finished=0",params![steps[start],self.role()?,kind,task])?;
                recovered += 1;
                tracing::info!(
                    event = "QUEST_INTERRUPTED_BATTLE_RECOVERED",
                    task_type = kind,
                    task_id = task,
                    previous = current,
                    restored = steps[start],
                    replayed_actions = actions.len()
                );
            }
        }
        Ok(recovered)
    }
    pub(super) fn settle_quest_map(&self, map: i64) -> Result<Vec<Envelope>> {
        let mut out = Vec::new();
        for q in query(
            self.db()?,
            "SELECT type,task,step FROM offline_quest WHERE role=?1 AND finished=0",
            [self.role()?],
        )? {
            let k = i(&q, "type");
            let task = i(&q, "task");
            let Some(s) = self.content.steps.get(&(k, i(&q, "step"))) else {
                continue;
            };
            let required = numbers(s, "actions")
                .into_iter()
                .filter_map(|id| self.content.actions.get(&(k, id)))
                .filter(|a| flag(a, "necessary"))
                .collect::<Vec<_>>();
            let expected = map.to_string();
            let matched = required
                .iter()
                .filter(|a| {
                    [4, 46].contains(&i(a, "server_target_type")) && a["server_param1"] == expected
                })
                .collect::<Vec<_>>();
            if matched.is_empty() {
                continue;
            }
            for a in matched {
                self.action_progress(k, task, i(a, "ID"), 1)?;
            }
            let state = self.quest(k, task)?.context("Arrival quest disappeared")?.0;
            if required.iter().all(|a| {
                rows(&state["current_step"], "actions")
                    .iter()
                    .any(|p| i(p, "action_id") == i(a, "ID") && i(p, "progress") >= 1)
            }) {
                out.extend(self.quest_advance(k, task)?);
            }
        }
        Ok(out)
    }
    pub(super) fn quest_begin(&self, kind: i64, task: i64) -> Result<Value> {
        let definition = self
            .content
            .tasks
            .get(&(kind, task))
            .ok_or_else(|| RuleViolation("Quest unavailable in this build".into()))?;
        let steps = numbers(definition, "steps");
        check(
            !steps.is_empty()
                && self
                    .content
                    .steps
                    .get(&(kind, steps[0]))
                    .is_some_and(|s| i(s, "origin_task_id") == task),
            "Quest initial step is incomplete",
        )?;
        self.db()?.execute(
            "INSERT OR IGNORE INTO offline_quest VALUES(?1,?2,?3,?4,?5,0)",
            params![
                self.role()?,
                kind,
                task,
                steps[0],
                i64::from(i(definition, "ActiveState") == 1)
            ],
        )?;
        Ok(self
            .quest(kind, task)?
            .context("Quest missing after begin")?
            .0)
    }
    pub(super) fn quest_notification(&self, data: Value, event: &str) -> Result<Envelope> {
        self.r("SC_NTF_TASK_PROGRESS_UPDATE",json!({"updated_data":data,"updateType":self.content.enum_value("EnmTaskActionUpdateType",event)?}))
    }
    fn action_progress(&self, kind: i64, task: i64, action: i64, progress: i64) -> Result<()> {
        self.db()?.execute("INSERT INTO offline_quest_action VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=MAX(progress,excluded.progress)",params![self.role()?,kind,task,action,progress])?;
        Ok(())
    }
    pub(super) fn quest_advance(&self, kind: i64, task: i64) -> Result<Vec<Envelope>> {
        let (state, done) = self.quest(kind, task)?.context("Quest missing")?;
        check(!done, "Quest already finished")?;
        let definition = self
            .content
            .tasks
            .get(&(kind, task))
            .context("Quest definition missing")?;
        let steps = numbers(definition, "steps");
        let index = steps
            .iter()
            .position(|id| *id == i(&state["current_step"], "step_id"))
            .context("Stored step outside its quest")?;
        let finished = index + 1 == steps.len();
        let next = steps[if finished { index } else { index + 1 }];
        ensure!(
            self.content.steps.contains_key(&(kind, next)),
            "Next quest step missing"
        );
        self.db()?.execute(
            "UPDATE offline_quest SET step=?1,finished=?2 WHERE role=?3 AND type=?4 AND task=?5",
            params![next, i64::from(finished), self.role()?, kind, task],
        )?;
        let mut out = vec![self.quest_notification(
            self.quest(kind, task)?.unwrap().0,
            if finished {
                "ETASK_ACTION_UPDATE_TYPE_FINISH"
            } else {
                "ETASK_ACTION_UPDATE_TYPE_NORMAL"
            },
        )?];
        if finished {
            if self.db()?.execute(
                "DELETE FROM qy_quest_function WHERE role=?1 AND type=?2 AND task=?3",
                params![self.role()?, kind, task],
            )? > 0
            {
                out.push(self.functions_changed()?);
            }
            self.db()?.execute(
                "DELETE FROM offline_quest_track WHERE role=?1 AND type=?2 AND task=?3",
                params![self.role()?, kind, task],
            )?;
            if i(definition, "reward_id") > 0 {
                out.extend(
                    self.reward(&format!("quest:{kind}:{task}"), i(definition, "reward_id"))?
                        .1,
                );
            }
            for successor in numbers(definition, "next_tasks")
                .into_iter()
                .collect::<std::collections::BTreeSet<_>>()
            {
                if self.quest(kind, successor)?.is_none() {
                    out.push(self.quest_notification(
                        self.quest_begin(kind, successor)?,
                        "ETASK_ACTION_UPDATE_TYPE_NEW",
                    )?);
                }
            }
        }
        Ok(out)
    }
    fn functions(&self) -> Result<Vec<i64>> {
        Ok(query(
            self.db()?,
            "SELECT DISTINCT system FROM qy_quest_function WHERE role=?1 ORDER BY system",
            [self.role()?],
        )?
        .iter()
        .map(|r| i(r, "system"))
        .collect())
    }
    fn functions_changed(&self) -> Result<Envelope> {
        self.r(
            "SC_DISABLE_FUNCTION_LIST_UPDATE_NTF",
            json!({"system_id_list":self.functions()?}),
        )
    }
    fn quest_ready(
        &self,
        kind: i64,
        task: i64,
        changed: bool,
        out: &mut Vec<Envelope>,
    ) -> Result<bool> {
        let Some((state, false)) = self.quest(kind, task)? else {
            return Ok(false);
        };
        let step = self
            .content
            .steps
            .get(&(kind, i(&state["current_step"], "step_id")))
            .context("Step missing")?;
        let required = numbers(step, "actions")
            .into_iter()
            .filter(|id| {
                self.content
                    .actions
                    .get(&(kind, *id))
                    .is_some_and(|r| flag(r, "necessary"))
            })
            .collect::<Vec<_>>();
        let ready = if required.is_empty() {
            changed
        } else {
            required.iter().all(|id| {
                rows(&state["current_step"], "actions")
                    .iter()
                    .any(|a| i(a, "action_id") == *id && i(a, "progress") >= 1)
            })
        };
        if ready {
            out.extend(self.quest_advance(kind, task)?);
        }
        Ok(ready)
    }
    fn action_pending(&self, kind: i64, task: i64, a: &Value, reason: &str) -> Result<()> {
        let text = reason.chars().take(1024).collect::<String>();
        let prior = query(
            self.db()?,
            "SELECT reason FROM qy_quest_pending WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",
            params![self.role()?, kind, task, i(a, "ID")],
        )?;
        if prior.first().is_some_and(|r| r["reason"] == text) {
            return Ok(());
        }
        self.db()?.execute("INSERT INTO qy_quest_pending VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,type,task,action) DO UPDATE SET reason=excluded.reason",params![self.role()?,kind,task,i(a,"ID"),text])?;
        tracing::warn!(
            event = "QUEST_SERVER_ACTION_PENDING",
            task_type = kind,
            task_id = task,
            step = i(a, "origin_step"),
            action = i(a, "ID"),
            server_type = i(a, "server_target_type"),
            reason = text
        );
        Ok(())
    }
    fn matches_world(&self, a: &Value) -> bool {
        self.content.maps.get(&self.map).is_some_and(|m| {
            i(a, "MapID") == 0 || i(a, "MapID") == self.map || i(a, "MapID") == i(m, "WorldID")
        })
    }
    fn apply_action(
        &self,
        kind: i64,
        task: i64,
        a: &Value,
        out: &mut Vec<Envelope>,
    ) -> Result<bool> {
        let id = i(a, "ID");
        let rules = self.content.domain("quest_action_rules");
        let rule = rows(rules, "rules")
            .iter()
            .find(|r| i(r, "type") == i(a, "server_target_type"));
        let Some(rule) = rule else {
            self.action_pending(
                kind,
                task,
                a,
                "Action behavior has not been validated for this build",
            )?;
            return Ok(false);
        };
        if !self.matches_world(a)||query(self.db()?,"SELECT progress FROM offline_quest_action WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?.first().is_some_and(|r|i(r,"progress")>=1){return Ok(false)}
        if rule["operation"] == "grant_task_gift_quota" {
            let prepared=self.economic_tx(||{let applied=!query(self.db()?,"SELECT 1 AS present FROM qy_quest_effect WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?.is_empty();if applied{return Ok(vec![])}let n=self.affinity_grant_quota(kind,task,a)?;self.db()?.execute("INSERT INTO qy_quest_effect VALUES(?1,?2,?3,?4)",params![self.role()?,kind,task,id])?;self.db()?.execute("DELETE FROM qy_quest_pending WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?;Ok(n)});
            match prepared {
                Ok(n) => out.extend(n),
                Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                    self.action_pending(kind, task, a, &e.to_string())?;
                    return Ok(false);
                }
                Err(e) => return Err(e),
            }
        }
        let signalled=!query(self.db()?,"SELECT 1 AS present FROM qy_quest_signal WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?.is_empty();
        if !numbers(rules, "automatic_client_action_types").contains(&i(a, "target_type"))
            && !signalled
        {
            return Ok(false);
        }
        let result=self.economic_tx(||{
            let applied=!query(self.db()?,"SELECT 1 AS present FROM qy_quest_effect WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?.is_empty();let mut notifications=Vec::new();let op=rule["operation"].as_str().context("Missing action operation")?;let p=|n|a[format!("server_param{n}")].as_str().unwrap_or("");let mut effect=false;
            let complete=match op{
                "grant_items"|"spend_items"=>{if !applied{let text=p(1);check(!text.is_empty()&&text.len()<=4096&&text.split('|').count()<=128,"Invalid authored item list")?;let reason=self.content.enum_value("EnmItemReason",if op=="grant_items"{"ENM_ITEM_CHANGE_TASK_ACTION_ADD"}else{"ENM_ITEM_CHANGE_TASK_ACTION_COST"})?;let source=format!("quest-action:{kind}:{task}:{id}");for pair in text.split('|'){let fields:Vec<_>=pair.split('#').collect();check(fields.len()==2,"Invalid authored item pair")?;let item=positive(fields[0])?;let count=positive(fields[1])?;check(item<=i64::from(u32::MAX)&&count<=1_000_000,"Authored item quantity exceeds bound")?;
                    if op=="spend_items"{self.spend(item,count,&source,reason,&mut notifications)?;}else if self.content.item(item).is_some_and(|d|flag(d,"AutoUse")&&i(d,"UseType")==self.effect("AddCharacter"))&&self.owned(item)?==1{check(count==1,"Invalid story character count")?;self.asset_audit(&source,item,0,1)?;}else{notifications.extend(self.grant_assets(&[(item,count)],&source,reason)?);}
                }}effect=true;true},
                "wait_owned_item"=>self.owned(positive(p(1))?)? >=positive(p(2))?,"wait_team_level"=>i(&self.level()?,"team_level")>=positive(p(1))?,
                "begin_main_subquest"|"begin_quest"=>{let child=positive(p(1))?;let child_kind=if op=="begin_main_subquest"{1}else{positive(p(2))?};check((child_kind,child)!=(kind,task)&&self.content.tasks.contains_key(&(child_kind,child)),"Invalid authored child quest")?;if !applied&&self.quest(child_kind,child)?.is_none(){notifications.push(self.quest_notification(self.quest_begin(child_kind,child)?,"ETASK_ACTION_UPDATE_TYPE_NEW")?);}effect=true;true},
                "wait_finished_subquest"=>{let child=positive(p(1))?;let k=positive(p(2))?;check(self.content.tasks.contains_key(&(k,child)),"Unknown prerequisite quest")?;self.quest(k,child)?.is_some_and(|(_,done)|done)},
                "restrict_functions"|"release_functions"=>{let ids=identifier_list(p(1))?;if !applied{for system in ids{if op=="restrict_functions"{self.db()?.execute("INSERT OR IGNORE INTO qy_quest_function VALUES(?1,?2,?3,?4)",params![self.role()?,kind,task,system])?;}else{self.db()?.execute("DELETE FROM qy_quest_function WHERE role=?1 AND type=?2 AND task=?3 AND system=?4",params![self.role()?,kind,task,system])?;}}notifications.push(self.functions_changed()?);}effect=true;true},
                "set_world_time"|"set_world_weather"=>{if !applied{notifications.extend(if op=="set_world_time"{self.quest_clock(Some(nonnegative(p(1))?),None)?}else{self.quest_clock(None,Some(positive(p(1))?))?});}effect=true;true},
                "select_savepoint"=>{let point_id=positive(p(2))?;let point=rows(&self.content.systems["tables"],"p_functionalnpctable_main").iter().find(|r|i(r,"ID")==point_id&&i(r,"Type")==i(&self.content.systems["enums"]["FunctionalNPCType"],"SavePoint")).ok_or_else(||RuleViolation("Authored quest savepoint unavailable".into()))?;let map=self.content.maps.get(&i(point,"MapID")).ok_or_else(||RuleViolation("Savepoint map unavailable".into()))?;let world=i(map,"WorldID");check(world>0,"Savepoint world missing")?;if !p(1).is_empty(){check(self.content.maps.get(&positive(p(1))?).is_some_and(|m|i(m,"WorldID")==world),"Quest savepoint differs from specified world")?;}
if !applied{self.db()?.execute("INSERT OR IGNORE INTO qy_savepoint VALUES(?1,?2)",params![self.role()?,point_id])?;self.db()?.execute("INSERT INTO qy_savepoint_current VALUES(?1,?2,?3) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id",params![self.role()?,world,point_id])?;if self.content.maps.get(&self.map).is_some_and(|m|i(m,"WorldID")==world){notifications.push(self.r("SC_SAVEPOINT_UNLOCK",json!({"result":0,"savepoint_id":point_id}))?);notifications.push(self.r("SC_SAVEPOINT_SYNC",json!({"result":0,"savepoint_id":point_id}))?);}}effect=true;true},
                "stage_spawn_transform"=>{let map=positive(p(1))?;check(self.content.loadable.contains(&map),"Authored spawn map unavailable")?;let position=transform(p(2),false)?;let rotation=transform(p(3),true)?;if !applied{self.db()?.execute("INSERT INTO qy_quest_spawn VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,0) ON CONFLICT(role,map) DO UPDATE SET type=excluded.type,task=excluded.task,action=excluded.action,x=excluded.x,y=excluded.y,z=excluded.z,pitch=excluded.pitch,yaw=excluded.yaw,roll=excluded.roll,active=0",params![self.role()?,map,kind,task,id,position[0],position[1],position[2],rotation[0],rotation[1],rotation[2]])?;}effect=true;true},
                "unlock_case"|"hide_case"=>{if !applied{notifications.extend(if op=="unlock_case"{self.case_unlock(positive(p(1))?)?}else{self.case_hide(positive(p(1))?)?});}effect=true;true},
                "grant_case_clue"=>{if !applied{for clue in identifier_list(p(1))?{notifications.extend(self.case_grant_clue(clue)?);}}effect=true;true},
                "wait_owned_case_clue"=>{check(p(2).is_empty(),"Case clue condition mode unavailable")?;let clues=identifier_list(p(1))?;let mut complete=true;for clue in clues{check(self.content.row("case_mechanics","p_casecluetable",clue).is_some(),"Authored clue condition unavailable")?;complete&=self.case_has_clue(clue)?;}complete},
                "advance_case_task_stage"=>{if !applied{notifications.extend(self.case_advance_task(positive(p(1))?,positive(p(2))?)?);}effect=true;true},
                "wait_finished_case_stage"=>self.case_finished_stage(positive(p(1))?,positive(p(2))?)?,
                "wait_case_stage_identity"=>{let stage=positive(p(1))?;let definition=self.content.row("case_mechanics","p_casestagetable",stage).ok_or_else(||RuleViolation("Authored case stage unavailable".into()))?;self.case_finished_stage(i(definition,"CaseID"),stage)?},
                "grant_task_gift_quota"=>applied,
                "wait_task_gift"=>self.affinity_has_gift(kind,task,positive(p(1))?)?,
                "wait_letter_read"=>self.letter_condition(positive(p(1))?,None)?,
                "wait_letter_reply"=>self.letter_condition(positive(p(1))?,Some(nonnegative(p(2))?))?,
                _=>{return Err(RuleViolation(format!("Rust dependency for quest operation {op} is still pending")).into())}
            };
            if complete{if effect{self.db()?.execute("INSERT OR IGNORE INTO qy_quest_effect VALUES(?1,?2,?3,?4)",params![self.role()?,kind,task,id])?;}self.action_progress(kind,task,id,1)?;
                self.db()?.execute("DELETE FROM qy_quest_signal WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?;self.db()?.execute("DELETE FROM qy_quest_pending WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,kind,task,id])?;}
            Ok((complete,notifications))
        });
        match result {
            Ok((true, n)) => {
                out.extend(n);
                tracing::info!(
                    event = "QUEST_SERVER_ACTION_COMPLETED",
                    task_type = kind,
                    task_id = task,
                    action = id
                );
                Ok(true)
            }
            Ok((false, _)) => {
                self.action_pending(kind, task, a, "Waiting for persisted quest condition")?;
                Ok(false)
            }
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                self.action_pending(kind, task, a, &e.to_string())?;
                Ok(false)
            }
            Err(e) => Err(e),
        }
    }
    pub(super) fn quest_pump(&self) -> Result<Vec<Envelope>> {
        let mut out = self.deliver_letters()?;
        for _ in 0..64 {
            let mut changed = false;
            for q in query(
                self.db()?,
                "SELECT type,task,step FROM offline_quest WHERE role=?1 AND activated=1 AND finished=0 ORDER BY type,task LIMIT 2048",
                [self.role()?],
            )? {
                let k = i(&q, "type");
                let task = i(&q, "task");
                let s = self
                    .content
                    .steps
                    .get(&(k, i(&q, "step")))
                    .context("Active quest step missing")?;
                ensure!(
                    i(s, "origin_task_id") == task,
                    "Stored quest ownership differs"
                );
                let mut local = false;
                for id in numbers(s, "actions") {
                    if let Some(a) = self.content.actions.get(&(k, id))
                        && ![0, 4, 46].contains(&i(a, "server_target_type"))
                    {
                        local |= self.apply_action(k, task, a, &mut out)?;
                    }
                }
                let advanced = self.quest_ready(k, task, local, &mut out)?;
                if local && !advanced {
                    out.push(self.quest_notification(
                        self.quest(k, task)?.unwrap().0,
                        "ETASK_ACTION_UPDATE_TYPE_NORMAL",
                    )?);
                }
                changed |= local || advanced;
            }
            if !changed {
                break;
            }
            out.extend(self.deliver_letters()?);
        }
        Ok(out)
    }
    pub(super) fn quest_lifecycle(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let kind = i(r, "task_type");
        let task = i(r, "task_id");
        let out = match name {
            "CS_DISABLE_FUNCTION_LIST" => vec![self.r(
                "SC_DISABLE_FUNCTION_LIST",
                json!({"result":0,"system_id_list":self.functions()?}),
            )?],
            "CS_TASK_ACCEPT_REQ" | "CS_TASK_ACTIVATE_REQ" => {
                let reply = name.replacen("CS_", "SC_", 1).replace("_REQ", "_RSP");
                let result=self.economic_tx(||{let existing=self.quest(kind,task)?;check(existing.as_ref().is_none_or(|(_,d)|!*d)&&(name!="CS_TASK_ACTIVATE_REQ"||existing.is_some()),"Quest cannot be activated")?;let mut data=self.quest_begin(kind,task)?;self.db()?.execute("UPDATE offline_quest SET activated=1 WHERE role=?1 AND type=?2 AND task=?3",params![self.role()?,kind,task])?;data["is_activated"]=json!(true);let mut out=vec![self.r(&reply,json!({"result":0,"task_id":task,"task_type":kind}))?];if existing.is_none()||name=="CS_TASK_ACTIVATE_REQ"{out.push(self.quest_notification(data,if existing.is_none(){"ETASK_ACTION_UPDATE_TYPE_NEW"}else{"ETASK_ACTION_UPDATE_TYPE_ACTIVATE"})?);}Ok(out)});
                self.economic_result(result, &reply, json!({"task_id":task,"task_type":kind}))?
            }
            "CS_TASK_ACTION_UPDATE" => self.quest_report(r)?,
            "CS_TASK_RESET_REQ" => {
                let tasks = rows(r, "tasks");
                if tasks.len() > 128 {
                    vec![self.r("SC_TASK_RESET_RSP", json!({"result":self.invalid()?}))?]
                } else {
                    let mut seen = HashSet::new();
                    let mut results = Vec::new();
                    let mut notifications = Vec::new();
                    for t in tasks {
                        let k = i(t, "task_type");
                        let id = i(t, "task_id");
                        if !seen.insert((k, id)) {
                            continue;
                        }
                        let d = self.content.tasks.get(&(k, id));
                        let valid = d.is_some_and(|r| i(r, "Resettable") == 1)
                            && self.quest(k, id)?.is_some();
                        results.push(json!({"result":if valid{0}else{self.invalid()?},"task":t}));
                        if !valid {
                            continue;
                        }
                        for table in [
                            "offline_quest_action",
                            "qy_quest_signal",
                            "qy_quest_pending",
                        ] {
                            self.db()?.execute(
                                &format!(
                                    "DELETE FROM {table} WHERE role=?1 AND type=?2 AND task=?3"
                                ),
                                params![self.role()?, k, id],
                            )?;
                        }
                        let steps = numbers(d.unwrap(), "steps");
                        ensure!(!steps.is_empty(), "Reset quest steps missing");
                        self.db()?.execute("UPDATE offline_quest SET step=?1,finished=0 WHERE role=?2 AND type=?3 AND task=?4",params![steps[0],self.role()?,k,id])?;
                        notifications.push(self.quest_notification(
                            self.quest(k, id)?.unwrap().0,
                            "ETASK_ACTION_UPDATE_TYPE_RESET",
                        )?);
                    }
                    let mut out =
                        vec![self.r("SC_TASK_RESET_RSP", json!({"result":0,"results":results}))?];
                    out.extend(notifications);
                    out
                }
            }
            _ => return Ok(None),
        };
        Ok(Some(out))
    }
    fn quest_report(&self, r: &Value) -> Result<Vec<Envelope>> {
        let k = i(r, "task_type");
        let id = i(r, "action_id");
        let p = i(r, "progress");
        let reply = |code, progress| {
            self.r("SC_TASK_ACTION_UPDATE",json!({"result":code,"task_type":k,"action_id":id,"progress":progress,"max_progress":1}))
        };
        let Some(a) = self.content.actions.get(&(k, id)) else {
            return Ok(vec![reply(self.invalid()?, 0)?]);
        };
        if !(0..=1).contains(&p) {
            return Ok(vec![reply(self.invalid()?, 0)?]);
        }
        let prior = query(
            self.db()?,
            "SELECT progress FROM offline_quest_action WHERE role=?1 AND type=?2 AND action=?3",
            params![self.role()?, k, id],
        )?;
        if prior.iter().any(|r| i(r, "progress") >= 1) {
            return Ok(vec![reply(0, 1)?]);
        }
        for q in query(
            self.db()?,
            "SELECT task,step,activated FROM offline_quest WHERE role=?1 AND type=?2 AND finished=0",
            params![self.role()?, k],
        )? {
            let task = i(&q, "task");
            let step = i(&q, "step");
            if i(a, "origin_step") != step
                || !self
                    .content
                    .steps
                    .get(&(k, step))
                    .is_some_and(|s| numbers(s, "actions").contains(&id))
            {
                continue;
            }
            let server = i(a, "server_target_type");
            if server == 46 {
                return Ok(vec![reply(0, 0)?]);
            }
            let mut notifications = Vec::new();
            let completed = if server == 0 {
                self.action_progress(k, task, id, p)?;
                p == 1
            } else {
                if self.phase != Phase::Entered || i(&q, "activated") == 0 || !self.matches_world(a)
                {
                    return Ok(vec![reply(self.invalid()?, 0)?]);
                }
                if p == 1 {
                    self.db()?.execute(
                        "INSERT OR IGNORE INTO qy_quest_signal VALUES(?1,?2,?3,?4)",
                        params![self.role()?, k, task, id],
                    )?;
                }
                self.apply_action(k, task, a, &mut notifications)?
            };
            let mut out = vec![reply(0, i64::from(completed))?];
            if !self.quest_ready(k, task, completed, &mut notifications)?
                && completed
                && server != 0
            {
                notifications.push(self.quest_notification(
                    self.quest(k, task)?.unwrap().0,
                    "ETASK_ACTION_UPDATE_TYPE_NORMAL",
                )?);
            }
            out.extend(notifications);
            return Ok(out);
        }
        if i(a, "server_target_type") == 0 {
            for q in query(
                self.db()?,
                "SELECT task,step,finished FROM offline_quest WHERE role=?1 AND type=?2",
                params![self.role()?, k],
            )? {
                let task = i(&q, "task");
                let steps = numbers(
                    self.content
                        .tasks
                        .get(&(k, task))
                        .context("Quest missing")?,
                    "steps",
                );
                if let Some(index) = steps.iter().position(|v| *v == i(a, "origin_step"))
                    && self
                        .content
                        .steps
                        .get(&(k, i(a, "origin_step")))
                        .is_some_and(|s| numbers(s, "actions").contains(&id))
                    && (i(&q, "finished") != 0
                        || steps
                            .iter()
                            .position(|v| *v == i(&q, "step"))
                            .is_some_and(|current| index < current))
                {
                    self.action_progress(k, task, id, p)?;
                    return Ok(vec![reply(0, p)?]);
                }
            }
        }
        Ok(vec![reply(self.invalid()?, 0)?])
    }
}
pub(super) fn nonnegative(s: &str) -> Result<i64> {
    check(
        !s.is_empty() && s.len() <= 15 && s.bytes().all(|c| c.is_ascii_digit()),
        "Authored parameter is not a bounded nonnegative integer",
    )?;
    Ok(s.parse()?)
}
pub(super) fn transform(s: &str, rotation: bool) -> Result<[i64; 3]> {
    check(
        !s.is_empty() && s.len() <= 256,
        "Authored transform exceeds bound",
    )?;
    let fields = s.split(',').collect::<Vec<_>>();
    check(
        fields.len() == 3,
        "Authored transform needs three coordinates",
    )?;
    let mut values = [0; 3];
    for (i, s) in fields.iter().enumerate() {
        let n = s
            .parse::<f64>()
            .map_err(|_| RuleViolation("Authored transform is malformed".into()))?;
        check(
            n.is_finite() && n.abs() <= if rotation { 360.0 } else { 10_000_000.0 },
            "Authored transform is outside bounds",
        )?;
        values[i] = n.round() as i64;
    }
    Ok(values)
}
pub(super) fn positive(s: &str) -> Result<i64> {
    let v = nonnegative(s)?;
    check(v > 0, "Authored parameter is not positive")?;
    Ok(v)
}
pub(super) fn identifier_list(s: &str) -> Result<Vec<i64>> {
    check(
        !s.is_empty() && s.len() <= 4096 && s.split('#').count() <= 128,
        "Authored identity list exceeds bound",
    )?;
    let v = s.split('#').map(positive).collect::<Result<Vec<_>>>()?;
    check(
        v.iter().all(|id| *id <= i64::from(u32::MAX))
            && v.iter().collect::<HashSet<_>>().len() == v.len(),
        "Authored identity list contains invalid or repeated IDs",
    )?;
    Ok(v)
}
