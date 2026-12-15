use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
#[derive(Debug)]
struct CaseError(i32);
impl std::fmt::Display for CaseError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Case native error {}", self.0)
    }
}
impl std::error::Error for CaseError {}
impl Game {
    pub(super) fn cases(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_CASE_DATA" {
            let mut cases = Vec::new();
            for row in query(
                self.db()?,
                "SELECT id FROM qy_case WHERE role=?1 AND unlocked=1 ORDER BY id",
                [self.role()?],
            )? {
                let id = i(&row, "id");
                if !self.has_unlock("case_hidden", id)? {
                    cases.push(self.case_read(id)?.0);
                }
            }
            let mut finished = Vec::new();
            for s in &cases {
                if i(s, "finished_phase") > 0
                    && numbers(self.case_stage(i(s, "finished_phase"))?, "NextStageList").is_empty()
                {
                    finished.push(i(s, "case_id"));
                }
            }
            return Ok(Some(vec![self.r(
                "SC_CASE_DATA",
                json!({"processing_case":cases,"finished_case":finished}),
            )?]));
        }
        if !matches!(
            name,
            "CS_CASE_CLUE_PUT"
                | "CS_CASE_CLUE_UNPUT_REQ"
                | "CS_CASE_CLUE_DEDUCE_REQ"
                | "CS_CASE_PUBLISH_REQ"
                | "CS_CASE_BACK_REQ"
                | "CS_CASE_CLAIM_REWARD_REQ"
                | "CS_CASE_MARK_VIDEO_PLAYED_REQ"
                | "CS_CASE_EVIDENCE_DECRYPTED"
        ) {
            return Ok(None);
        }
        let response = name.replacen("CS_", "SC_", 1).replace("_REQ", "_RSP");
        let result=self.economic_tx(||{
            let mut changes=Vec::new();let mut fields=json!({"result":0});
            if matches!(name,"CS_CASE_CLUE_PUT"|"CS_CASE_CLUE_UNPUT_REQ"|"CS_CASE_CLUE_DEDUCE_REQ"){
                let ids=if name=="CS_CASE_CLUE_PUT"{rows(r,"clues").iter().map(|r|i(r,"clue_id")).collect()}else if name=="CS_CASE_CLUE_UNPUT_REQ"{vec![i(r,"clue_id")]}else{numbers(r,"clue_ids")};let id=self.clue_case(&ids)?;let mut s=self.case_read(id)?.0;let mut clues=rows(&s,"clue_status").to_vec();let mut changed=Vec::new();
                for (index,&clue) in ids.iter().enumerate(){let at=clues.iter().position(|r|i(r,"clue_id")==clue);self.case_error(at.is_some(),"CLUE_NOT_EXIST")?;let at=at.unwrap();
                    if name=="CS_CASE_CLUE_PUT"{let node=i(&rows(r,"clues")[index],"node_id");let definition=self.content.row("case_mechanics","p_casecluetable",clue).unwrap();check((0..=i64::from(u32::MAX)).contains(&node)&&(node!=0||i(definition,"CluePutType")==2)&&(node==0||self.clue_nodes(&s,clue)?.contains(&node)),"Clue node invalid")?;
                        if clues[at]["on_slot"]==true{self.case_error(i(&clues[at],"node_id")==node,"CLUE_ALREADY_PUT")?;}else{self.case_error(node==0||!clues.iter().any(|c|i(c,"clue_id")!=clue&&c["on_slot"]==true&&i(c,"node_id")==node),"CLUE_NODE_CONFLICT")?;let path=self.case_path(id,i(&s,"finished_phase"))?;let checkpoint=numbers(self.case_definition(id)?,"SaveStage").iter().any(|stage|path.contains(stage));clues[at]["on_slot"]=json!(true);clues[at]["node_id"]=json!(node);clues[at]["deduced"]=json!(i(self.case_definition(id)?,"MultiEnding")!=1||!checkpoint);}changed.push(clues[at].clone());
                    }else{self.case_error(clues[at]["on_slot"]==true,"CLUE_NOT_PUT")?;if name=="CS_CASE_CLUE_UNPUT_REQ"{self.case_error(clues[at]["deduced"]!=true,"CLUE_CANNOT_UNPUT")?;clues[at]["on_slot"]=json!(false);clues[at]["node_id"]=json!(0);}else{clues[at]["deduced"]=json!(true);}}
                }
                s["clue_status"]=json!(clues);if name!="CS_CASE_CLUE_UNPUT_REQ"{self.case_auto(&mut s,&mut changes)?;}self.case_save(&s,true)?;fields["case_id"]=json!(id);
                if name=="CS_CASE_CLUE_PUT"{fields["clues"]=json!(changed);fields["finished_phase"]=s["finished_phase"].clone();}else if name=="CS_CASE_CLUE_UNPUT_REQ"{fields["clue_id"]=json!(ids[0]);}else{fields["clue_ids"]=json!(ids);}changes.insert(0,self.case_updated(&s)?);
            }else if name=="CS_CASE_EVIDENCE_DECRYPTED"{
                let evidence=i(r,"evidence_id");let d=self.content.row("case_mechanics","p_caseevidencetable",evidence);self.case_error(d.is_some(),"EVIDENCE_NOT_EXIST")?;let id=i(d.unwrap(),"CaseID");self.case_error(self.case_unlocked(id)?,"EVIDENCE_NOT_EXIST")?;let mut s=self.case_read(id)?.0;let mut owned=rows(&s,"evidence_status").to_vec();let at=owned.iter().position(|r|i(r,"evidence_id")==evidence);self.case_error(at.is_some(),"EVIDENCE_NOT_EXIST")?;owned[at.unwrap()]["decrypted"]=json!(true);s["evidence_status"]=json!(owned);self.case_save(&s,true)?;fields["evidence_id"]=json!(evidence);changes.push(self.case_updated(&s)?);
            }else{
                let id=i(r,"case_id");self.case_error(self.case_unlocked(id)?,"NOT_EXIST")?;let mut s=self.case_read(id)?.0;fields["case_id"]=json!(id);
                if name=="CS_CASE_MARK_VIDEO_PLAYED_REQ"{let video=i(r,"video_playid");self.case_error(self.case_videos(id)?.contains(&video),"VIDEO_PLAYID_INVALID")?;let mut videos=numbers(&s,"video_played_ids");videos.push(video);videos.sort_unstable();videos.dedup();s["video_played_ids"]=json!(videos);self.case_save(&s,true)?;fields["video_playid"]=json!(video);}
                else if name=="CS_CASE_PUBLISH_REQ"{
                    self.case_auto(&mut s,&mut changes)?;let mut candidates=Vec::new();for stage in self.case_next(&s)?{if i(self.case_stage(stage)?,"StageAdvanceType")==3&&self.clues_ready(&s,stage)?{candidates.push(stage);}}
                    if candidates.is_empty(){let previous=self.case_path(id,i(&s,"finished_phase"))?.into_iter().rev().find(|p|numbers(&s,"published_phases").contains(p));if let Some(p)=previous{return Ok(vec![self.r(&response,json!({"result":0,"case_id":id,"already_published":true,"publish_phase":p}))?])}}
                    self.case_error(candidates.len()==1,"CANNOT_PUBLISH")?;let stage=candidates[0];let mut published=numbers(&s,"published_phases");let repeated=published.contains(&stage);self.case_complete(&mut s,stage,&mut changes)?;published.push(stage);published.sort_unstable();published.dedup();s["published_phases"]=json!(published);self.case_auto(&mut s,&mut changes)?;self.case_save(&s,true)?;fields["already_published"]=json!(repeated);fields["publish_phase"]=json!(stage);changes.insert(0,self.case_updated(&s)?);
                }else if name=="CS_CASE_CLAIM_REWARD_REQ"{
                    let phase=i(&s,"finished_phase");self.case_error(phase>0&&numbers(self.case_stage(phase)?,"NextStageList").is_empty(),"NOT_FINISHED")?;self.case_error(s["reward_claimed"]!=true,"REWARD_ALREADY_CLAIMED")?;let reward=i(self.case_definition(id)?,"Reward");self.case_error(reward>0,"NO_REWARD")?;let source=format!("case:{id}");let (granted,n)=self.reward(&source,reward)?;let receipt=query(self.db()?,"SELECT state FROM qy_reward_receipt WHERE role=?1 AND source=?2",params![self.role()?,source])?;
                    if !granted&&!receipt.first().is_some_and(|r|r["state"]=="granted"){fields["result"]=json!(self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?);}else{s["reward_claimed"]=json!(true);self.case_save(&s,true)?;fields["reward_items"]=json!(self.fixed_drop(reward)?.iter().map(|(id,count)|json!({"item_id":id,"count":count})).collect::<Vec<_>>());changes.push(self.case_updated(&s)?);changes.extend(n);}
                }else{
                    self.case_error(i(self.case_definition(id)?,"CaseType")==3,"NOT_DEDUCTION")?;let mode=i(r,"back_type");let rollback=i64::from(self.content.enum_value("EnmCaseBackType","ENM_CASE_BACK_TYPE_ROLLBACK")?);let traceback=i64::from(self.content.enum_value("EnmCaseBackType","ENM_CASE_BACK_TYPE_TRACEBACK")?);check([rollback,traceback].contains(&mode),"Invalid case back mode")?;
                    let path=self.case_path(id,i(&s,"finished_phase"))?;let checkpoint=numbers(self.case_definition(id)?,"SaveStage").into_iter().rfind(|id|path.contains(id)).unwrap_or(0);self.case_error(checkpoint>0,"CANNOT_BACK")?;let current=self.case_stage(i(&s,"finished_phase"))?;let next=numbers(current,"NextStageList");let ending=if i(current,"EndingType")>0{i(current,"ID")}else if i(current,"StageAdvanceType")==3&&next.len()==1{next[0]}else{0};let after=ending>0&&numbers(&s,"ending_phases").contains(&ending);let mut locked=false;for id in next{locked|=!after&&i(self.case_stage(id)?,"EndingType")>0;}self.case_error(!locked&&mode==if after{traceback}else{rollback},"CANNOT_BACK")?;
                    let mut retained=HashSet::new();for stage in self.case_path(id,checkpoint)?{retained.extend(numbers(self.case_stage(stage)?,"ClueIDList"));}for clue in s["clue_status"].as_array_mut().unwrap(){if !retained.contains(&i(clue,"clue_id")){clue["on_slot"]=json!(false);clue["node_id"]=json!(0);clue["deduced"]=json!(false);}}s["finished_phase"]=json!(checkpoint);self.case_save(&s,true)?;fields=json!({"result":0,"back_type":mode,"processing_case":s});
                }
            }
            let mut out=vec![self.r(&response,fields)?];out.extend(changes);Ok(out)
        });
        let out = match result {
            Ok(v) => v,
            Err(e) if e.downcast_ref::<CaseError>().is_some() => vec![self.r(
                &response,
                json!({"result":e.downcast_ref::<CaseError>().unwrap().0}),
            )?],
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                vec![self.r(&response, json!({"result":self.invalid()?}))?]
            }
            Err(e) => return Err(e),
        };
        Ok(Some(out))
    }
    fn case_error(&self, condition: bool, suffix: &str) -> Result<()> {
        if condition {
            Ok(())
        } else {
            Err(CaseError(self.catalog().code(&format!("ENM_TEXT_CASE_{suffix}"))?).into())
        }
    }
    fn case_definition(&self, id: i64) -> Result<&Value> {
        self.content
            .row("case_mechanics", "p_casetable", id)
            .ok_or_else(|| RuleViolation("Authored case unavailable".into()).into())
    }
    fn case_stage(&self, id: i64) -> Result<&Value> {
        self.content
            .row("case_mechanics", "p_casestagetable", id)
            .ok_or_else(|| RuleViolation("Authored case stage unavailable".into()).into())
    }
    fn case_path(&self, id: i64, phase: i64) -> Result<Vec<i64>> {
        if phase == 0 {
            return Ok(vec![]);
        }
        let root = i(self.case_definition(id)?, "StartStage");
        if root == 0 {
            return Ok(vec![]);
        }
        let mut path = vec![root];
        let mut cursors = vec![0usize];
        let mut budget = 0;
        loop {
            let current = *path.last().context("Stored phase outside authored graph")?;
            if current == phase {
                return Ok(path);
            }
            budget += 1;
            ensure!(
                budget <= 8192 && path.len() <= 2048,
                "Case traversal exceeds bound"
            );
            let next = numbers(self.case_stage(current)?, "NextStageList");
            let index = cursors.last_mut().unwrap();
            if *index < next.len() {
                let child = next[*index];
                *index += 1;
                ensure!(
                    !path.contains(&child) && i(self.case_stage(child)?, "CaseID") == id,
                    "Case cycle or cross-case edge"
                );
                path.push(child);
                cursors.push(0);
            } else {
                path.pop();
                cursors.pop();
            }
        }
    }
    fn case_read(&self, id: i64) -> Result<(Value, bool)> {
        self.case_definition(id)?;
        let list = query(
            self.db()?,
            "SELECT unlocked,data FROM qy_case WHERE role=?1 AND id=?2",
            params![self.role()?, id],
        )?;
        let Some(row) = list.first() else {
            return Ok((
                json!({"case_id":id,"finished_phase":0,"clue_status":[],"evidence_status":[],"published_phases":[],"ending_phases":[],"video_played_ids":[],"reward_claimed":false}),
                false,
            ));
        };
        let b = blob(&row["data"])?;
        ensure!(b.len() <= 65536, "Stored case exceeds bound");
        let s = self.catalog().decode("msg.ProcessingCase", &b)?;
        self.validate_case(id, &s)?;
        Ok((s, i(row, "unlocked") == 1))
    }
    fn validate_case(&self, id: i64, s: &Value) -> Result<()> {
        ensure!(i(s, "case_id") == id, "Case identity differs");
        let phase = i(s, "finished_phase");
        if phase != 0 {
            ensure!(
                i(self.case_stage(phase)?, "CaseID") == id,
                "Case phase owner differs"
            );
            self.case_path(id, phase)?;
        }
        let clues = rows(s, "clue_status");
        let evidence = rows(s, "evidence_status");
        ensure!(
            clues.len() <= 4096
                && clues
                    .iter()
                    .map(|r| i(r, "clue_id"))
                    .collect::<HashSet<_>>()
                    .len()
                    == clues.len()
                && evidence.len() <= 4096
                && evidence
                    .iter()
                    .map(|r| i(r, "evidence_id"))
                    .collect::<HashSet<_>>()
                    .len()
                    == evidence.len(),
            "Case repeats identities or exceeds bound"
        );
        let mut nodes = HashSet::new();
        for c in clues {
            ensure!(
                self.content
                    .row("case_mechanics", "p_casecluetable", i(c, "clue_id"))
                    .is_some_and(|r| i(r, "CaseID") == id)
                    && (0..=253402300799i64).contains(&i(c, "gain_time"))
                    && (0..=i64::from(u32::MAX)).contains(&i(c, "node_id"))
                    && (c["on_slot"] == true || i(c, "node_id") == 0 && c["deduced"] != true),
                "Stored clue invalid"
            );
            if c["on_slot"] == true && i(c, "node_id") != 0 {
                ensure!(nodes.insert(i(c, "node_id")), "Repeated occupied clue node");
            }
        }
        for e in evidence {
            ensure!(
                self.content
                    .row("case_mechanics", "p_caseevidencetable", i(e, "evidence_id"))
                    .is_some_and(|r| i(r, "CaseID") == id),
                "Stored evidence invalid"
            );
        }
        for key in ["published_phases", "ending_phases", "video_played_ids"] {
            let ids = numbers(s, key);
            ensure!(
                ids.iter().collect::<HashSet<_>>().len() == ids.len(),
                "Case list repeats identity"
            );
            for value in ids {
                if key == "video_played_ids" {
                    ensure!(
                        self.case_videos(id)?.contains(&value),
                        "Stored video unavailable"
                    );
                } else {
                    let stage = self.case_stage(value)?;
                    ensure!(
                        i(stage, "CaseID") == id
                            && if key == "published_phases" {
                                i(stage, "StageAdvanceType") == 3
                            } else {
                                i(stage, "EndingType") > 0
                            },
                        "Stored stage list invalid"
                    );
                }
            }
        }
        Ok(())
    }
    fn case_save(&self, s: &Value, unlocked: bool) -> Result<()> {
        self.validate_case(i(s, "case_id"), s)?;
        let b = self.catalog().encode("msg.ProcessingCase", s)?;
        ensure!(b.len() <= 65536, "Case storage exceeds bound");
        self.db()?.execute("INSERT INTO qy_case VALUES(?1,?2,?3,?4) ON CONFLICT(role,id) DO UPDATE SET unlocked=MAX(unlocked,excluded.unlocked),data=excluded.data",params![self.role()?,i(s,"case_id"),i64::from(unlocked),b])?;
        Ok(())
    }
    fn case_updated(&self, s: &Value) -> Result<Envelope> {
        self.r("SC_CASE_UPDATE_NTF", json!({"processing_case":s}))
    }
    fn case_unlocked(&self, id: i64) -> Result<bool> {
        Ok(self
            .content
            .row("case_mechanics", "p_casetable", id)
            .is_some()
            && self.case_read(id)?.1
            && !self.has_unlock("case_hidden", id)?)
    }
    pub(super) fn case_unlock(&self, id: i64) -> Result<Vec<Envelope>> {
        let (s, unlocked) = self.case_read(id)?;
        if unlocked && !self.has_unlock("case_hidden", id)? {
            return Ok(vec![]);
        }
        self.db()?.execute(
            "DELETE FROM qy_unlock WHERE role=?1 AND kind='case_hidden' AND id=?2",
            params![self.role()?, id],
        )?;
        self.case_save(&s, true)?;
        Ok(vec![self.r("SC_CASE_RECEIVE_NTF",json!({"case_id":id,"clue_status":s["clue_status"],"evidence_ids":rows(&s,"evidence_status").iter().map(|e|i(e,"evidence_id")).collect::<Vec<_>>()}))?])
    }
    pub(super) fn case_grant_evidence(&self, id: i64) -> Result<Vec<Envelope>> {
        let d = self
            .content
            .row("case_mechanics", "p_caseevidencetable", id)
            .ok_or_else(|| RuleViolation("Authored evidence unavailable".into()))?;
        let case = i(d, "CaseID");
        let (mut state, unlocked) = self.case_read(case)?;
        if rows(&state, "evidence_status")
            .iter()
            .any(|r| i(r, "evidence_id") == id)
        {
            return Ok(vec![]);
        }
        let mut evidence = rows(&state, "evidence_status").to_vec();
        evidence.push(json!({"evidence_id":id,"decrypted":false}));
        state["evidence_status"] = json!(evidence);
        self.case_save(&state, unlocked)?;
        Ok(if unlocked && !self.has_unlock("case_hidden", case)? {
            vec![self.r("SC_CASE_NEW_EVIDENCE_NTF", json!({"evidence_id":id}))?]
        } else {
            vec![]
        })
    }
    pub(super) fn case_hide(&self, id: i64) -> Result<Vec<Envelope>> {
        let (_, unlocked) = self.case_read(id)?;
        Ok(if self.unlock("case_hidden", id)? && unlocked {
            vec![self.r("SC_CASE_HIDE_NTF", json!({"case_id":id}))?]
        } else {
            vec![]
        })
    }
    pub(super) fn case_has_clue(&self, id: i64) -> Result<bool> {
        let Some(d) = self.content.row("case_mechanics", "p_casecluetable", id) else {
            return Ok(false);
        };
        Ok(rows(&self.case_read(i(d, "CaseID"))?.0, "clue_status")
            .iter()
            .any(|r| i(r, "clue_id") == id))
    }
    pub(super) fn case_grant_clue(&self, id: i64) -> Result<Vec<Envelope>> {
        let d = self
            .content
            .row("case_mechanics", "p_casecluetable", id)
            .ok_or_else(|| RuleViolation("Authored clue unavailable".into()))?;
        let case = i(d, "CaseID");
        let (mut s, unlocked) = self.case_read(case)?;
        if rows(&s, "clue_status")
            .iter()
            .any(|r| i(r, "clue_id") == id)
        {
            return Ok(vec![]);
        }
        let mut clues = rows(&s, "clue_status").to_vec();
        clues.push(json!({"clue_id":id,"on_slot":false,"node_id":0,"gain_time":crate::now(),"deduced":false}));
        s["clue_status"] = json!(clues);
        self.case_save(&s, unlocked)?;
        if !unlocked || self.has_unlock("case_hidden", case)? {
            return if i(d, "AutoUnlockCase") == 1 {
                self.case_unlock(case)
            } else {
                Ok(vec![])
            };
        }
        Ok(vec![self.r(
            "SC_CASE_NEW_CLUE_NTF",
            json!({"clue_id":id,"gain_time":crate::now()}),
        )?])
    }
    pub(super) fn case_finished_stage(&self, id: i64, stage: i64) -> Result<bool> {
        check(
            i(self.case_stage(stage)?, "CaseID") == id,
            "Case stage owner differs",
        )?;
        let (s, unlocked) = self.case_read(id)?;
        if !unlocked {
            return Ok(false);
        }
        if self
            .case_path(id, i(&s, "finished_phase"))?
            .contains(&stage)
        {
            return Ok(true);
        }
        for end in numbers(&s, "ending_phases") {
            if self.case_path(id, end)?.contains(&stage) {
                return Ok(true);
            }
        }
        Ok(false)
    }
    fn case_next(&self, s: &Value) -> Result<Vec<i64>> {
        let phase = i(s, "finished_phase");
        Ok(if phase == 0 {
            let root = i(self.case_definition(i(s, "case_id"))?, "StartStage");
            if root > 0 { vec![root] } else { vec![] }
        } else {
            numbers(self.case_stage(phase)?, "NextStageList")
        })
    }
    fn clues_ready(&self, s: &Value, stage: i64) -> Result<bool> {
        Ok(numbers(self.case_stage(stage)?, "ClueIDList")
            .iter()
            .all(|id| {
                rows(s, "clue_status")
                    .iter()
                    .any(|c| i(c, "clue_id") == *id && c["on_slot"] == true && c["deduced"] == true)
            }))
    }
    fn case_complete(&self, s: &mut Value, stage: i64, out: &mut Vec<Envelope>) -> Result<()> {
        let d = self.case_stage(stage)?;
        let id = i(s, "case_id");
        ensure!(i(d, "CaseID") == id, "Case stage owner differs");
        if self.unlock(&format!("case_stage_{id}"), stage)? {
            for task in numbers(d, "AfterTaskID") {
                check(
                    self.content.tasks.contains_key(&(1, task)),
                    "Case follow-up quest unavailable",
                )?;
                if self.quest(1, task)?.is_none() {
                    out.push(self.quest_notification(
                        self.quest_begin(1, task)?,
                        "ETASK_ACTION_UPDATE_TYPE_NEW",
                    )?);
                }
            }
            let mut clues = rows(s, "clue_status").to_vec();
            for clue in numbers(d, "GiveClueIDList") {
                if clues.iter().any(|r| i(r, "clue_id") == clue) {
                    continue;
                }
                clues.push(json!({"clue_id":clue,"gain_time":crate::now(),"on_slot":false,"node_id":0,"deduced":false}));
                out.push(self.r(
                    "SC_CASE_NEW_CLUE_NTF",
                    json!({"clue_id":clue,"gain_time":crate::now()}),
                )?);
            }
            s["clue_status"] = json!(clues);
        }
        s["finished_phase"] = json!(stage);
        if i(d, "EndingType") > 0 {
            let mut endings = numbers(s, "ending_phases");
            endings.push(stage);
            endings.sort_unstable();
            endings.dedup();
            s["ending_phases"] = json!(endings);
        }
        Ok(())
    }
    fn case_auto(&self, s: &mut Value, out: &mut Vec<Envelope>) -> Result<()> {
        for _ in 0..2048 {
            let mut candidates = Vec::new();
            for id in self.case_next(s)? {
                if i(self.case_stage(id)?, "StageAdvanceType") == 1 && self.clues_ready(s, id)? {
                    candidates.push(id);
                }
            }
            if candidates.len() != 1 {
                if candidates.len() > 1 {
                    tracing::warn!(event = "CASE_BRANCH_PENDING", case_id = i(s, "case_id"));
                }
                return Ok(());
            }
            self.case_complete(s, candidates[0], out)?;
        }
        anyhow::bail!("Case automatic chain exceeds bound")
    }
    pub(super) fn case_advance_task(&self, id: i64, stage: i64) -> Result<Vec<Envelope>> {
        check(self.case_unlocked(id)?, "Case locked")?;
        if self.case_finished_stage(id, stage)? {
            return Ok(vec![]);
        }
        self.economic_tx(|| {
            let mut s = self.case_read(id)?.0;
            let mut out = Vec::new();
            self.case_auto(&mut s, &mut out)?;
            check(
                self.case_next(&s)?.contains(&stage)
                    && i(self.case_stage(stage)?, "StageAdvanceType") == 2
                    && self.clues_ready(&s, stage)?,
                "Case task stage not next eligible stage",
            )?;
            self.case_complete(&mut s, stage, &mut out)?;
            self.case_auto(&mut s, &mut out)?;
            self.case_save(&s, true)?;
            out.push(self.case_updated(&s)?);
            Ok(out)
        })
    }
    fn case_videos(&self, id: i64) -> Result<HashSet<i64>> {
        let Some(ui) = self.content.row("case_mechanics", "c_caseuitable", id) else {
            return Ok(HashSet::new());
        };
        let mut ids = vec![i(ui, "InitialPerformID"), i(ui, "AcceptPerformID")];
        for stage in numbers(ui, "StageIDList") {
            if let Some(s) = self
                .content
                .row("case_mechanics", "c_casestagetable", stage)
            {
                ids.push(i(s, "StagePerformID"));
            }
        }
        Ok(ids
            .into_iter()
            .filter(|id| {
                self.content
                    .row("case_mechanics", "c_caseperform", *id)
                    .is_some()
            })
            .collect())
    }
    fn clue_case(&self, ids: &[i64]) -> Result<i64> {
        check(
            (1..=128).contains(&ids.len()) && ids.iter().collect::<HashSet<_>>().len() == ids.len(),
            "Clue selection invalid",
        )?;
        let mut cases = HashSet::new();
        for id in ids {
            let row = self.content.row("case_mechanics", "p_casecluetable", *id);
            self.case_error(row.is_some(), "CLUE_NOT_EXIST")?;
            cases.insert(i(row.unwrap(), "CaseID"));
        }
        check(cases.len() == 1, "Clues have different case owners")?;
        let id = *cases.iter().next().unwrap();
        self.case_error(self.case_unlocked(id)?, "NOT_EXIST")?;
        Ok(id)
    }
    fn clue_nodes(&self, s: &Value, clue: i64) -> Result<HashSet<i64>> {
        let next = self.case_next(s)?;
        let client: HashSet<_> = self
            .content
            .table("case_mechanics", "c_casestagetable")
            .iter()
            .filter(|r| next.contains(&i(r, "ServerStageID")))
            .map(|r| i(r, "ID"))
            .collect();
        let mut nodes = self
            .content
            .table("case_mechanics", "c_casestageclueplacement")
            .iter()
            .filter(|r| {
                i(r, "CaseID") == i(s, "case_id")
                    && i(r, "ClueID") == clue
                    && client.contains(&i(r, "StageID"))
            })
            .map(|r| i(r, "NodeID"))
            .collect::<HashSet<_>>();
        if nodes.is_empty()
            && let Some(ui) = self
                .content
                .row("case_mechanics", "c_caseclueuitable", clue)
        {
            nodes.extend(numbers(ui, "NodeID"));
        }
        Ok(nodes)
    }
}
