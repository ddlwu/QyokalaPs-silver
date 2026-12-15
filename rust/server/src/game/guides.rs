use super::*;
use rusqlite::params;
impl Game {
    fn guide_info(&self, id: i64) -> Result<Value> {
        let rows = query(
            self.db()?,
            "SELECT step,started,completed FROM qy_guide_state WHERE role=?1 AND guide=?2",
            params![self.role()?, id],
        )?;
        let r = rows.first().cloned().unwrap_or(json!({}));
        Ok(
            json!({"guide_id":id,"step_id":i(&r,"step"),"is_step_start":i(&r,"started")!=0,"is_guide_complete":i(&r,"completed")!=0}),
        )
    }
    pub(super) fn guides(&mut self, name: &str, request: &Value) -> Result<Option<Vec<Envelope>>> {
        let role = self.role()?;
        let guide = i(request, "guide_id");
        let step = i(request, "step_id");
        let output = match name {
            "CS_ROOKIE_GUIDE_INFOS_REQ" => {
                let guides = query(
                    self.db()?,
                    "SELECT guide FROM qy_guide_state WHERE role=?1 ORDER BY guide",
                    [role],
                )?
                .iter()
                .map(|r| self.guide_info(i(r, "guide")))
                .collect::<Result<Vec<_>>>()?;
                let mut events = Vec::new();
                for g in query(
                    self.db()?,
                    "SELECT DISTINCT guide FROM qy_guide_event WHERE role=?1 ORDER BY guide",
                    [role],
                )? {
                    let id = i(&g, "guide");
                    let indices:Vec<_>=query(self.db()?,"SELECT event_index FROM qy_guide_event WHERE role=?1 AND guide=?2 ORDER BY event_index",params![role,id])?.iter().map(|r|i(r,"event_index")).collect();
                    events.push(json!({"guide_id":id,"index_completed":indices}));
                }
                vec![self.r(
                    "SC_ROOKIE_GUIDE_INFOS_RES",
                    json!({"result":0,"guide_infos":guides,"event_complete_infos":events}),
                )?]
            }
            "CS_ROOKIE_GUIDE_STEP_START_REQ" | "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ" => {
                let complete = name == "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ";
                let response = if complete {
                    "SC_ROOKIE_GUIDE_STEP_COMPLETE_RES"
                } else {
                    "SC_ROOKIE_GUIDE_STEP_START_RES"
                };
                let valid = self
                    .content
                    .guide_steps
                    .get(&guide)
                    .is_some_and(|steps| complete && step == 0 || steps.contains(&step));
                if !valid {
                    vec![self.r(response,json!({"result":self.invalid()?,"guide_info":{"guide_id":guide,"step_id":step}}))?]
                } else {
                    let previous = self.guide_info(guide)?;
                    if complete || previous["is_guide_complete"] != true {
                        self.db()?.execute("INSERT INTO qy_guide_state VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,guide) DO UPDATE SET step=excluded.step,started=excluded.started,completed=MAX(completed,excluded.completed)",params![role,guide,if complete{0}else{step},i64::from(!complete),i64::from(complete)])?;
                    }
                    let mut info = self.guide_info(guide)?;
                    info["step_id"] = json!(step);
                    vec![self.r(response, json!({"result":0,"guide_info":info}))?]
                }
            }
            "CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ" => {
                let indices: Vec<_> = rows(request, "index_completed")
                    .iter()
                    .filter_map(Value::as_i64)
                    .collect();
                let guide_row = rows(
                    &self.content.seeds.collectibles["tables"],
                    "p_guideplatformtable",
                )
                .iter()
                .find(|r| i(r, "ID") == guide);
                let valid = indices.len() == rows(request, "index_completed").len()
                    && indices.len() <= 3
                    && indices.iter().collect::<HashSet<_>>().len() == indices.len()
                    && guide_row.is_some_and(|r| {
                        indices.iter().all(|index| {
                            (1..=3).contains(index) && i(r, &format!("EventType{index}")) > 0
                        })
                    });
                if valid {
                    for index in &indices {
                        self.db()?.execute(
                            "INSERT OR IGNORE INTO qy_guide_event VALUES(?1,?2,?3)",
                            params![role, guide, index],
                        )?;
                    }
                }
                vec![self.r("SC_ROOKIE_GUIDE_EVENT_MODIFY_RES",json!({"result":if valid{0}else{self.invalid()?},"event_complete_info":{"guide_id":guide,"index_completed":indices}}))?]
            }
            "CS_REQ_GUIDE_INFO" => {
                let read: HashSet<_> = query(
                    self.db()?,
                    "SELECT id FROM qy_unlock WHERE role=?1 AND kind='graphic_guide'",
                    [role],
                )?
                .iter()
                .map(|r| i(r, "id"))
                .collect();
                let read_state = self
                    .content
                    .enum_value("EnmGuideState", "ENM_GUIDE_STATE_READED")?;
                let invalid = self
                    .content
                    .enum_value("EnmGuideState", "ENM_GUIDE_STATE_INVALID")?;
                let mut guides = rows(&self.content.seeds.graphics, "guides").to_vec();
                guides.sort_by_key(|r| i(r, "ID"));
                let states:Vec<_>=guides.iter().map(|r|{let id=i(r,"ID");json!({"guide_id":id,"state":if read.contains(&id){read_state}else{invalid}})}).collect();
                vec![self.r("SC_RES_GUIDE_INFO", json!({"result":0,"guide_list":states}))?]
            }
            _ => return Ok(None),
        };
        Ok(Some(output))
    }
}
