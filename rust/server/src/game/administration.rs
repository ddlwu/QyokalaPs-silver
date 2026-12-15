use super::economy::{check, numbers};
use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn maximize(&self, category: &str) -> Result<(String, Vec<Envelope>)> {
        self.economic_tx(|| {
            let mut out = Vec::new();
            if category == "level" {
                let before = self.level()?;
                let world = self.content.table("economy", "p_worldleveltable").iter().max_by_key(|r| i(r,"ID")).context("World cap unavailable")?;
                let level = i(world,"max_team_level");
                ensure!(self.content.row("economy","p_teamleveltable",level).is_some(),"Team cap lacks authored level row");
                self.db()?.execute("UPDATE qy_progression SET level=?1,exp=0,world=?2 WHERE role=?3",params![level,i(world,"ID"),self.role()?])?;
                self.set_feature_bytes(&format!("world_current_{}",self.role()?),i(world,"ID").to_string().as_bytes())?;
                let after = self.level()?;
                if before != after { out.push(self.r("SC_PLAYER_LEVEL_DATA_NTF",json!({"result":0,"before_list":before,"update_list":after}))?); }
                return Ok((format!("Local admin: team level {level}, world level {}. Quest progress preserved.",i(world,"ID")),out));
            }
            check(["characters","talents","constellations"].contains(&category),"Unknown maximum-state category")?;
            let cap = i(self.content.row("economy","p_worldleveltable",i(&self.level()?,"world_level_max")).context("World cap missing")?,"max_character_level");
            let mut count=0;
            for c in self.characters()? {
                let instance=i(&c,"inst_id"); let id=i(&c,"character_id"); let mut dirty=false;
                match category {
                    "characters" => {
                        let (level,tier)=self.content.attributes.maximum_character(id,cap).context("Character lacks supported growth profile")?;
                        if i(&c,"level")!=level || i(&c,"break_level")!=tier || i(&c,"exp")!=0 {self.save_growth(instance,level,0,tier)?;dirty=true;}
                    }
                    "constellations" => {
                        for d in rows(&self.content.systems["tables"],"p_constellationtable").iter().filter(|r|i(r,"CharacterID")==id) {
                            dirty |= self.db()?.execute("INSERT OR IGNORE INTO qy_constellation VALUES(?1,?2)",params![instance,i(d,"Point")])?==1;
                        }
                        if dirty {out.push(self.r("SC_CONSTELLATION_ACTIVE_RSP",json!({"result":0,"constellation_elem":self.constellation_data(&c)?}))?);}
                    }
                    _ => {
                        let template=rows(&self.content.systems["tables"],"p_talenttemplatetable").iter().find(|r|i(r,"CharacterID")==id).map_or(0,|r|i(r,"TemplateID"));
                        let nodes=rows(&self.content.systems["tables"],"p_talentnodetable").iter().filter(|r|i(r,"TemplateID")==template && i(r,"UnlockLevel")<=i(&c,"level")).collect::<Vec<_>>();
                        ensure!(nodes.len()<=4096,"Talent node count exceeds bound");
                        for _ in 0..nodes.len() {
                            let mut changed=false;
                            for node in &nodes {
                                let number=i(node,"NodeID");
                                let mut ready=true; for parent in numbers(node,"ParentIDList") {if self.talent_level(instance,parent)?==0 {ready=false;break;}}
                                if !ready {continue;}
                                let target=rows(&self.content.systems["tables"],"p_talentskillcontenttable").iter().filter(|r|i(r,"CharacterID")==id && i(r,"NodeID")==number && i(r,"BreakLevel")<=i(&c,"break_level")).map(|r|i(r,"Level")).max().unwrap_or_else(||i64::from(rows(&self.content.systems["tables"],"p_talentattributecontenttable").iter().any(|r|i(r,"CharacterID")==id && i(r,"NodeID")==number)));
                                if target>self.talent_level(instance,number)? {
                                    self.db()?.execute("INSERT INTO qy_talent VALUES(?1,?2,?3) ON CONFLICT(instance,node) DO UPDATE SET level=excluded.level",params![instance,number,target])?;
                                    out.push(self.r("SC_TALENT_LEVEL_CHANGED_NTF",json!({"inst_id":instance,"node_info":{"node_id":number,"level":target}}))?);dirty=true;changed=true;
                                }
                            }
                            if !changed {break;}
                        }
                    }
                }
                if dirty {count+=1;out.extend(self.character_changes(&[instance])?);}
            }
            Ok((format!("Local admin: {category} updated for {count} owned characters within verified growth profiles and current caps. Quest progress preserved."),self.batch(out)?))
        })
    }
    pub(super) fn unlock_all(&self) -> Result<(String, Vec<Envelope>)> {
        self.economic_tx(|| {
            let mut teleports=Vec::new();
            for point in self.content.table("travel","p_functionalnpctable_main") {let id=i(point,"ID");if !self.has_unlock("teleport",id)? {teleports.push(id);}}
            teleports.sort_unstable();
            let subregions=self.content.table("travel","c_subregiondata").iter().map(|r|i(r,"ID")).collect::<Vec<_>>();
            for (table,kind) in [("p_unlockfeaturetable","feature"),("p_unlockconditiontable","condition")] {
                for row in rows(&self.content.systems["tables"],table) {self.unlock(kind,i(row,"ID"))?;}
            }
            for id in &self.content.loadable {self.unlock("map",*id)?;}
            let save_type=i(&self.content.systems["enums"]["FunctionalNPCType"],"SavePoint");
            ensure!(save_type>0,"Savepoint type unavailable");
            for point in rows(&self.content.systems["tables"],"p_functionalnpctable_main").iter().filter(|r|i(r,"Type")==save_type) {self.db()?.execute("INSERT OR IGNORE INTO qy_savepoint VALUES(?1,?2)",params![self.role()?,i(point,"ID")])?;}
            for id in &teleports {self.unlock("teleport",*id)?;}
            let mut out=vec![self.r("SC_UNLOCK_FEATURE_UPDATE_NTF",json!({"unlock_feature_list":self.feature_data()?}))?,self.r("SC_UNLOCK_CONDITION_UPDATE_NTF",json!({"unlock_condition_list":self.unlocks("condition")?}))?];
            if !teleports.is_empty() {out.push(self.r("SC_UNLOCK_TELEPORT_NTF",json!({"teleport_id_list":teleports}))?);}
            for id in subregions {if self.unlock("subregion",id)? && self.content.row("travel","c_regiondata",id/1000).is_some() {out.push(self.r("SC_UNLOCK_SUB_REGION_NTF",json!({"sub_region_id":id}))?);}}
            for (table,kind) in [("p_casetable",0),("p_casecluetable",1),("p_caseevidencetable",2)] {
                let mut ids=self.content.table("case_mechanics",table).iter().map(|r|i(r,"ID")).collect::<Vec<_>>();ids.sort_unstable();
                for id in ids {out.extend(match kind {0=>self.case_unlock(id)?,1=>self.case_grant_clue(id)?,_=>self.case_grant_evidence(id)?});}
            }
            Ok((format!("Local admin: authored feature gates, {} verified loadable maps, teleport/savepoints, subregions and case clues/evidence unlocked. Quests, deductions and rewards remain unchanged. Savepoint icons refresh at map entry.",self.content.loadable.len()),out))
        })
    }
    pub(super) fn quest_command(&self, parts: &[&str]) -> Result<(String, Vec<Envelope>)> {
        if parts == ["list"] {
            let active = query(
                self.db()?,
                "SELECT type,task,step FROM offline_quest WHERE role=?1 AND finished=0 ORDER BY type,task LIMIT 8",
                [self.role()?],
            )?;
            return Ok((
                format!(
                    "Active quests: {}",
                    active
                        .iter()
                        .map(|q| format!(
                            "{} (type {}, step {})",
                            i(q, "task"),
                            i(q, "type"),
                            i(q, "step")
                        ))
                        .collect::<Vec<_>>()
                        .join(", ")
                ),
                vec![],
            ));
        }
        check(
            (2..=3).contains(&parts.len()) && ["start", "next"].contains(&parts[0]),
            "/quest list | /quest start <id> [type] | /quest next <id> [type] (debug skip)",
        )?;
        let task = super::quest_actions::positive(parts[1])?;
        let kind = if parts.len() == 3 {
            super::quest_actions::positive(parts[2])?
        } else {
            1
        };
        let existing = self.quest(kind, task)?;
        check(
            !existing.as_ref().is_some_and(|(_, done)| *done),
            "Quest already finished; progress preserved",
        )?;
        if parts[0] == "next" {
            check(existing.is_some(), "Quest not active")?;
            return Ok((
                "DEBUG: manually skipped one quest step.".into(),
                self.quest_advance(kind, task)?,
            ));
        }
        let data = self.quest_begin(kind, task)?;
        let mut destinations = HashSet::new();
        if let Some(s) = self
            .content
            .steps
            .get(&(kind, i(&data["current_step"], "step_id")))
        {
            for a in numbers(s, "actions")
                .into_iter()
                .filter_map(|a| self.content.actions.get(&(kind, a)))
            {
                if i(a, "server_target_type") == 4
                    && let Some(id) = a["server_param1"]
                        .as_str()
                        .and_then(|s| s.parse::<i64>().ok())
                {
                    destinations.insert(id);
                }
            }
        }
        let mut note = String::new();
        if destinations.len() == 1 {
            let id = *destinations.iter().next().unwrap();
            if self.content.loadable.contains(&id) {
                self.set_feature_bytes(
                    &format!("quest_initial_map_{}", self.role()?),
                    id.to_string().as_bytes(),
                )?;
                note = format!(" Log in again to enter map {id}.");
            }
        }
        Ok((
            format!(
                "Quest {task} ready for testing.{note} Original cutscene resources are required."
            ),
            if existing.is_none() {
                vec![self.quest_notification(data, "ETASK_ACTION_UPDATE_TYPE_NEW")?]
            } else {
                vec![]
            },
        ))
    }
}
