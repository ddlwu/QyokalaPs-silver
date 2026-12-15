use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    fn validate_team(&self, team: &mut Value) -> Result<()> {
        let members = rows(team, "member_data");
        check(
            (1..=4).contains(&members.len())
                && (1..=32).contains(&i(team, "team_id"))
                && blob(&team["name"])?.len() <= 128
                && members
                    .iter()
                    .map(|m| i(m, "inst_id"))
                    .collect::<HashSet<_>>()
                    .len()
                    == members.len()
                && members
                    .iter()
                    .map(|m| i(m, "member_slot_id"))
                    .collect::<HashSet<_>>()
                    .len()
                    == members.len(),
            "Team count or identity exceeds bounds",
        )?;
        let owned = self.characters()?;
        check(
            members.iter().all(|m| {
                (1..=4).contains(&i(m, "member_slot_id"))
                    && owned.iter().any(|c| {
                        i(c, "inst_id") == i(m, "inst_id")
                            && i(c, "character_id") == i(m, "character_id")
                    })
            }),
            "Team contains an unowned character",
        )?;
        let config = |key: &str| {
            self.content
                .table("economy", "p_gemglobalconfig")
                .iter()
                .find(|r| r["Key"] == key)
                .and_then(|r| r["Value"].as_str())
                .context("Gem configuration missing")
        };
        let max = config("MaxGemPerCharacter")?.parse::<i64>()?;
        let costs = config("GemCost")?
            .split('|')
            .map(|s| s.parse::<i64>())
            .collect::<std::result::Result<Vec<_>, _>>()?;
        let mut elements = HashMap::new();
        for m in members {
            let element = i(
                self.content
                    .row("catalog", "p_charactertable", i(m, "character_id"))
                    .context("Team character unavailable")?,
                "Element_Type",
            );
            *elements.entry(element).or_insert(0i64) += 1;
        }
        let mut equipped = HashSet::new();
        let mut total = 0i64;
        for member in team["member_data"]
            .as_array_mut()
            .context("Team member list missing")?
        {
            let mut gems = rows(member, "gem_slots").to_vec();
            check(
                gems.len() <= max as usize
                    && gems
                        .iter()
                        .map(|g| i(g, "gem_slot_id"))
                        .collect::<HashSet<_>>()
                        .len()
                        == gems.len(),
                "Gem slot count or identity invalid",
            )?;
            gems.sort_by_key(|g| i(g, "gem_slot_id"));
            let mut count = 0usize;
            for gem in &mut gems {
                check(
                    (1..=max).contains(&i(gem, "gem_slot_id")),
                    "Gem slot outside bounds",
                )?;
                let id = i(gem, "gem_itemid");
                if id == 0 {
                    gem["gem_state"] = json!(self.content.enum_value("EnmGemStatus", "EMPTY")?);
                    continue;
                }
                let d = self
                    .content
                    .row("economy", "p_gemtable", id)
                    .ok_or_else(|| RuleViolation("Gem unavailable".into()))?;
                check(
                    self.stack(id)? > 0 && equipped.insert(id),
                    "Gem unowned or used twice",
                )?;
                check(count < costs.len(), "Gem cost table incomplete")?;
                total = total
                    .checked_add(costs[count])
                    .context("Gem cost overflow")?;
                count += 1;
                let kinds = numbers(d, "ElementLimitType");
                let quantities = numbers(d, "ElementLimitNum");
                check(kinds.len() == quantities.len(), "Gem element arrays differ")?;
                let valid = kinds
                    .iter()
                    .zip(quantities)
                    .all(|(kind, count)| elements.get(kind).copied().unwrap_or(0) >= count);
                gem["gem_state"] = json!(
                    self.content
                        .enum_value("EnmGemStatus", if valid { "VALID" } else { "INVALID" })?
                );
            }
            member["gem_slots"] = json!(gems);
        }
        let world = self
            .content
            .row(
                "economy",
                "p_worldleveltable",
                i(&self.level()?, "world_level_max"),
            )
            .context("Gem world level missing")?;
        check(
            total <= i(world, "max_gem_cost"),
            "Team exceeds world gem cost limit",
        )?;
        Ok(())
    }
    fn saved_team(&self, id: i64) -> Result<Option<Value>> {
        let data = query(
            self.db()?,
            "SELECT data FROM qy_saved_team WHERE role=?1 AND id=?2",
            params![self.role()?, id],
        )?;
        let Some(r) = data.first() else {
            return Ok(None);
        };
        let b = blob(&r["data"])?;
        ensure!(b.len() <= 65536, "Stored team exceeds bound");
        let mut team = self.catalog().decode("msg.TeamData", &b)?;
        self.validate_team(&mut team)?;
        ensure!(i(&team, "team_id") == id, "Stored team identity differs");
        Ok(Some(team))
    }
    pub(super) fn teams_reply(&self) -> Result<Envelope> {
        let teams = query(
            self.db()?,
            "SELECT id FROM qy_saved_team WHERE role=?1 ORDER BY id",
            [self.role()?],
        )?
        .iter()
        .map(|r| self.saved_team(i(r, "id"))?.context("Saved team missing"))
        .collect::<Result<Vec<_>>>()?;
        self.r(
            "SC_CHARACTER_TEAMS",
            json!({"result":0,"teams":teams,"cur_team":self.current_team()?}),
        )
    }
    fn save_team(&self, team: &Value, slot: Option<i64>) -> Result<()> {
        let b = self.catalog().encode("msg.TeamData", team)?;
        self.db()?.execute("INSERT INTO qy_saved_team VALUES(?1,?2,?3) ON CONFLICT(role,id) DO UPDATE SET data=excluded.data",params![self.role()?,i(team,"team_id"),b])?;
        if let Some(slot) = slot {
            self.db()?.execute(
                "UPDATE qy_team SET data=?1,active_slot=?2 WHERE role=?3",
                params![b, slot, self.role()?],
            )?;
        }
        Ok(())
    }
    pub(super) fn regular_teams(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_CHARACTER_TEAMS" {
            return Ok(Some(vec![self.teams_reply()?]));
        }
        if name == "CS_CHARACTER_CUR_TEAM_REQ" {
            return Ok(Some(vec![self.r(
                "SC_CHARACTER_CUR_TEAM_RSP",
                json!({"result":0,"cur_team":self.current_team()?}),
            )?]));
        }
        if !matches!(
            name,
            "CS_CHARACTER_SWITCH_TEAM"
                | "CS_CHARACTER_UPDATE_TEAM"
                | "CS_CHARACTER_UPDATE_TEAM_NAME"
                | "CS_SWITCH_MAIN_CHARACTER"
        ) {
            return Ok(None);
        }
        let response = if name == "CS_CHARACTER_SWITCH_TEAM" {
            "SC_CHARACTER_SWITCH_TEAM"
        } else if name == "CS_SWITCH_MAIN_CHARACTER" {
            "SC_SWITCH_MAIN_CHARACTER"
        } else {
            "SC_CHARACTER_UPDATE_TEAM"
        };
        let result=self.economic_tx(||{
            if name=="CS_CHARACTER_SWITCH_TEAM"{let id=i(r,"team_id");check(self.phase==Phase::Entered&&self.temporary.current.is_none(),"Team switch outside map or during a temporary team")?;let team=self.saved_team(id)?.ok_or_else(||RuleViolation("Saved team unavailable".into()))?;let (active,slot)=self.team()?;let slot=if i(&active,"team_id")==id{slot}else{i(&rows(&team,"member_data")[0],"member_slot_id")};let attributes=self.attributes(&rows(&team,"member_data").iter().map(|m|i(m,"inst_id")).collect::<Vec<_>>())?;self.save_team(&team,Some(slot))?;return Ok(vec![self.r(response,json!({"result":0,"team_id":id,"using_member_slot":slot,"attrib_data":attributes}))?,self.teams_reply()?])}
            check(name!="CS_SWITCH_MAIN_CHARACTER"||self.phase==Phase::Entered&&self.temporary.current.is_none(),"Protagonist switch outside map")?;let mut updated=if name=="CS_CHARACTER_UPDATE_TEAM_NAME"{self.saved_team(i(r,"team_id"))?.ok_or_else(||RuleViolation("Saved team unavailable".into()))?}else{r["team_data"].clone()};check(updated.is_object(),"Team data missing")?;let previous=self.saved_team(i(&updated,"team_id"))?;
            if name=="CS_CHARACTER_UPDATE_TEAM_NAME"{let title=blob(&r["name"])?;check((1..=128).contains(&title.len())&&!title.contains(&0)&&std::str::from_utf8(&title).is_ok(),"Invalid team name")?;updated["name"]=json!(title);}else{updated["name"]=if let Some(previous)=previous{previous["name"].clone()}else{json!(format!("Team {}",i(&updated,"team_id")).into_bytes())};}
            self.validate_team(&mut updated)?;let (active,slot)=self.team()?;let mut selected=if i(&updated,"team_id")==i(&active,"team_id"){Some(slot)}else{None};if selected.is_some_and(|slot|!rows(&updated,"member_data").iter().any(|m|i(m,"member_slot_id")==slot)){selected=Some(i(&rows(&updated,"member_data")[0],"member_slot_id"));}
            if name=="CS_SWITCH_MAIN_CHARACTER"{let slot=i(r,"using_member_slot");check(i(&updated,"team_id")==i(&active,"team_id")&&rows(&updated,"member_data").iter().any(|m|i(m,"member_slot_id")==slot&&i(m,"character_id")==i(&self.content.initial,"character_id")),"Protagonist slot invalid")?;selected=Some(slot);}
            let attributes=if selected.is_some()&&self.temporary.current.is_none(){self.attributes(&rows(&updated,"member_data").iter().map(|m|i(m,"inst_id")).collect::<Vec<_>>())?}else{vec![]};self.save_team(&updated,selected)?;Ok(vec![self.r(response,json!({"result":0,"team_data":updated,"using_member_slot":selected.unwrap_or(0),"attrib_data":attributes}))?,self.teams_reply()?])
        });
        Ok(Some(self.economic_result(
            result,
            response,
            json!({"team_id":i(r,"team_id")}),
        )?))
    }
}
