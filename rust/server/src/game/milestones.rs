use super::economy::check;
use super::progression::reward_pairs;
use super::*;
use rusqlite::params;
#[derive(Clone, Default)]
pub(super) struct MenuState {
    newbie: Option<Value>,
    achievements: Option<Value>,
}
impl Game {
    pub(super) fn menu_updates(&mut self, before: u64, sent: &[Envelope]) -> Result<Vec<Envelope>> {
        for e in sent {
            let id = e.command()?;
            if [
                self.catalog().ids["SC_NEWBIE_GET_DATA_RESPONSE"],
                self.catalog().ids["SC_NEWBIE_PROGRESS_UPDATE_NTF"],
            ]
            .contains(&id)
            {
                let decoded = self
                    .catalog()
                    .decode(self.catalog().command_type(id)?, &e.body)?;
                if i(&decoded, "result") == 0 {
                    self.menu.newbie = Some(self.newbie_data()?);
                }
            }
            if id == self.catalog().ids["SC_ACHIEVEMENT_QUERY"] {
                let d = self
                    .catalog()
                    .decode(self.catalog().command_type(id)?, &e.body)?;
                if i(&d, "result") == 0 {
                    self.menu.achievements = Some(d["data"].clone());
                }
            }
        }
        if self.db()?.total_changes() == before {
            return Ok(vec![]);
        }
        let mut output = Vec::new();
        if let Some(previous) = &self.menu.newbie {
            let data = self.newbie_data()?;
            let changed = |row: &Value, list: &str, id: &str, fields: &[&str]| {
                rows(previous, list)
                    .iter()
                    .find(|old| i(old, id) == i(row, id))
                    .is_none_or(|old| fields.iter().any(|key| old[*key] != row[*key]))
            };
            let targets = rows(&data, "newbies")
                .iter()
                .filter(|r| {
                    changed(
                        r,
                        "newbies",
                        "newbie_id",
                        &["progress", "is_finish", "is_reward"],
                    )
                })
                .cloned()
                .collect::<Vec<_>>();
            let stages = rows(&data, "stages")
                .iter()
                .filter(|r| changed(r, "stages", "stage_id", &["is_unlocked", "is_reward"]))
                .cloned()
                .collect::<Vec<_>>();
            if !targets.is_empty() || !stages.is_empty() {
                output.push(self.r(
                    "SC_NEWBIE_PROGRESS_UPDATE_NTF",
                    json!({"newbies":targets,"stages":stages}),
                )?);
            }
            self.menu.newbie = Some(data);
        }
        if let Some(previous) = &self.menu.achievements {
            let data = self.achievement_data()?;
            for row in rows(&data, "achievement_list") {
                let old = rows(previous, "achievement_list")
                    .iter()
                    .find(|old| i(old, "achievement_id") == i(row, "achievement_id"));
                if old.is_none_or(|old| {
                    i(old, "progress") != i(row, "progress")
                        || i(old, "finish_time") != i(row, "finish_time")
                }) {
                    output.push(self.r("SC_ACHIEVEMENT_COMPLETE_NOTIFY",json!({"achievement_id":i(row,"achievement_id"),"progress":i(row,"progress"),"finish_time":i(row,"finish_time")}))?);
                }
            }
            self.menu.achievements = Some(data);
        }
        Ok(output)
    }
    fn objective(&self, kind: &str, d: &Value) -> Result<(i64, i64)> {
        let id = i(d, "ID");
        let goal = i(d, "NeedCount");
        ensure!(
            goal > 0 && goal <= i64::from(u32::MAX),
            "Objective goal outside bound"
        );
        let saved = query(
            self.db()?,
            "SELECT progress,finished FROM qy_objective_progress WHERE role=?1 AND kind=?2 AND id=?3",
            params![self.role()?, kind, id],
        )?;
        let progress = self
            .event_progress(i(d, "SubType"), rows(d, "Args"))?
            .unwrap_or(0)
            .clamp(0, goal)
            .max(saved.first().map_or(0, |r| i(r, "progress")));
        let mut finished = saved.first().map_or(0, |r| i(r, "finished"));
        if progress >= goal && finished == 0 {
            finished = crate::now() as i64;
        }
        if saved.is_empty() || saved[0]["progress"] != progress || saved[0]["finished"] != finished
        {
            self.db()?.execute("INSERT INTO qy_objective_progress VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,kind,id) DO UPDATE SET progress=excluded.progress,finished=excluded.finished",params![self.role()?,kind,id,progress,finished])?;
        }
        Ok((progress, finished))
    }
    fn newbie_data(&self) -> Result<Value> {
        let mut targets = Vec::new();
        for d in self.content.table("menus", "p_newbietable") {
            let (p, f) = self.objective("newbie", d)?;
            targets.push(json!({"newbie_id":i(d,"ID"),"progress":p,"is_finish":f>0,"is_reward":self.has_unlock("newbie_claim",i(d,"ID"))?}));
        }
        targets.sort_by_key(|r| i(r, "newbie_id"));
        let mut ids: Vec<_> = self
            .content
            .table("menus", "p_newbiestagetable")
            .iter()
            .map(|r| i(r, "ID"))
            .collect();
        ids.sort_unstable();
        let mut stages = Vec::new();
        for (n, &id) in ids.iter().enumerate() {
            let prior: Vec<_> = if n == 0 {
                vec![]
            } else {
                self.content
                    .table("menus", "p_newbietable")
                    .iter()
                    .filter(|r| i(r, "StageID") == ids[n - 1])
                    .collect()
            };
            let unlocked = n == 0
                || stages
                    .last()
                    .is_some_and(|s: &Value| s["is_unlocked"] == true)
                    && !prior.is_empty()
                    && prior.iter().all(|r| {
                        targets
                            .iter()
                            .any(|t| i(t, "newbie_id") == i(r, "ID") && t["is_finish"] == true)
                    });
            stages.push(json!({"stage_id":id,"is_unlocked":unlocked,"is_reward":self.has_unlock("newbie_stage_claim",id)?}));
        }
        Ok(json!({"result":0,"stages":stages,"newbies":targets}))
    }
    fn achievement_data(&self) -> Result<Value> {
        let mut achievements = Vec::new();
        for d in self.content.table("menus", "p_achievementtable") {
            let (p, f) = self.objective("achievement", d)?;
            achievements.push(json!({"achievement_id":i(d,"ID"),"progress":p,"finish_time":f,"is_rewarded":self.has_unlock("achievement_claim",i(d,"ID"))?}));
        }
        achievements.sort_by_key(|r| i(r, "achievement_id"));
        let mut groups = Vec::new();
        for d in self.content.table("menus", "p_achievementgrouptable") {
            let id = i(d, "ID");
            let members: Vec<_> = self
                .content
                .table("menus", "p_achievementtable")
                .iter()
                .filter(|r| i(r, "GroupID") == id)
                .collect();
            let states: Vec<_> = members
                .iter()
                .filter_map(|r| {
                    achievements
                        .iter()
                        .find(|a| i(a, "achievement_id") == i(r, "ID"))
                })
                .collect();
            let finished = if !members.is_empty()
                && states.len() == members.len()
                && states.iter().all(|r| i(r, "finish_time") > 0)
            {
                states.iter().map(|r| i(r, "finish_time")).max().unwrap()
            } else {
                0
            };
            groups.push(json!({"achievement_group_id":id,"finish_time":finished,"is_rewarded":self.has_unlock("achievement_group_claim",id)?}));
        }
        groups.sort_by_key(|r| i(r, "achievement_group_id"));
        Ok(json!({"achievement_list":achievements,"achievement_group_list":groups}))
    }
    pub(super) fn milestones(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let out = match name {
            "CS_NEWBIE_GET_DATA_REQUEST" => {
                vec![self.r("SC_NEWBIE_GET_DATA_RESPONSE", self.newbie_data()?)?]
            }
            "CS_ACHIEVEMENT_QUERY" => vec![self.r(
                "SC_ACHIEVEMENT_QUERY",
                json!({"result":0,"data":self.achievement_data()?}),
            )?],
            "CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST" | "CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST" => {
                let stage = name == "CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST";
                let field = if stage { "stage_id" } else { "newbie_id" };
                let id = i(r, field);
                let kind = if stage {
                    "newbie_stage_claim"
                } else {
                    "newbie_claim"
                };
                let response = if stage {
                    "SC_NEWBIE_CLAIM_STAGE_REWARD_RESPONSE"
                } else {
                    "SC_NEWBIE_CLAIM_NEWBIE_REWARD_RESPONSE"
                };
                let fields = json!({field:id});
                let op = self.economic_tx(|| {
                    let d = self.content.row(
                        "menus",
                        if stage {
                            "p_newbiestagetable"
                        } else {
                            "p_newbietable"
                        },
                        id,
                    );
                    check(d.is_some(), "Unknown Phase Plan reward")?;
                    let d = d.unwrap();
                    let mut v = fields.clone();
                    v["result"] = json!(0);
                    if self.has_unlock(kind, id)? {
                        return Ok(vec![self.r(response, v)?]);
                    }
                    let data = self.newbie_data()?;
                    let target_stage = if stage { id } else { i(d, "StageID") };
                    check(
                        rows(&data, "stages")
                            .iter()
                            .any(|r| i(r, "stage_id") == target_stage && r["is_unlocked"] == true),
                        "Phase Plan stage locked",
                    )?;
                    let goals: Vec<_> = rows(&data, "newbies")
                        .iter()
                        .filter(|r| {
                            if stage {
                                self.content
                                    .row("menus", "p_newbietable", i(r, "newbie_id"))
                                    .is_some_and(|d| i(d, "StageID") == id)
                            } else {
                                i(r, "newbie_id") == id
                            }
                        })
                        .collect();
                    check(
                        !goals.is_empty() && goals.iter().all(|r| r["is_finish"] == true),
                        "Phase Plan goal not reached",
                    )?;
                    let mut out = vec![self.r(response, v)?];
                    out.extend(self.grant_assets(
                        &reward_pairs(d, "Reward")?,
                        &format!("{kind}:{id}"),
                        self.content.enum_value(
                            "EnmItemReason",
                            if stage {
                                "ENM_ITEM_CHANGE_NEWBIE_STAGE_REWARD"
                            } else {
                                "ENM_ITEM_CHANGE_NEWBIE_EVENT_REWARD"
                            },
                        )?,
                    )?);
                    self.unlock(kind, id)?;
                    let mut update = self.newbie_data()?;
                    update.as_object_mut().unwrap().remove("result");
                    out.push(self.r("SC_NEWBIE_PROGRESS_UPDATE_NTF", update)?);
                    Ok(out)
                });
                self.economic_result(op, response, fields)?
            }
            "CS_ACHIEVEMENT_CLAIM_REWARD" => {
                let ids = super::economy::numbers(r, "all_achievement_ids");
                let groups = super::economy::numbers(r, "all_achievement_group_ids");
                let valid = (1..=128).contains(&(ids.len() + groups.len()))
                    && ids.iter().collect::<HashSet<_>>().len() == ids.len()
                    && groups.iter().collect::<HashSet<_>>().len() == groups.len()
                    && ids.iter().all(|id| {
                        self.content
                            .row("menus", "p_achievementtable", *id)
                            .is_some()
                    })
                    && groups.iter().all(|id| {
                        self.content
                            .row("menus", "p_achievementgrouptable", *id)
                            .is_some()
                    });
                if !valid {
                    vec![self.r(
                        "SC_ACHIEVEMENT_CLAIM_REWARD",
                        json!({"result":self.invalid()?}),
                    )?]
                } else {
                    let data = self.achievement_data()?;
                    let mut claimed = Vec::new();
                    let mut group_claimed = Vec::new();
                    let mut changes = Vec::new();
                    for (group, values) in [(false, &ids), (true, &groups)] {
                        let kind = if group {
                            "achievement_group_claim"
                        } else {
                            "achievement_claim"
                        };
                        for &id in values {
                            let target = if group {
                                &mut group_claimed
                            } else {
                                &mut claimed
                            };
                            if self.has_unlock(kind, id)? {
                                target.push(id);
                                continue;
                            }
                            let state = rows(
                                &data,
                                if group {
                                    "achievement_group_list"
                                } else {
                                    "achievement_list"
                                },
                            )
                            .iter()
                            .find(|r| {
                                i(
                                    r,
                                    if group {
                                        "achievement_group_id"
                                    } else {
                                        "achievement_id"
                                    },
                                ) == id
                            })
                            .context("Objective state missing")?;
                            if i(state, "finish_time") == 0 {
                                continue;
                            }
                            let result = self.economic_tx(|| {
                                let d = self
                                    .content
                                    .row(
                                        "menus",
                                        if group {
                                            "p_achievementgrouptable"
                                        } else {
                                            "p_achievementtable"
                                        },
                                        id,
                                    )
                                    .unwrap();
                                let out = self.grant_assets(
                                    &reward_pairs(d, "Reward")?,
                                    &format!("{kind}:{id}"),
                                    self.content.enum_value(
                                        "EnmItemReason",
                                        "ENM_ITEM_CHANGE_ACHIEVEMENT",
                                    )?,
                                )?;
                                self.unlock(kind, id)?;
                                Ok(out)
                            });
                            match result {
                                Ok(v) => {
                                    target.push(id);
                                    changes.extend(v)
                                }
                                Err(e)
                                    if e.downcast_ref::<super::economy::RuleViolation>()
                                        .is_some() => {}
                                Err(e) => return Err(e),
                            }
                        }
                    }
                    let mut out=vec![self.r("SC_ACHIEVEMENT_CLAIM_REWARD",json!({"result":if claimed.is_empty()&&group_claimed.is_empty(){self.invalid()?}else{0},"all_achievement_ids":claimed,"all_achievement_group_ids":group_claimed}))?];
                    out.extend(self.batch(changes)?);
                    out
                }
            }
            _ => return Ok(None),
        };
        Ok(Some(out))
    }
}
