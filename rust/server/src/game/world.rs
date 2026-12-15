use super::*;
use rusqlite::params;
impl Game {
    pub(super) fn team(&self) -> Result<(Value, i64)> {
        let rows = query(
            self.db()?,
            "SELECT data,active_slot FROM qy_team WHERE role=?1",
            [self.role()?],
        )?;
        let row = rows.first().context("Current team is missing")?;
        Ok((
            self.catalog()
                .decode("msg.TeamData", &blob(&row["data"])?)?,
            i(row, "active_slot"),
        ))
    }
    pub(super) fn characters(&self) -> Result<Vec<Value>> {
        query(
            self.db()?,
            "SELECT c.instance AS inst_id,c.character AS character_id,c.level,COALESCE(g.exp,0) AS exp,COALESCE(g.break_level,0) AS break_level,COALESCE((SELECT uid FROM qy_motive m WHERE m.role=c.role AND m.owner=c.instance LIMIT 1),0) AS motive_uniq_id,COALESCE((SELECT skin FROM qy_character_skin s WHERE s.instance=c.instance),0) AS skin_id FROM qy_character c LEFT JOIN qy_character_growth g ON g.instance=c.instance WHERE c.role=?1 ORDER BY c.instance",
            [self.role()?],
        )
    }
    pub(super) fn attributes(&self, ids: &[i64]) -> Result<Vec<Value>> {
        let characters = self.characters()?;
        let mut output = Vec::new();
        for &id in ids {
            if let Some(c) = self.temporary.characters.get(&id) {
                output.push(json!({"inst_id":id,"attrib_data":c["attrib_data"]}));
                continue;
            }
            let c = characters
                .iter()
                .find(|c| i(c, "inst_id") == id)
                .context("Character not owned")?;
            let equipment = self
                .instances(true)?
                .into_iter()
                .filter(|e| i(e, "owner_uid") == id)
                .collect::<Vec<_>>();
            ensure!(
                equipment.iter().all(|e| rows(e, "refine_level_array")
                    .iter()
                    .all(|n| n.as_i64() == Some(0))
                    && rows(&e["enchant_data"], "slots")
                        .iter()
                        .all(|s| i(s, "id") == 0)),
                "Equipment refine/enchant attributes unavailable"
            );
            let motives = self.instances(false)?;
            let motive = motives
                .iter()
                .find(|m| i(m, "motive_uniq_id") == i(c, "motive_uniq_id"));
            let motive_attributes = if let Some(m) = motive {
                let d = self
                    .content
                    .row("economy", "p_motivetable", i(m, "motive_id"))
                    .context("Motive definition missing")?;
                ensure!(
                    self.content.motive_valid(d, m)?,
                    "Stored Motive state invalid"
                );
                Some(
                    self.content
                        .motive_profile(
                            i(m, "motive_id"),
                            i(m, "level"),
                            i(m, "break_level"),
                            i(m, "refine"),
                        )
                        .context("Motive profile missing")?,
                )
            } else {
                None
            };
            let traits = self.trait_attributes(c)?;
            let attributes = self.content.attributes.build(
                (i(c, "character_id"), i(c, "level"), i(c, "break_level")),
                &equipment.iter().map(|e| i(e, "tid")).collect::<Vec<_>>(),
                motive.map_or(0, |m| i(m, "motive_id")),
                &traits,
                motive_attributes,
            )?;
            output.push(json!({"inst_id":id,"attrib_data":attributes}));
        }
        Ok(output)
    }
    pub(super) fn level(&self) -> Result<Value> {
        let r = query(
            self.db()?,
            "SELECT level,exp,world FROM qy_progression WHERE role=?1",
            [self.role()?],
        )?
        .into_iter()
        .next()
        .context("Progression row missing")?;
        let bytes = self.feature_bytes(&format!("world_current_{}", self.role()?))?;
        let current = if bytes.is_empty() {
            i(&r, "world")
        } else {
            ensure!(
                bytes.len() <= 10 && bytes.iter().all(u8::is_ascii_digit),
                "Stored world level is malformed"
            );
            std::str::from_utf8(&bytes)?.parse::<i64>()?
        };
        ensure!(
            current <= i(&r, "world")
                && self
                    .content
                    .row("economy", "p_worldleveltable", current)
                    .is_some(),
            "Stored world level unavailable"
        );
        Ok(
            json!({"team_level":i(&r,"level"),"team_exp":i(&r,"exp"),"world_level_max":i(&r,"world"),"world_level_cur":current}),
        )
    }
    pub(super) fn energy_constant(&self, key: &str) -> Result<i64> {
        let row = rows(&self.content.systems["tables"], "p_serverglobalconfig")
            .iter()
            .find(|r| r["Key"] == key)
            .context("Missing energy constant")?;
        let value = row["Value"]
            .as_str()
            .context("Energy constant is not a string")?
            .parse::<f64>()?;
        ensure!(
            value.is_finite() && value.fract() == 0.0 && (1.0..=1_000_000.0).contains(&value),
            "Energy constant outside bounds"
        );
        Ok(value as i64)
    }
    pub(super) fn energy(&self) -> Result<(Value, Vec<Value>)> {
        let role = self.role()?;
        let now = i64::try_from(crate::now())?;
        self.db()?.execute(
            "INSERT OR IGNORE INTO qy_energy(role,stamina,anchor) VALUES(?1,0,?2)",
            params![role, now],
        )?;
        let r = query(
            self.db()?,
            "SELECT stamina,anchor,satiety FROM qy_energy WHERE role=?1",
            [role],
        )?
        .into_iter()
        .next()
        .context("Energy row missing")?;
        let capacity = self.energy_constant("StaminaRegenMax")?;
        let max = self.energy_constant("MaxStamina")?;
        let interval = self.energy_constant("StaminaRegenInterval")?;
        let satiety_limit = self.energy_constant("SatietyLimit")?;
        let mut stamina = i(&r, "stamina");
        let mut anchor = i(&r, "anchor");
        let satiety = i(&r, "satiety");
        ensure!(
            (0..=max).contains(&stamina)
                && (0..=satiety_limit).contains(&satiety)
                && anchor <= now + 86400,
            "Stored energy outside bounds"
        );
        let recovered = (capacity - stamina)
            .max(0)
            .min((now - anchor).max(0) / interval);
        if recovered > 0 {
            stamina += recovered;
            anchor = if stamina >= capacity {
                now
            } else {
                anchor + recovered * interval
            };
            self.db()?.execute(
                "UPDATE qy_energy SET stamina=?1,anchor=?2 WHERE role=?3",
                params![stamina, anchor, role],
            )?;
        }
        let full = if stamina >= capacity {
            0
        } else {
            anchor + (capacity - stamina) * interval
        };
        let attrs = vec![
            json!({"attr_type":self.content.enum_value("PlayerAttrType","ENM_PLAYER_ATTR_SATIETY")?,"value_int32":satiety}),
            json!({"attr_type":self.content.enum_value("PlayerAttrType","ENM_PLAYER_ATTR_STAMINA_CUR")?,"value_int32":stamina}),
            json!({"attr_type":self.content.enum_value("PlayerAttrType","ENM_PLAYER_ATTR_STAMINA_FULLTIME")?,"value_int64":full}),
        ];
        Ok((
            json!({"satiety_limit":satiety_limit,"stamina_regen_max":capacity,"max_stamina":max,"stamina_regen_interval":interval}),
            attrs,
        ))
    }
    fn entry(&self, mut value: Value) -> Result<Value> {
        let map = self
            .content
            .maps
            .get(&self.map)
            .context("Unknown current map")?;
        value["map_id"] = json!(self.map);
        value["born_pos_type"] = json!(
            self.content
                .enum_value("EnmBornPosType", "ENM_BORN_DEFAULT_POS")?
        );
        value["world_map_id"] = map["WorldID"].clone();
        let position = query(
            self.db()?,
            "SELECT x,y,z FROM offline_position WHERE role=?1 AND map=?2",
            params![self.role()?, self.map],
        )?;
        if let Some(p) = position.first() {
            ensure!(
                ["x", "y", "z"]
                    .iter()
                    .all(|k| (-10_000_000..=10_000_000).contains(&i(p, k))),
                "Stored position exceeds bound"
            );
            value["born_pos_type"] = json!(
                self.content
                    .enum_value("EnmBornPosType", "ENM_BORN_POSITION")?
            );
            value["last_logout_location"] = p.clone();
        }
        self.travel_entry(&mut value)?;
        Ok(value)
    }
    pub(super) fn map_reply(&self, name: &str, value: Value) -> Result<Envelope> {
        // Native map response types have different optional fields. Preserve the
        // strict encoder while applying only fields this response actually owns.
        let id = self.catalog().ids[name];
        let descriptor =
            &self.catalog().messages[self.catalog().command_type(id)?.trim_start_matches('.')];
        let value = self.entry(value)?;
        let filtered = value
            .as_object()
            .unwrap()
            .iter()
            .filter(|(k, _)| descriptor.field.iter().any(|f| f.name() == k.as_str()))
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();
        self.r(name, Value::Object(filtered))
    }
    pub(super) fn record_position(&mut self, request: &Value) -> Result<()> {
        if self.phase != Phase::Entered {
            // The native client can send the previous world's final position while loading.
            return Ok(());
        }
        let reported = i(request, "map_id");
        let actual = self
            .content
            .maps
            .get(&self.map)
            .context("Current map unknown")?;
        let incoming = self
            .content
            .maps
            .get(&reported)
            .context("Reported map unknown")?;
        ensure!(
            reported == self.map
                || self.content.loadable.contains(&reported)
                    && i(actual, "WorldID") == i(incoming, "WorldID")
                    && actual["LevelPath"] == incoming["LevelPath"]
                    && actual["LevelPath"].as_str().is_some_and(|s| !s.is_empty())
                    && !flag(incoming, "bClientOnly")
                    && flag(incoming, "bManipulateRole"),
            "Position map differs from session"
        );
        ensure!(request.get("location").is_some(), "Location missing");
        let location = &request["location"];
        let xyz = [i(location, "x"), i(location, "y"), i(location, "z")];
        ensure!(
            xyz.iter().all(|n| (-10_000_000..=10_000_000).contains(n)),
            "Position exceeds UE centimeter bound"
        );
        if !self.accept_travel_position(request)? {
            return Ok(());
        }
        for map in if reported == self.map {
            vec![self.map]
        } else {
            vec![self.map, reported]
        } {
            self.db()?.execute("INSERT INTO offline_position VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,map) DO UPDATE SET x=excluded.x,y=excluded.y,z=excluded.z WHERE x!=excluded.x OR y!=excluded.y OR z!=excluded.z",params![self.role()?,map,xyz[0],xyz[1],xyz[2]])?;
        }
        self.finish_travel_position()?;
        Ok(())
    }
    pub(super) fn world(
        &mut self,
        name: &str,
        request: &Value,
        connection: u64,
        port: u16,
    ) -> Result<Option<Vec<Envelope>>> {
        let role = self.role()?;
        let output=match name{
            "CS_ROLE_LOGIN"=>{
                if i(request,"role_id")!=role||self.phase!=Phase::Account{vec![self.r("SC_ROLE_LOGIN",json!({"result":self.invalid()?}))?]}else{
                    self.map=self.db()?.query_row("SELECT map FROM qy_player WHERE id=?1",[role],|r|r.get(0))?;ensure!(self.content.loadable.contains(&self.map),"Stored map unavailable");self.recover_interrupted_battles()?;self.resume_travel()?;self.phase=Phase::Role;
                    vec![self.map_reply("SC_ROLE_LOGIN",json!({"result":0,"game_svr_url":"127.0.0.1","port":port,"login_id":connection,"is_inited_name":true,"current_savepoint":0}))?]
                }
            }
            "CS_REQ_ROLE_LOGOUT"=>{let valid=i(request,"role_id")==role&&matches!(self.phase,Phase::Role|Phase::MapReady|Phase::Entered);if valid{self.phase=Phase::Account;self.vars.clear();self.battles.clear();self.temporary=Default::default();self.travel=Default::default();}vec![self.r("SC_ROLE_LOGOUT",json!({"result":if valid{0}else{self.invalid()?},"role_id":i(request,"role_id")}))?]}
            "CS_LOCATION_SYNC"=>{self.record_position(request)?;Vec::new()}
            "CS_REQ_CHARACTER_LIST"=>vec![self.r("SC_RES_CHARACTER_LIST",json!({"result":0,"list":self.characters()?,"unlocked_skin_ids":query(self.db()?,"SELECT id FROM qy_unlock WHERE role=?1 AND kind='character_skin' ORDER BY id",[role])?.iter().map(|r|i(r,"id")).collect::<Vec<_>>()}))?],
            "CS_OUTSIDE_ATTRIB_QUERY"=>{
                let mut ids:Vec<_>=rows(request,"inst_id").iter().filter_map(Value::as_i64).collect();if ids.is_empty(){ids=self.characters()?.iter().map(|r|i(r,"inst_id")).collect();}
                let values=if ids.len()<=128&&ids.iter().collect::<HashSet<_>>().len()==ids.len(){self.attributes(&ids).ok()}else{None};
                match values{Some(data)=>vec![self.r("SC_OUTSIDE_ATTRIB_QUERY",json!({"result":0,"data":data}))?],None=>vec![self.r("SC_OUTSIDE_ATTRIB_QUERY",json!({"result":self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}))?]}
            }
            "CS_CHARACTER_TEAMS"=>{let (team,slot)=self.team()?;let saved=query(self.db()?,"SELECT data FROM qy_saved_team WHERE role=?1 ORDER BY id",[role])?.iter().map(|r|self.catalog().decode("msg.TeamData",&blob(&r["data"])?)).collect::<Result<Vec<_>>>()?;
                vec![self.r("SC_CHARACTER_TEAMS",json!({"result":0,"teams":saved,"cur_team":{"team_type":self.content.enum_value("EnmTmpTeamType","ENM_TMP_TEAM_TYPE_NONE")?,"using_member_slot":slot,"team_data":team,"team_src":{}}}))?]
            }
            "CS_CHARACTER_SWITCH_MEMBER"=>{let slot=i(request,"member_slot");let (team,_)=self.team()?;let valid=self.phase==Phase::Entered&&rows(&team,"member_data").iter().any(|m|i(m,"member_slot_id")==slot);if valid{self.db()?.execute("UPDATE qy_team SET active_slot=?1 WHERE role=?2",params![slot,role])?;}vec![self.r("SC_CHARACTER_SWITCH_MEMBER",json!({"result":if valid{0}else{self.invalid()?},"member_slot":slot}))?]}
            "CS_PAK_KEY_QUERY"=>vec![self.r("SC_PAK_KEY_NTF",json!({"result":0,"is_finished":true}))?],
            "CS_IDLE_STATE_REPORT_REQ"=>vec![self.r("SC_IDLE_STATE_REPORT_RSP",json!({"result":0,"is_idle":request["is_idle"].as_bool().unwrap_or(false)}))?],
            "CS_GAMETIME_ALIGN_REQ"=>vec![self.r("SC_GAMETIME_ALIGN_RSP",json!({"cur_time":self.content.initial["world_time"]["minutes"],"cur_weather":self.content.initial["world_time"]["weather"]}))?],
            // These native lists truthfully represent an empty new local profile.
            "CS_REQ_REDPOINT_LIST"=>vec![self.r("SC_RES_REDPOINT_LIST",json!({"result":0}))?],
            "CS_MAIL_GET_LIST"=>vec![self.r("SC_MAIL_GET_LIST",json!({"from_mail_id":i(request,"from_mail_id"),"count":0}))?],
            _=>return Ok(None)
        };
        Ok(Some(output))
    }
}
