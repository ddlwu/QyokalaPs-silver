use super::economy::{RuleViolation, check, numbers};
use super::*;
use std::sync::atomic::{AtomicU64, Ordering};
static NEXT: AtomicU64 = AtomicU64::new(4_000_000_000);
#[derive(Clone, Default)]
pub(super) struct TemporaryState {
    pub current: Option<Value>,
    pub characters: HashMap<i64, Value>,
}
impl Game {
    pub(super) fn current_team(&self) -> Result<Value> {
        if let Some(team) = &self.temporary.current {
            return Ok(team.clone());
        }
        let (team, slot) = self.team()?;
        Ok(
            json!({"team_type":self.content.enum_value("EnmTmpTeamType","ENM_TMP_TEAM_TYPE_NONE")?,"using_member_slot":slot,"team_data":team,"team_src":{}}),
        )
    }
    pub(super) fn temporary_teams(
        &mut self,
        name: &str,
        r: &Value,
    ) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_TMP_CHARACTER_LIST_REQ" {
            let mut list = self
                .temporary
                .characters
                .values()
                .cloned()
                .collect::<Vec<_>>();
            list.sort_by_key(|r| i(r, "inst_id"));
            return Ok(Some(vec![self.r(
                "SC_TMP_CHARACTER_LIST_RSP",
                json!({"result":0,"list":list}),
            )?]));
        }
        if name == "CS_CHARACTER_SWITCH_MEMBER"
            && let Some(team) = self.temporary.current.as_mut()
        {
            let slot = i(r, "member_slot");
            let valid = self.phase == Phase::Entered
                && rows(&team["team_data"], "member_data")
                    .iter()
                    .any(|m| i(m, "member_slot_id") == slot);
            if valid {
                team["using_member_slot"] = json!(slot);
            }
            return Ok(Some(vec![self.r(
                "SC_CHARACTER_SWITCH_MEMBER",
                json!({"result":if valid{0}else{self.invalid()?},"member_slot":slot}),
            )?]));
        }
        if !matches!(name, "CS_SET_TMP_TEAM_REQ" | "CS_CHARACTER_TMP_TEAM_QUERY") {
            return Ok(None);
        }
        let kind = i(r, "team_type");
        let source = &r["team_src"];
        let error = self
            .catalog()
            .code("ENM_TEXT_CHARACTER_TEAM_CANNOT_SWITCH_NOW")?;
        if name == "CS_CHARACTER_TMP_TEAM_QUERY" {
            let sources = rows(r, "team_src");
            let valid = self.temporary.current.as_ref().is_some_and(|t| {
                kind == i(t, "team_type")
                    && (1..=128).contains(&sources.len())
                    && sources.iter().all(|s| same_source(s, &t["team_src"]))
            });
            let v = if valid {
                let t = self.temporary.current.as_ref().unwrap();
                json!({"result":0,"team_type":kind,"tmp_team_data":[{"team_src":t["team_src"],"team_data":t["team_data"]}]})
            } else {
                json!({"result":error,"team_type":kind})
            };
            return Ok(Some(vec![self.r("SC_CHARACTER_TMP_TEAM_QUERY", v)?]));
        }
        let none = i64::from(
            self.content
                .enum_value("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE")?,
        );
        if kind == none && i(source, "src") == 0 && i(source, "src_ext") == 0 {
            let retired = self
                .temporary
                .characters
                .keys()
                .copied()
                .collect::<Vec<_>>();
            self.temporary = Default::default();
            let mut out = vec![self.r(
                "SC_SET_TMP_TEAM_RSP",
                json!({"result":0,"team_type":none,"team_src":{},"cur_team":self.current_team()?}),
            )?];
            if !retired.is_empty() {
                out.push(self.r("SC_TMP_CHARACTER_DEL_NTF", json!({"list":retired}))?);
            }
            return Ok(Some(out));
        }
        let result = (|| -> Result<Vec<Envelope>> {
            check(
                self.phase == Phase::Entered
                    && kind
                        == i64::from(
                            self.content
                                .enum_value("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_WORLD")?,
                        ),
                "Temporary team type or phase unavailable",
            )?;
            let definitions = self.content.domain("temporary_characters");
            let definition = rows(definitions, "world_sources")
                .iter()
                .find(|r| same_source(r, source))
                .ok_or_else(|| RuleViolation("Temporary team source unavailable".into()))?;
            check(
                self.content
                    .maps
                    .get(&self.map)
                    .is_some_and(|m| i(m, "WorldID") == i(definition, "world_id")),
                "Temporary team world differs",
            )?;
            let quest = self.quest(i(definition, "task_type"), i(definition, "task_id"))?;
            let step = quest
                .as_ref()
                .map_or(0, |(q, _)| i(&q["current_step"], "step_id"));
            let queued = numbers(definition, "transition_steps").contains(&step)
                && self
                    .temporary
                    .current
                    .as_ref()
                    .is_none_or(|t| same_source(source, &t["team_src"]));
            check(
                quest.is_some_and(|(_, done)| !done)
                    && (numbers(definition, "valid_steps").contains(&step) || queued),
                "Temporary team outside story interval",
            )?;
            if let Some(t) = &self.temporary.current
                && i(t, "team_type") == kind
                && same_source(source, &t["team_src"])
            {
                return Ok(vec![self.r(
                    "SC_SET_TMP_TEAM_RSP",
                    json!({"result":0,"team_type":kind,"team_src":source,"cur_team":t}),
                )?]);
            }
            let team = rows(definitions, "teams")
                .iter()
                .find(|r| i(r, "ID") == i(definition, "team_id"))
                .context("Temporary team template missing")?;
            let mut members = Vec::new();
            let mut characters = Vec::new();
            let mut attributes = Vec::new();
            let mut liquids = Vec::new();
            let constant = |name| {
                self.content
                    .table("catalog", "p_characterconstconfig")
                    .iter()
                    .find(|r| r["Key"] == name)
                    .map(|r| i(r, "Value"))
                    .context("Main character constant missing")
            };
            let male = constant("MaleMainCharacterID")?;
            let female = constant("FemaleMainCharacterID")?;
            for template_id in numbers(team, "TmpCharacters") {
                let template = rows(definitions, "characters")
                    .iter()
                    .find(|r| i(r, "ID") == template_id)
                    .context("Temporary character template missing")?;
                let mut character = i(template, "CharacterID");
                if [male, female].contains(&character) {
                    character = match i(template, "GenderAdaptiveType") {
                        1 => i(&self.content.initial, "character_id"),
                        2 => female,
                        _ => character,
                    };
                }
                let profile = rows(definitions, "profiles")
                    .iter()
                    .find(|r| {
                        i(r, "tmp_character_id") == template_id && i(r, "character_id") == character
                    })
                    .ok_or_else(|| {
                        RuleViolation("Verified temporary attributes unavailable".into())
                    })?;
                let profile = rows(profile, "attributes");
                self.content.attributes.validate(profile)?;
                let uid = NEXT
                    .fetch_add(1, Ordering::Relaxed)
                    .checked_add(1)
                    .context("Temporary UID overflow")?;
                check(uid <= u64::from(u32::MAX), "Temporary UID range exhausted")?;
                ensure!(
                    query(
                        self.db()?,
                        "SELECT instance FROM qy_character WHERE instance=?1",
                        [uid]
                    )?
                    .is_empty(),
                    "Temporary UID collision"
                );
                let uid = uid as i64;
                members.push(json!({"member_slot_id":members.len()+1,"inst_id":uid,"character_id":character}));
                characters.push(json!({"inst_id":uid,"tmp_character_id":template_id,"source":self.content.enum_value("EnmTmpCharacterSource","ENM_TMP_CHARA_SOURCE_TMP_TEAM")?,"attrib_data":profile}));
                attributes.push(json!({"inst_id":uid,"attrib_data":profile}));
                liquids.push(json!({"chara_uid":uid,"value":0}));
            }
            let selected = if i(team, "SelectMainCharacter") == 1 {
                members
                    .iter()
                    .position(|m| i(m, "character_id") == i(&self.content.initial, "character_id"))
                    .map(|n| n + 1)
                    .ok_or_else(|| RuleViolation("Protagonist absent from temporary team".into()))?
            } else {
                1
            };
            let current = json!({"team_type":kind,"team_src":source,"using_member_slot":selected,"team_data":{"team_id":i(team,"ID"),"member_data":members},"attrib_data":attributes,"character_temporary_liquid":liquids});
            let mut out = vec![
                self.r("SC_TMP_CHARACTER_ADD_NTF", json!({"list":characters}))?,
                self.r(
                    "SC_SET_TMP_TEAM_RSP",
                    json!({"result":0,"team_type":kind,"team_src":source,"cur_team":current}),
                )?,
            ];
            if !self.temporary.characters.is_empty() {
                out.push(self.r(
                    "SC_TMP_CHARACTER_DEL_NTF",
                    json!({"list":self.temporary.characters.keys().copied().collect::<Vec<_>>()}),
                )?);
            }
            self.temporary.characters = characters
                .into_iter()
                .map(|r| (i(&r, "inst_id"), r))
                .collect();
            self.temporary.current = Some(current);
            Ok(out)
        })();
        Ok(Some(match result {
            Ok(v) => v,
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                tracing::warn!(event="TEMP_TEAM_UNAVAILABLE",reason=%e);
                vec![self.r(
                    "SC_SET_TMP_TEAM_RSP",
                    json!({"result":error,"team_type":kind,"team_src":source}),
                )?]
            }
            Err(e) => return Err(e),
        }))
    }
}
fn same_source(a: &Value, b: &Value) -> bool {
    a["src"].as_u64().unwrap_or(0) == b["src"].as_u64().unwrap_or(0)
        && a["src_ext"].as_u64().unwrap_or(0) == b["src_ext"].as_u64().unwrap_or(0)
}
