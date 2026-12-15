use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn quest(&self, kind: i64, task: i64) -> Result<Option<(Value, bool)>> {
        let found = query(
            self.db()?,
            "SELECT step,activated,finished FROM offline_quest WHERE role=?1 AND type=?2 AND task=?3",
            params![self.role()?, kind, task],
        )?;
        let Some(q) = found.first() else {
            return Ok(None);
        };
        let actions:HashMap<_,_>=query(self.db()?,"SELECT action,progress FROM offline_quest_action WHERE role=?1 AND type=?2 AND task=?3",params![self.role()?,kind,task])?.iter().map(|r|(i(r,"action"),i(r,"progress"))).collect();
        let mut variables: HashMap<_, _> = self
            .content
            .variables
            .iter()
            .filter(|((k, _), v)| *k == kind && i(v, "TaskID") == task)
            .map(|((_, id), v)| (*id, i(v, "VarValue")))
            .collect();
        for row in query(
            self.db()?,
            "SELECT var,value FROM offline_quest_variable WHERE role=?1 AND type=?2 AND task=?3",
            params![self.role()?, kind, task],
        )? {
            variables.insert(i(&row, "var"), i(&row, "value"));
        }
        for (&(k, t, v), &value) in &self.vars {
            if k == kind && t == task {
                variables.insert(v, value);
            }
        }
        let mut variables: Vec<_> = variables.into_iter().collect();
        variables.sort_unstable_by_key(|&(id, _)| id);
        let step = i(q, "step");
        let action_ids = self
            .content
            .steps
            .get(&(kind, step))
            .map_or(&[][..], |r| rows(r, "actions"));
        Ok(Some((
            json!({"task_id":task,"task_type":kind,"is_activated":i(q,"activated")!=0,"current_step":{"step_id":step,"actions":action_ids.iter().filter_map(Value::as_i64).map(|id|json!({"action_id":id,"progress":actions.get(&id).copied().unwrap_or(0),"max_progress":1})).collect::<Vec<_>>()},"local_variables":variables.into_iter().map(|(id,value)|json!({"var_id":id,"value":value})).collect::<Vec<_>>()}),
            i(q, "finished") != 0,
        )))
    }
    pub(super) fn task_data(&self) -> Result<Value> {
        let mut processing = Vec::new();
        let mut finished = Vec::new();
        for r in query(
            self.db()?,
            "SELECT type,task FROM offline_quest WHERE role=?1 ORDER BY type,task",
            [self.role()?],
        )? {
            let (data, done) = self
                .quest(i(&r, "type"), i(&r, "task"))?
                .context("Quest disappeared")?;
            if done {
                finished.push(data)
            } else {
                processing.push(data)
            }
        }
        Ok(json!({"processing_tasks":processing,"finished_tasks":finished}))
    }
    pub(super) fn quests(&mut self, name: &str, request: &Value) -> Result<Option<Vec<Envelope>>> {
        let kind = i(request, "task_type");
        let task = i(request, "task_id");
        let role = self.role()?;
        let reply = match name {
            "CS_REQ_TASK_LIST" => vec![self.r(
                "SC_RES_TASK_LIST",
                json!({"result":0,"task_data":self.task_data()?}),
            )?],
            "CS_TASK_GET_REQ" => {
                if rows(request, "task").len() > 128 {
                    vec![self.r("SC_TASK_GET_RSP", json!({"result":self.invalid()?}))?]
                } else {
                    let mut tasks = Vec::new();
                    for t in rows(request, "task") {
                        let result = self.quest(i(t, "task_type"), i(t, "task_id"))?;
                        tasks.push(match result{Some((data,finished))=>json!({"result":0,"task":data,"finished":finished}),None=>json!({"result":self.catalog().code("ENM_TEXT_TASK_ID_NOT_FOUND")?,"task":t,"finished":false})});
                    }
                    vec![self.r("SC_TASK_GET_RSP", json!({"result":0,"tasks":tasks}))?]
                }
            }
            "CS_TASK_LOCAL_VAR_UPDATE_REQ" => {
                let var = i(request, "var_id");
                let valid = self
                    .content
                    .variables
                    .get(&(kind, var))
                    .is_some_and(|v| i(v, "TaskID") == task)
                    && self
                        .quest(kind, task)?
                        .is_some_and(|(_, finished)| !finished);
                if valid {
                    if request["persist"] == true {
                        self.db()?.execute("INSERT INTO offline_quest_variable VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,type,task,var) DO UPDATE SET value=excluded.value",params![role,kind,task,var,i(request,"value")])?;
                        self.vars.remove(&(kind, task, var));
                    } else {
                        ensure!(
                            self.vars.len() < 10000 || self.vars.contains_key(&(kind, task, var)),
                            "Session variable bound exceeded"
                        );
                        self.vars.insert((kind, task, var), i(request, "value"));
                    }
                }
                vec![self.r("SC_TASK_LOCAL_VAR_UPDATE_RSP",json!({"result":if valid{0}else{self.invalid()?},"task_type":kind,"task_id":task,"var_id":var,"value":if valid{i(request,"value")}else{0}}))?]
            }
            "CS_TASK_TRACK_DATA_REQ" => {
                let tracked:Vec<_>=query(self.db()?,"SELECT map,type,task FROM offline_quest_track WHERE role=?1 ORDER BY map",[role])?.iter().map(|r|json!({"world_map_id":i(r,"map"),"task":{"task_type":i(r,"type"),"task_id":i(r,"task")}})).collect();
                vec![self.r("SC_TASK_TRACK_DATA_RSP", json!({"tracked":tracked}))?]
            }
            "CS_TASK_TRACK_REQ" | "CS_TASK_CANCEL_TRACK_REQ" => {
                let t = &request["task"];
                let world = i(request, "world_map_id");
                let kind = i(t, "task_type");
                let task = i(t, "task_id");
                let known = self.content.maps.values().any(|m| i(m, "WorldID") == world)
                    || rows(&self.content.seeds.tables, "c_worlddata")
                        .iter()
                        .any(|r| i(r, "ID") == world || i(r, "BelongWorldID") == world);
                let valid =
                    world != 0 && known && self.quest(kind, task)?.is_some_and(|(_, done)| !done);
                if valid {
                    if name == "CS_TASK_TRACK_REQ" {
                        self.db()?.execute("INSERT INTO offline_quest_track VALUES(?1,?2,?3,?4) ON CONFLICT(role,map) DO UPDATE SET type=excluded.type,task=excluded.task",params![role,world,kind,task])?;
                    } else {
                        self.db()?.execute("DELETE FROM offline_quest_track WHERE role=?1 AND map=?2 AND type=?3 AND task=?4",params![role,world,kind,task])?;
                    }
                }
                vec![self.r(&name.replacen("CS_","SC_",1).replace("_REQ","_RSP"),json!({"result":if valid{0}else{self.invalid()?},"task":t,"world_map_id":world}))?]
            }
            _ => return Ok(None),
        };
        Ok(Some(reply))
    }
}
