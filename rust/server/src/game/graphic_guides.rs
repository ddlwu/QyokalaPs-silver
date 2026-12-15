use super::economy::{check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    fn graphic_condition(&self, id: i64) -> Result<bool> {
        if id == 0 || self.has_unlock("condition", id)? {
            return Ok(true);
        }
        let c = rows(&self.content.systems["tables"], "p_unlockconditiontable")
            .iter()
            .find(|r| i(r, "ID") == id);
        let Some(c) = c else { return Ok(false) };
        let events = numbers(c, "FinishEvents");
        if !(1..=64).contains(&events.len()) {
            return Ok(false);
        }
        let mut states = Vec::new();
        for event in events {
            let r = rows(&self.content.seeds.graphics, "unlock_events")
                .iter()
                .find(|r| i(r, "ID") == event);
            states.push(if let Some(r) = r {
                let p = self.event_progress(i(r, "SubType"), rows(r, "Args"))?;
                i(r, "NeedCount") > 0 && p.is_some_and(|v| v >= i(r, "NeedCount"))
            } else {
                false
            });
        }
        let enums = &self.content.seeds.graphics["unlock_types"];
        let ready = if i(c, "UnlockType") == i(enums, "UnlockAnd") {
            states.iter().all(|v| *v)
        } else {
            i(c, "UnlockType") == i(enums, "UnlockOr") && states.iter().any(|v| *v)
        };
        if ready {
            self.unlock("condition", id)?;
        }
        Ok(ready)
    }
    pub(super) fn graphic_guides(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name != "CS_REQ_READ_GUIDE" {
            return Ok(None);
        }
        let ids = numbers(r, "guide_id");
        let result=self.economic_tx(||{check((1..=128).contains(&ids.len())&&ids.iter().collect::<HashSet<_>>().len()==ids.len()&&ids.iter().all(|id|rows(&self.content.seeds.graphics,"guides").iter().any(|r|i(r,"ID")==*id)),"Invalid graphic guide selection")?;let mut changes=Vec::new();for &id in &ids{if self.has_unlock("graphic_guide",id)?{continue}let d=rows(&self.content.seeds.graphics,"guides").iter().find(|r|i(r,"ID")==id).unwrap();check(self.graphic_condition(i(d,"unlockCondition"))?,"Graphic guide locked")?;if i(d,"DropID")>0{let source=format!("graphic-guide:{id}");let (_,n)=self.reward(&source,i(d,"DropID"))?;check(query(self.db()?,"SELECT state FROM qy_reward_receipt WHERE role=?1 AND source=?2",params![self.role()?,source])?.first().is_some_and(|r|r["state"]=="granted"),"Graphic guide reward unavailable")?;changes.extend(n);}self.unlock("graphic_guide",id)?;}let state=self.content.enum_value("EnmGuideState","ENM_GUIDE_STATE_READED")?;let mut out=vec![self.r("SC_RES_READ_GUIDE",json!({"result":0,"guide_info":ids.iter().map(|id|json!({"guide_id":id,"state":state})).collect::<Vec<_>>()}))?];out.extend(self.batch(changes)?);Ok(out)});
        Ok(Some(self.economic_result(
            result,
            "SC_RES_READ_GUIDE",
            json!({}),
        )?))
    }
}
