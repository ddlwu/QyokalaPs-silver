use super::economy::{check, numbers};
use super::progression::reward_pairs;
use super::*;
use rusqlite::params;
impl Game {
    fn activity_tasks(&self, id: i64) -> Vec<&Value> {
        let groups: HashSet<_> = rows(&self.content.systems["tables"], "p_activitytaskgrouptable")
            .iter()
            .filter(|r| i(r, "ActivityId") == id)
            .map(|r| i(r, "ID"))
            .collect();
        let mut tasks: Vec<_> = rows(&self.content.systems["tables"], "p_activitytasktable")
            .iter()
            .filter(|r| groups.contains(&i(r, "GroupId")))
            .collect();
        tasks.sort_by_key(|r| i(r, "ID"));
        tasks
    }
    fn activity_state(&self, row: &Value) -> Result<Value> {
        let goal = i(row, "NeedCount");
        ensure!(
            (1..=i64::from(u32::MAX)).contains(&goal),
            "Activity goal exceeds bound"
        );
        let group = rows(&self.content.systems["tables"], "p_activitytaskgrouptable")
            .iter()
            .find(|r| i(r, "ID") == i(row, "GroupId"))
            .context("Activity group missing")?;
        let mut available = i(group, "ResetDuration") == 0 && i(group, "UnlockTimeOffset") == 0;
        if i(row, "UnlockTaskID") > 0 {
            available &= self.event_progress(
                i(&self.content.systems["enums"]["GlobalEventSub"], "GES_Task"),
                &[json!(i(row, "UnlockTaskID").to_string())],
            )? == Some(1);
        }
        let progress = if available {
            self.event_progress(i(row, "SubType"), rows(row, "Args"))?
                .unwrap_or(0)
                .clamp(0, goal)
        } else {
            0
        };
        let claimed = !query(
            self.db()?,
            "SELECT 1 AS present FROM qy_activity_claim WHERE role=?1 AND task=?2",
            params![self.role()?, i(row, "ID")],
        )?
        .is_empty();
        Ok(
            json!({"activity_task_id":i(row,"ID"),"progress":progress,"is_finished":progress>=goal,"has_claimed":claimed}),
        )
    }
    fn signin_rows(&self, id: i64) -> Vec<&Value> {
        let mut rows: Vec<_> = self
            .content
            .table("events", "p_signinactivityrewardtable")
            .iter()
            .filter(|r| i(r, "ActivityID") == id)
            .collect();
        rows.sort_by_key(|r| i(r, "Day"));
        rows
    }
    fn offered_activity(&self, id: i64) -> bool {
        !self.signin_rows(id).is_empty()
            || self.content.domain("events_policy")["permanent_task_activities"] == true
                && rows(&self.content.systems["tables"], "p_activitytaskgrouptable")
                    .iter()
                    .any(|r| {
                        i(r, "ActivityId") == id
                            && i(r, "ResetDuration") == 0
                            && i(r, "UnlockTimeOffset") == 0
                    })
    }
    fn attendance(&self, id: i64, maximum: usize) -> Result<i64> {
        let key = format!("signin_attendance_{}_{id}", self.role()?);
        let b = self.feature_bytes(&key)?;
        let s = if b.is_empty() {
            json!({})
        } else {
            serde_json::from_slice(&b)?
        };
        let mut count = i(&s, "days");
        let previous = s["date"].as_str().unwrap_or("");
        ensure!(
            (0..=maximum as i64).contains(&count) && (previous.is_empty() || valid_day(previous)),
            "Stored sign-in attendance invalid"
        );
        let today = super::gacha::day(
            crate::now() as i64,
            i(self.content.domain("events_policy"), "reset_offset_minutes"),
        );
        if count < maximum as i64 && today.as_str() > previous {
            count += 1;
            self.set_feature_bytes(
                &key,
                &serde_json::to_vec(&json!({"days":count,"date":today}))?,
            )?;
        }
        Ok(count)
    }
    fn signin_data(&self, id: i64) -> Result<Value> {
        let rewards = self.signin_rows(id);
        let count = self.attendance(id, rewards.len())?;
        let claimed = self.unlocks(&format!("signin_{id}"))?;
        let mut configs = Vec::new();
        for r in &rewards {
            configs.push(json!({"day":i(r,"Day"),"items":reward_pairs(r,"Items")?.iter().map(|(id,count)|json!({"item_id":id,"count":count})).collect::<Vec<_>>()}));
        }
        Ok(
            json!({"activity_id":id,"signin_datas":rewards.iter().map(|r|json!({"day":i(r,"Day"),"is_signed_in":i(r,"Day")<=count,"has_claimed":claimed.contains(&i(r,"Day"))})).collect::<Vec<_>>(),"reward_confs":configs}),
        )
    }
    pub(super) fn events(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let id = i(r, "activity_id");
        let out=match name{
        "CS_ACTIVITY_LIST_REQ"=>{let mut activities:Vec<_>=self.content.table("events","p_newactivitytable").iter().filter(|r|self.offered_activity(i(r,"ID"))).collect();activities.sort_by_key(|r|(-i(r,"SortID"),i(r,"ID")));let state=self.content.enum_value("EnmActivityState","ENM_ACTIVITY_STATE_RUNNING")?;vec![self.r("SC_ACTIVITY_LIST_RES",json!({"result":0,"activity_list":{"activity_infos":activities.iter().map(|r|json!({"activity_id":i(r,"ID"),"activity_type":i(r,"Type"),"start_time":0,"end_time":0,"state":state,"sort_id":i(r,"SortID"),"show_permanent_in_limited_tab":i(r,"ShowUnlimitedActivityInLimitedTab"),"lock_display":i(r,"LockDisplay"),"feature_lock":i(r,"FeatureLock")})).collect::<Vec<_>>()}}))?]},
        "CS_ACTIVITY_UNLOCK_REQ"=>vec![self.r("SC_ACTIVITY_UNLOCK_RES",json!({"result":if self.offered_activity(id){0}else{self.invalid()?},"activity_id":id}))?],
        "CS_SIGNIN_ACTIVITY_DATA"=>{if self.signin_rows(id).is_empty(){vec![self.r("SC_SIGNIN_ACTIVITY_DATA",json!({"result":self.invalid()?}))?]}else{vec![self.r("SC_SIGNIN_ACTIVITY_DATA",json!({"result":0,"activity_data":self.signin_data(id)?}))?]}},
        "CS_SIGNIN_ACTIVITY_REWARD"=>{let result=self.economic_tx(||{let rewards=self.signin_rows(id);check(!rewards.is_empty(),"Unknown attendance activity")?;let attendance=self.attendance(id,rewards.len())?;let claimed=self.unlocks(&format!("signin_{id}"))?;let mut last=claimed.iter().copied().max().unwrap_or(0);let mut changes=Vec::new();let mut granted=Vec::new();for r in rewards.into_iter().filter(|r|i(r,"Day")<=attendance&&!claimed.contains(&i(r,"Day"))){for (mut item,count) in reward_pairs(r,"Items")?{check(self.supports_item(item),"Sign-in reward is unsupported")?;let d=self.content.item(item).unwrap();if i(d,"UseType")==self.effect("AddCharacter")&&self.owned(item)?!=0{item=i(self.content.row("catalog","p_charactertable",numbers(d,"Param").first().copied().unwrap_or(0)).context("Sign-in character missing")?,"Awaken_Item_Id");check(self.supports_item(item),"Duplicate awakening item unsupported")?;}changes.extend(self.exchange(&[],&[(item,count)],&format!("signin:{id}:{}",i(r,"Day")),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TASK_ACTIVITY")?)?);granted.push(json!({"item_id":item,"count":count}));}last=i(r,"Day");self.unlock(&format!("signin_{id}"),last)?;}
            let mut out=vec![self.r("SC_SIGNIN_ACTIVITY_REWARD",json!({"result":0,"activity_id":id,"day":last,"reward_items":granted}))?];out.extend(self.batch(changes)?);out.push(self.r("SC_SIGNIN_ACTIVITY_DATA",json!({"result":0,"activity_data":self.signin_data(id)?}))?);Ok(out)});self.economic_result(result,"SC_SIGNIN_ACTIVITY_REWARD",json!({"activity_id":id}))?},
        "CS_TASK_ACTIVITY_DATA_REQ"=>{let tasks=self.activity_tasks(id);vec![self.r("SC_TASK_ACTIVITY_DATA_RSP",json!({"result":if tasks.is_empty(){self.invalid()?}else{0},"activity_id":id,"activity_data":tasks.iter().map(|r|self.activity_state(r)).collect::<Result<Vec<_>>>()?}))?]},
        "CS_TASK_ACTIVITY_REWARD_REQ"|"CS_TASK_ACTIVITY_CLAIM_ALL_REQ"=>{let all=name=="CS_TASK_ACTIVITY_CLAIM_ALL_REQ";let task=i(r,"activity_task_id");let reply=if all{"SC_TASK_ACTIVITY_CLAIM_ALL_RSP"}else{"SC_TASK_ACTIVITY_REWARD_RSP"};let fields=if all{json!({"activity_id":id})}else{json!({"activity_task_id":task})};let result=self.economic_tx(||{let requested=if all{self.activity_tasks(id)}else{rows(&self.content.systems["tables"],"p_activitytasktable").iter().filter(|r|i(r,"ID")==task).collect::<Vec<_>>()};check((1..=128).contains(&requested.len()),"Invalid activity reward selection")?;let activity=if all{id}else{let group=rows(&self.content.systems["tables"],"p_activitytaskgrouptable").iter().find(|r|i(r,"ID")==i(requested[0],"GroupId")).context("Activity group missing")?;i(group,"ActivityId")};let mut claims=Vec::new();let mut changes=Vec::new();let mut granted=Vec::new();for row in requested{let s=self.activity_state(row)?;if s["has_claimed"]==true{continue}
if s["is_finished"]!=true{if all{continue}check(false,"Activity goal not reached")?;}let rewards=reward_pairs(row,"Reward")?;changes.extend(self.exchange(&[],&rewards,&format!("activity:{}",i(row,"ID")),self.content.enum_value("EnmItemReason","ENM_ITEM_CHANGE_TASK_ACTIVITY")?)?);self.db()?.execute("INSERT INTO qy_activity_claim VALUES(?1,?2)",params![self.role()?,i(row,"ID")])?;claims.push(i(row,"ID"));granted.extend(rewards.iter().map(|(id,count)|json!({"item_id":id,"count":count})));}
            let mut v=fields.clone();v["result"]=json!(0);v[if all{"claimed_task_ids"}else{"reward_items"}]=if all{json!(claims)}else{json!(granted)};let mut out=vec![self.r(reply,v)?];out.extend(self.batch(changes)?);out.push(self.r("SC_TASK_ACTIVITY_DATA_RSP",json!({"result":0,"activity_id":activity,"activity_data":self.activity_tasks(activity).iter().map(|r|self.activity_state(r)).collect::<Result<Vec<_>>>()?}))?);Ok(out)});self.economic_result(result,reply,fields)?},
        "CS_REQ_ABYSS_INFO"=>{let mut active=Vec::new();let mut list=Vec::new();let offset=i(self.content.domain("events_policy"),"reset_offset_minutes");for row in self.content.table("events","p_abysstable"){let id=i(row,"ID");let start=epoch(row["StartTime"].as_str().unwrap_or(""),offset)?;let end=epoch(row["EndTime"].as_str().unwrap_or(""),offset)?;let now=crate::now() as i64;if now>=start&&(end==0||now<=end){active.push(json!({"abyss_id":id,"start_time":start,"end_time":end}));}let mut layers:Vec<_>=self.content.table("events","p_abysslayertable").iter().filter(|r|i(r,"AbyssID")==id).map(|r|json!({"layer":i(r,"LayerIndex"),"room_list":[],"star":0,"is_passed":false})).collect();layers.sort_by_key(|r|i(r,"layer"));list.push(json!({"abyss_id":id,"layer_list":layers,"star_total":0,"star_awarded":0}));}list.sort_by_key(|r|i(r,"abyss_id"));active.sort_by_key(|r|i(r,"abyss_id"));vec![self.r("SC_RES_ABYSS_INFO",json!({"result":0,"abyss_data":{"abyss_list":list,"cur_abyss_id":0,"cur_layer":0,"cur_room":0},"active_abyss_list":active}))?]},
        _=>return Ok(None)};
        Ok(Some(out))
    }
}
fn valid_date(y: i64, m: i64, d: i64) -> bool {
    let days = match m {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 => {
            if y % 4 == 0 && (y % 100 != 0 || y % 400 == 0) {
                29
            } else {
                28
            }
        }
        _ => 0,
    };
    (1..=9999).contains(&y) && d > 0 && d <= days
}
pub(super) fn valid_day(s: &str) -> bool {
    s.len() == 8
        && s.bytes().all(|b| b.is_ascii_digit())
        && valid_date(
            s[..4].parse().unwrap_or(0),
            s[4..6].parse().unwrap_or(0),
            s[6..].parse().unwrap_or(0),
        )
}
pub fn epoch(s: &str, offset: i64) -> Result<i64> {
    if s.is_empty() {
        return Ok(0);
    }
    ensure!(
        s.len() == 19
            && s.is_ascii()
            && s.as_bytes()[4] == b'-'
            && s.as_bytes()[7] == b'-'
            && s.as_bytes()[10] == b' '
            && s.as_bytes()[13] == b':'
            && s.as_bytes()[16] == b':',
        "Invalid authored schedule"
    );
    let number = |a, b| -> Result<i64> {
        let text = &s[a..b];
        ensure!(
            text.bytes().all(|b| b.is_ascii_digit()),
            "Nondecimal schedule component"
        );
        Ok(text.parse()?)
    };
    let y = number(0, 4)?;
    let m = number(5, 7)?;
    let d = number(8, 10)?;
    let h = number(11, 13)?;
    let minute = number(14, 16)?;
    let second = number(17, 19)?;
    ensure!(
        valid_date(y, m, d)
            && (0..24).contains(&h)
            && (0..60).contains(&minute)
            && (0..60).contains(&second)
            && (-840..=840).contains(&offset),
        "Authored schedule outside range"
    );
    let y = y - i64::from(m <= 2);
    let era = y.div_euclid(400);
    let year = y - era * 400;
    let month = m + if m > 2 { -3 } else { 9 };
    let days =
        era * 146097 + year * 365 + year / 4 - year / 100 + (153 * month + 2) / 5 + d - 1 - 719468;
    let seconds = days * 86400 + h * 3600 + minute * 60 + second - offset * 60;
    ensure!(
        (0..=i64::from(u32::MAX)).contains(&seconds),
        "Schedule exceeds native range"
    );
    Ok(seconds)
}
