use super::economy::{RuleViolation, check, numbers};
use super::*;
use rusqlite::params;
#[derive(Clone, Default)]
pub(super) struct TravelState {
    pub departed: Option<i64>,
    pub completed: Option<i64>,
    pub teleport: i64,
    pub savepoint: i64,
    pub stale_logged: bool,
}
fn xyz(v: &Value, limit: i64) -> Result<[i64; 3]> {
    let mut out = [0; 3];
    for (n, key) in ["x", "y", "z"].iter().enumerate() {
        out[n] = v.get(*key).map_or(Ok(0), |v| {
            v.as_i64().context("Transform coordinate is not an integer")
        })?;
        ensure!(
            (-limit..=limit).contains(&out[n]),
            "Transform exceeds bound"
        );
    }
    Ok(out)
}
fn distance(a: &Value, b: &Value) -> Result<f64> {
    let a = xyz(a, 10_000_000)?;
    let b = xyz(b, 10_000_000)?;
    Ok(a.into_iter()
        .zip(b)
        .map(|(a, b)| (a as f64 - b as f64).powi(2))
        .sum())
}
fn distance_to_point(a: &Value, point: &Value) -> Result<f64> {
    let a = xyz(a, 10_000_000)?;
    let items = rows(&point["Position"], "items");
    ensure!(
        items.len() == 4 && items[0] == "FVector",
        "Point coordinate encoding invalid"
    );
    let mut distance = 0.0;
    for (value, position) in items[1..].iter().zip(a) {
        let n = value
            .as_str()
            .context("Point coordinate missing")?
            .parse::<f64>()?;
        ensure!(
            n.is_finite() && n.abs() <= 10_000_000.0,
            "Point exceeds bounds"
        );
        distance += (n - position as f64).powi(2);
    }
    Ok(distance)
}
fn vector(row: &Value) -> Result<Value> {
    let values = rows(&row["Position"], "items");
    ensure!(
        values.len() == 4 && values[0] == "FVector",
        "Unsupported build point coordinate encoding"
    );
    let mut out = json!({});
    for (value, key) in values[1..].iter().zip(["x", "y", "z"]) {
        let n = value
            .as_str()
            .context("Point coordinate is not a string")?
            .parse::<f64>()?;
        ensure!(
            n.is_finite() && n.abs() <= 10_000_000.0,
            "Point coordinate exceeds bound"
        );
        out[key] = json!(n.round_ties_even() as i64);
    }
    Ok(out)
}
fn fixed_hundredths(text: &str) -> Result<i64> {
    ensure!(
        !text.is_empty() && text.len() <= 64,
        "Patrol fixed-point number exceeds bound"
    );
    let parts = text.trim().split(['e', 'E']).collect::<Vec<_>>();
    ensure!((1..=2).contains(&parts.len()), "Patrol exponent invalid");
    let exponent = if parts.len() == 2 {
        parts[1].parse::<i32>()?
    } else {
        0
    };
    ensure!(
        (-28..=28).contains(&exponent),
        "Patrol exponent exceeds decimal range"
    );
    let negative = parts[0].starts_with('-');
    let mantissa = parts[0].strip_prefix(['-', '+']).unwrap_or(parts[0]);
    let mut coefficient = 0i128;
    let mut decimal = false;
    let mut fraction = 0;
    let mut digits = 0;
    for b in mantissa.bytes() {
        if b == b'.' && !decimal {
            decimal = true;
            continue;
        }
        ensure!(b.is_ascii_digit(), "Patrol decimal number invalid");
        coefficient = coefficient
            .checked_mul(10)
            .and_then(|n| n.checked_add(i128::from(b - b'0')))
            .context("Patrol decimal overflow")?;
        digits += 1;
        if decimal {
            fraction += 1;
        }
    }
    ensure!(
        (1..=29).contains(&digits),
        "Patrol decimal precision exceeds bound"
    );
    let shift = exponent + 2 - fraction;
    let value = if coefficient == 0 {
        0
    } else if shift >= 0 {
        coefficient
            .checked_mul(
                10i128
                    .checked_pow(shift as u32)
                    .context("Patrol decimal scale overflow")?,
            )
            .context("Patrol decimal overflow")?
    } else {
        let divisor = 10i128
            .checked_pow((-shift) as u32)
            .context("Patrol decimal scale overflow")?;
        ensure!(
            coefficient % divisor == 0,
            "Patrol coordinate has sub-hundredth precision"
        );
        coefficient / divisor
    };
    ensure!(
        value <= 1_000_000_000,
        "Patrol fixed-point coordinate exceeds bound"
    );
    Ok(if negative {
        -(value as i64)
    } else {
        value as i64
    })
}
#[test]
fn patrol_decimal_encoding_is_exact_and_rejects_fractional_fixed_units() -> Result<()> {
    for (text, expected) in [
        ("0.29", 29),
        ("-123.4500", -12345),
        ("+1e-2", 1),
        ("10000000", 1_000_000_000),
        ("-.5", -50),
    ] {
        assert_eq!(fixed_hundredths(text)?, expected);
    }
    for text in ["0.001", "NaN", "inf", "10000000.01", "1e40", "1.2.3", ""] {
        assert!(fixed_hundredths(text).is_err(), "{text}");
    }
    Ok(())
}
impl Game {
    pub(super) fn travel_points(&mut self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_REQ_REGION_PROGRESS" {
            let mut unlocked = self
                .unlocks("subregion")?
                .into_iter()
                .collect::<HashSet<_>>();
            for p in self.content.table("travel", "p_functionalnpctable_main") {
                if i(p, "TemplateID")
                    != i(self.content.domain("travel"), "default_teleport_template")
                    && self.teleport_unlocked(p)?
                {
                    unlocked.insert(i(p, "MapID"));
                }
            }
            let mut regions = std::collections::BTreeMap::<i64, Vec<Value>>::new();
            for sub in self.content.table("travel", "c_subregiondata") {
                let id = i(sub, "ID");
                if unlocked.contains(&id)
                    && self
                        .content
                        .row("travel", "c_regiondata", id / 1000)
                        .is_some()
                {
                    regions
                        .entry(id / 1000)
                        .or_default()
                        .push(json!({"sub_region_id":id,"cur_progress":0}));
                }
            }
            let data = regions
                .into_iter()
                .map(|(id, mut subs)| {
                    subs.sort_by_key(|r| i(r, "sub_region_id"));
                    json!({"region_id":id,"sub_region_progress":subs})
                })
                .collect::<Vec<_>>();
            return Ok(Some(vec![self.r(
                "SC_RES_REGION_PROGRESS",
                json!({"result":0,"region_progress":data}),
            )?]));
        }
        if matches!(name, "CS_REQ_UNLOCK_TELEPORT" | "CS_REQ_CHECK_TELEPORT") {
            let id = i(r, "teleport_id");
            let mut valid = self.phase == Phase::Entered;
            if name == "CS_REQ_UNLOCK_TELEPORT" {
                let point = self.content.row("travel", "p_functionalnpctable_main", id);
                valid &= point.is_some_and(|p| self.point_targets(p, self.map));
                if valid {
                    let p = point.unwrap();
                    let current = query(
                        self.db()?,
                        "SELECT x,y,z FROM offline_position WHERE role=?1 AND map=?2",
                        params![self.role()?, self.map],
                    )?;
                    let t = self
                        .content
                        .row("travel", "p_teleportpointtemplatetable", i(p, "TemplateID"))
                        .context("Teleport template missing")?;
                    let range = i(t, "ActivateRange") as f64;
                    valid = self.teleport_unlocked(p)?
                        || current
                            .first()
                            .map(|c| distance_to_point(c, p))
                            .transpose()?
                            .is_some_and(|d| d < range * range);
                    if valid {
                        self.unlock("teleport", id)?;
                    }
                }
                return Ok(Some(vec![self.r(
                    "SC_RES_UNLOCK_TELEPORT",
                    json!({"result":if valid{0}else{self.invalid()?},"teleport_id":id}),
                )?]));
            }
            valid &= r.get("location").is_some() && id >= 0;
            if valid && id > 0 {
                valid = if let Some(p) = self.content.row("travel", "p_functionalnpctable_main", id)
                {
                    self.teleport_unlocked(p)? && self.point_targets(p, self.map)
                } else {
                    false
                };
            }
            if valid {
                valid = xyz(&r["location"], 10_000_000).is_ok();
                if valid {
                    self.store_position(self.map, &r["location"])?;
                    self.select_point(self.map, 0, 0)?;
                }
            }
            return Ok(Some(vec![self.r(
                "SC_RES_CHECK_TELEPORT",
                json!({"result":if valid{0}else{self.invalid()?},"teleport_id":id}),
            )?]));
        }
        if !matches!(name, "CS_SAVEPOINT_UNLOCK" | "CS_SAVEPOINT_SYNC") {
            return Ok(None);
        }
        let id = i(r, "savepoint_id");
        let response = name.replacen("CS_", "SC_", 1);
        if name == "CS_SAVEPOINT_SYNC"
            && self.phase == Phase::MapReady
            && let (Some(source), Some(point)) = (self.travel.departed, self.savepoint(id))
            && self.map_world(i(point, "MapID")) == self.map_world(source)
            && self.savepoint_unlocked(point)?
        {
            return Ok(Some(vec![
                self.r(&response, json!({"result":0,"savepoint_id":id}))?,
            ]));
        }
        let point = self.savepoint(id);
        let mut valid = self.phase == Phase::Entered
            && point.is_some_and(|p| {
                self.map_world(i(p, "MapID")) > 0
                    && self.map_world(i(p, "MapID")) == self.map_world(self.map)
            });
        if valid {
            let p = point.unwrap();
            if name == "CS_SAVEPOINT_SYNC" {
                valid = self.savepoint_unlocked(p)?;
            } else if !self.savepoint_unlocked(p)? {
                let current = query(
                    self.db()?,
                    "SELECT x,y,z FROM offline_position WHERE role=?1 AND map=?2",
                    params![self.role()?, self.map],
                )?;
                let t = rows(&self.content.systems["tables"], "p_savepointtemplatetable")
                    .iter()
                    .find(|r| i(r, "ID") == i(p, "TemplateID"))
                    .context("Savepoint template missing")?;
                let range = i(t, "ActivateRange") as f64;
                valid = current
                    .first()
                    .map(|c| distance_to_point(c, p))
                    .transpose()?
                    .is_some_and(|d| d < range * range);
            }
        }
        if valid {
            self.db()?.execute(
                "INSERT OR IGNORE INTO qy_savepoint VALUES(?1,?2)",
                params![self.role()?, id],
            )?;
            if name == "CS_SAVEPOINT_SYNC" {
                self.db()?.execute("INSERT INTO qy_savepoint_current VALUES(?1,?2,?3) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id",params![self.role()?,self.map_world(self.map),id])?;
            }
        }
        Ok(Some(vec![self.r(
            &response,
            json!({"result":if valid{0}else{self.invalid()?},"savepoint_id":id}),
        )?]))
    }
    pub(super) fn world_metadata_requests(
        &self,
        name: &str,
        r: &Value,
    ) -> Result<Option<Vec<Envelope>>> {
        if name == "CS_EXPOSE_GET_MONSTER_LIST" {
            let region = i(r, "subregion");
            let root = self.main_world(self.map)?;
            let definition = self.content.row("exposure", "p_subregionnpcgroup", region);
            let valid = matches!(self.phase, Phase::Role | Phase::MapReady | Phase::Entered)
                && definition.is_some()
                && self.content.maps.contains_key(&region)
                && self.map_world(region) == self.map_world(root);
            let mut result = self.invalid()?;
            let mut groups = Vec::new();
            if valid {
                result = 0;
                for id in numbers(definition.unwrap(), "NPCGroupIDList") {
                    let rules = self
                        .content
                        .table("exposure", "p_npcgroupenterbattle")
                        .iter()
                        .filter(|r| i(r, "NPCGroupID") == id)
                        .collect::<Vec<_>>();
                    if rules.len() != 1
                        || i(rules[0], "TodTime") != 0
                        || i(rules[0], "TodWeather") != 0
                        || flag(rules[0], "Expand")
                    {
                        result = self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?;
                        break;
                    }
                    let pairs = rows(rules[0], "EnterBattleList");
                    ensure!(
                        (1..=512).contains(&pairs.len()),
                        "Exposure choice count invalid"
                    );
                    let mut battles = Vec::new();
                    let mut sum = 0u64;
                    for pair in pairs {
                        let values = rows(pair, "items");
                        ensure!(
                            values.len() == 3 && values[0] == "FIntPoint",
                            "Exposure pair encoding invalid"
                        );
                        let battle = values[1]
                            .as_str()
                            .context("Battle ID missing")?
                            .parse::<u32>()?;
                        let weight = values[2]
                            .as_str()
                            .context("Battle weight missing")?
                            .parse::<u32>()?;
                        ensure!(battle > 0, "Exposure battle ID is zero");
                        sum += u64::from(weight);
                        battles.push(json!({"battle_id":battle,"weight":weight}));
                    }
                    if sum == 0 {
                        result = self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?;
                        break;
                    }
                    groups.push(json!({"npc_group_id":id,"battle_list":battles}));
                }
                if result != 0 {
                    groups.clear();
                }
            }
            return Ok(Some(vec![self.r(
                "SC_EXPOSE_GET_MONSTER_LIST",
                json!({"result":result,"subregion":region,"npcgroup_data":groups}),
            )?]));
        }
        if !matches!(name, "CS_PATROL_MONSTER_REQ" | "CS_PATROL_MONSTER_POS_REQ") {
            return Ok(None);
        }
        let response = if name == "CS_PATROL_MONSTER_REQ" {
            "SC_PATROL_MONSTER_RES"
        } else {
            "SC_PATROL_MONSTER_POS_RES"
        };
        if self.phase != Phase::Entered {
            return Ok(Some(vec![
                self.r(response, json!({"result":self.invalid()?}))?,
            ]));
        }
        let unavailable = self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?;
        if name == "CS_PATROL_MONSTER_REQ" {
            return Ok(Some(vec![self.r(response, json!({"result":unavailable}))?]));
        }
        let blocks = numbers(r, "block_list");
        if blocks.len() > 512
            || blocks.iter().collect::<HashSet<_>>().len() != blocks.len()
            || blocks.iter().any(|b| *b < 0)
        {
            return Ok(Some(vec![
                self.r(response, json!({"result":self.invalid()?}))?,
            ]));
        }
        let matched = rows(
            &self.content.systems["tables"],
            "p_patrolmonsterclustertable",
        )
        .iter()
        .filter(|r| blocks.contains(&i(r, "BlockID")))
        .collect::<Vec<_>>();
        if matched
            .iter()
            .any(|r| r.get("Position").is_none() || r.get("Rotation").is_none())
        {
            return Ok(Some(vec![self.r(response, json!({"result":unavailable}))?]));
        }
        let fixed = |r: &Value, key: &str, kind: &str| -> Result<Value> {
            let v = rows(&r[key], "items");
            ensure!(
                v.len() == 4 && v[0] == kind,
                "Patrol vector encoding invalid"
            );
            let mut out = json!({});
            for (value, key) in v[1..].iter().zip(["x", "y", "z"]) {
                out[key] = json!(fixed_hundredths(
                    value.as_str().context("Patrol number missing")?
                )?);
            }
            Ok(out)
        };
        let monsters=matched.iter().map(|r|Ok(json!({"id":i(r,"ID"),"pos":fixed(r,"Position","FVector")?,"rot":fixed(r,"Rotation","FRotator")?}))).collect::<Result<Vec<_>>>()?;
        Ok(Some(vec![
            self.r(response, json!({"result":0,"monsters":monsters}))?,
        ]))
    }
    fn prepare_return(&self, source: i64, target: i64, explicit: bool) -> Result<()> {
        let Some(mut c) = self
            .parallel_context()?
            .filter(|c| i(c, "parallel") == source && i(c, "world") == target)
        else {
            return Ok(());
        };
        let authored = self.authorized_story(source, target)?
            || self.authored_exit(source, target)?
            || self.has_spawn(target)?;
        let quests = self.unfinished_map_quests(source)?;
        let early = !authored && !quests.is_empty();
        if early && (1..=32).contains(&quests.len()) {
            self.set_feature_bytes(
                &self.travel_key("parallel_resume")?,
                &serde_json::to_vec(&json!({"world":target,"parallel":source,"quests":quests}))?,
            )?;
        } else if authored {
            self.clear_travel_key("parallel_resume")?;
        }
        c["version"] = json!(2);
        c["returning"] = json!(true);
        if c.get("entry").is_none()
            && let Some(p) = self.stored_position(target)?
        {
            c["entry"] = json!({"position":p["position"]});
        }
        c["restore_entry"] = json!(
            !explicit
                && !self.has_spawn(target)?
                && (early || i(&c, "mode") == self.return_mode("ENM_RETURN_POS_USE")?)
                && c.get("entry").is_some()
        );
        self.set_feature_bytes(
            &self.travel_key("parallel_return")?,
            &serde_json::to_vec(&c)?,
        )?;
        Ok(())
    }
    fn remember_parallel(&self, source: i64, target: i64, r: &Value) -> Result<()> {
        if self.map_kind(target)
            != i64::from(
                self.content
                    .enum_value("EnmMapType", "ENM_MAP_PARALLEL_WORLD")?,
            )
        {
            return Ok(());
        }
        let root = self.main_world(source)?;
        if self.map_kind(root) != i64::from(self.content.enum_value("EnmMapType", "ENM_MAP_WORLD")?)
        {
            return Ok(());
        }
        let previous = self.parallel_context()?;
        let mut mode = i(r, "next_return_pos");
        if mode == self.return_mode("ENM_RETURN_POS_IGNORE")?
            && let Some(p) = previous.as_ref().filter(|p| i(p, "world") == root)
        {
            mode = i(p, "mode");
        }
        let mut c = json!({"world":root,"parallel":target,"mode":mode,"version":2,"returning":false,"restore_entry":false});
        let entry = if source != root && previous.as_ref().is_some_and(|p| p.get("entry").is_some())
        {
            previous.map(|p| p["entry"].clone())
        } else {
            let point = if self.travel.teleport > 0 {
                self.content
                    .row("travel", "p_functionalnpctable_main", self.travel.teleport)
            } else if self.travel.savepoint > 0 {
                self.savepoint(self.travel.savepoint)
            } else {
                None
            };
            if let Some(p) = point {
                Some(json!({"position":vector(p)?}))
            } else {
                self.active_spawn(root)?
                    .or(self.return_position(root)?)
                    .or(self.stored_position(root)?)
                    .map(|p| {
                        let mut e = json!({"position":p["position"]});
                        if let Some(rot) = p.get("rotation") {
                            e["rotation"] = rot.clone();
                        }
                        e
                    })
            }
        };
        if let Some(e) = entry {
            c["entry"] = e;
        }
        self.set_feature_bytes(
            &self.travel_key("parallel_return")?,
            &serde_json::to_vec(&c)?,
        )?;
        Ok(())
    }
    fn preserve_story_position(&self, source: i64, target: i64) -> Result<()> {
        for rule in rows(
            self.content.domain("travel"),
            "continuous_story_transitions",
        )
        .iter()
        .filter(|r| i(r, "source_map") == source && i(r, "target_map") == target)
        {
            let k = i(rule, "task_type");
            let Some((q, false)) = self.quest(k, i(rule, "task_id"))? else {
                continue;
            };
            let a = self
                .content
                .actions
                .get(&(k, i(rule, "action_id")))
                .context("Story continuity action missing")?;
            if i(&q["current_step"], "step_id") != i(a, "origin_step") {
                continue;
            }
            if let Some(p) = self.stored_position(source)? {
                self.store_position(target, &p["position"])?;
                self.unlock("story_spawn_repair", i(rule, "action_id"))?;
            } else {
                tracing::warn!(event = "MAP_STORY_POSITION_MISSING", source, target);
            }
        }
        Ok(())
    }
    pub(super) fn resume_travel(&mut self) -> Result<()> {
        let committed = self.map;
        let raw = self.feature_bytes(&self.travel_key("pending_map_travel")?)?;
        if !raw.is_empty() {
            ensure!(
                raw.len() <= 41 && raw.iter().all(|b| b.is_ascii_digit() || *b == b':'),
                "Stored travel intent malformed"
            );
            let text = std::str::from_utf8(&raw)?;
            let parts = text.split(':').collect::<Vec<_>>();
            ensure!(parts.len() == 2, "Stored travel intent fields invalid");
            let source = super::quest_actions::positive(parts[0])?;
            let target = super::quest_actions::positive(parts[1])?;
            let point = self.stored_point(target)?;
            ensure!(
                source == committed
                    && source != target
                    && self.content.loadable.contains(&target)
                    && (self.authorized_story(source, target)?
                        || self.parallel_return(source, target)?
                        || self.can_resume(source, target)?
                        || self.has_unlock("map", target)?
                        || self.map_world(source) == self.map_world(target)
                            && (point.0 > 0 || point.1 > 0)),
                "Stored travel intent no longer authorized"
            );
            self.travel.departed = Some(source);
            self.map = target;
        }
        let (teleport, savepoint) = self.stored_point(self.map)?;
        self.travel.teleport = teleport;
        self.travel.savepoint = savepoint;
        if teleport == 0 && savepoint == 0 {
            for rule in rows(
                self.content.domain("travel"),
                "continuous_story_transitions",
            )
            .iter()
            .filter(|r| i(r, "target_map") == self.map)
            {
                let action = i(rule, "action_id");
                if self.has_unlock("story_spawn_repair", action)? {
                    continue;
                }
                let k = i(rule, "task_type");
                let prior = self.quest(k, i(rule, "task_id"))?;
                let next = self.quest(k, i(rule, "recovery_task"))?;
                if !prior.is_some_and(|(_, done)| done)
                    || !next.is_some_and(|(q, done)| {
                        !done
                            && numbers(rule, "recovery_steps")
                                .contains(&i(&q["current_step"], "step_id"))
                    })
                {
                    continue;
                }
                let old = self.stored_position(i(rule, "source_map"))?;
                let current = query(
                    self.db()?,
                    "SELECT x,y,z FROM offline_position WHERE role=?1 AND map=?2",
                    params![self.role()?, self.map],
                )?;
                if let (Some(old), Some(current)) = (old, current.first()) {
                    let default = self
                        .content
                        .maps
                        .get(&self.map)
                        .context("Current map missing")?["DefaultPos"]
                        .clone();
                    let default = vector(&json!({"Position":default}))?;
                    let radius = i(rule, "legacy_default_radius_cm") as f64;
                    if distance(current, &default)? <= radius * radius {
                        self.store_position(self.map, &old["position"])?;
                        self.unlock("story_spawn_repair", action)?;
                    }
                }
            }
        }
        Ok(())
    }
    fn current_savepoint(&self) -> Result<i64> {
        let world = self.map_world(self.map);
        let id = query(
            self.db()?,
            "SELECT id FROM qy_savepoint_current WHERE role=?1 AND world=?2",
            params![self.role()?, world],
        )?
        .first()
        .map_or(0, |r| i(r, "id"));
        if id > 0 {
            let point = self.savepoint(id).context("Stored savepoint missing")?;
            ensure!(
                self.savepoint_unlocked(point)? && self.map_world(i(point, "MapID")) == world,
                "Stored savepoint world/ownership differs"
            );
        }
        Ok(id)
    }
    pub(super) fn travel_entry(&self, v: &mut Value) -> Result<()> {
        v["world_map_id"] = json!(self.main_world(self.map)?);
        v["current_savepoint"] = json!(if self.travel.savepoint > 0 {
            self.travel.savepoint
        } else {
            self.current_savepoint()?
        });
        v["savepoint_id"] = json!(self.travel.savepoint);
        v["teleport_id"] = json!(self.travel.teleport);
        let world = self.map_world(self.map);
        let mut saves = Vec::new();
        for p in rows(&self.content.systems["tables"], "p_functionalnpctable_main")
            .iter()
            .filter(|r| {
                i(r, "Type")
                    == i(
                        &self.content.systems["enums"]["FunctionalNPCType"],
                        "SavePoint",
                    )
                    && self.map_world(i(r, "MapID")) == world
            })
        {
            if self.savepoint_unlocked(p)? {
                saves.push(i(p, "ID"));
            }
        }
        saves.sort_unstable();
        v["unlocked_savepoints"] = json!(saves);
        let mut teleports = Vec::new();
        for p in self
            .content
            .table("travel", "p_functionalnpctable_main")
            .iter()
            .filter(|r| self.map_world(i(r, "MapID")) == world)
        {
            if self.teleport_unlocked(p)? {
                teleports.push(i(p, "ID"));
            }
        }
        teleports.sort_unstable();
        v["unlocked_teleport_id_list"] = json!(teleports);
        v.as_object_mut()
            .context("Map reply must be an object")?
            .remove("last_logout_location");
        v.as_object_mut().unwrap().remove("rotation");
        v["born_pos_type"] = json!(
            self.content
                .enum_value("EnmBornPosType", "ENM_BORN_DEFAULT_POS")?
        );
        if self.travel.teleport > 0 {
            v["born_pos_type"] = json!(
                self.content
                    .enum_value("EnmBornPosType", "ENM_BORN_TELEPORT")?
            );
        } else if self.travel.savepoint > 0 {
            v["born_pos_type"] = json!(
                self.content
                    .enum_value("EnmBornPosType", "ENM_BORN_SAVE_POINT")?
            );
        } else {
            let suppress = self.parallel_context()?.is_some_and(|c| {
                i(&c, "world") == self.map
                    && c["restore_entry"] != true
                    && i(&c, "mode") == self.return_mode("ENM_RETURN_POS_NO_USE").unwrap_or(-1)
            });
            let position = self
                .active_spawn(self.map)?
                .or(self.return_position(self.map)?)
                .or(if suppress {
                    None
                } else {
                    self.stored_position(self.map)?
                });
            if let Some(p) = position {
                v["born_pos_type"] = json!(
                    self.content
                        .enum_value("EnmBornPosType", "ENM_BORN_POSITION")?
                );
                v["last_logout_location"] = p["position"].clone();
                if let Some(rot) = p.get("rotation") {
                    v["rotation"] = rot.clone();
                }
            }
        }
        Ok(())
    }
    pub(super) fn accept_travel_position(&mut self, r: &Value) -> Result<bool> {
        let position = &r["location"];
        let target = if let Some(spawn) = self.active_spawn(self.map)? {
            Some(spawn["position"].clone())
        } else if self.travel.teleport > 0 {
            Some(vector(
                self.content
                    .row("travel", "p_functionalnpctable_main", self.travel.teleport)
                    .context("Entry teleport missing")?,
            )?)
        } else if self.travel.savepoint > 0 {
            Some(vector(
                self.savepoint(self.travel.savepoint)
                    .context("Entry savepoint missing")?,
            )?)
        } else {
            self.return_position(self.map)?
                .map(|p| p["position"].clone())
        };
        if let Some(target) = target
            && distance(position, &target)? > 5000.0 * 5000.0
        {
            if !self.travel.stale_logged {
                tracing::warn!(event="MAP_STALE_POSITION_IGNORED",map=self.map,location=?position,target=?target);
            }
            self.travel.stale_logged = true;
            return Ok(false);
        }
        Ok(true)
    }
    pub(super) fn finish_travel_position(&mut self) -> Result<()> {
        self.db()?.execute(
            "DELETE FROM qy_quest_spawn WHERE role=?1 AND map=?2 AND active=1",
            params![self.role()?, self.map],
        )?;
        self.complete_return(self.map, true)?;
        if self.travel.teleport != 0 || self.travel.savepoint != 0 {
            self.select_point(self.map, 0, 0)?;
        }
        Ok(())
    }
    pub(super) fn travel_request(
        &mut self,
        name: &str,
        r: &Value,
    ) -> Result<Option<Vec<Envelope>>> {
        if !matches!(name, "CS_ENTER_MAP" | "CS_FIN_ENTER_MAP") {
            return Ok(None);
        }
        let response = name.replacen("CS_", "SC_", 1);
        let target = i(r, "map_id");
        let phase = self.phase;
        let map = self.map;
        let travel = self.travel.clone();
        let temporary = self.temporary.clone();
        let battles = self.battles.clone();
        self.db()?.execute_batch("SAVEPOINT map_travel_operation")?;
        let operation = (|| -> Result<Vec<Envelope>> {
            check(i(r, "role_id") == self.role()?, "Map role differs")?;
            if name == "CS_ENTER_MAP" {
                let mode = i(r, "map_type");
                check(
                    self.content.maps.contains_key(&target)
                        && (mode == 0 || mode == self.map_kind(target))
                        && self.valid_return(i(r, "next_return_pos"))?,
                    "Map or return mode incompatible",
                )?;
                let role_entry = self.phase == Phase::Role;
                check(
                    matches!(self.phase, Phase::Role | Phase::Entered | Phase::MapReady),
                    "Map entry phase invalid",
                )?;
                let teleport = i(r, "teleport_id");
                let savepoint = i(r, "savepoint_id");
                let explicit = teleport != 0 || savepoint != 0;
                check(
                    self.content.loadable.contains(&target)
                        && (!explicit || self.valid_point(target, teleport, savepoint)?),
                    "Map or native entry point unavailable",
                )?;
                check(
                    self.phase != Phase::MapReady
                        || target == self.map
                            && (!explicit
                                || teleport == self.travel.teleport
                                    && savepoint == self.travel.savepoint),
                    "Pending map retry cannot change destination",
                )?;
                check(
                    self.phase != Phase::Entered || !self.battles.active(),
                    "Map entry during registered battle",
                )?;
                if target != self.map {
                    check(
                        self.phase == Phase::Entered
                            && (explicit
                                || self.authorized_story(self.map, target)?
                                || self.parallel_return(self.map, target)?
                                || self.can_resume(self.map, target)?
                                || self.has_unlock("map", target)?),
                        "Destination needs story access or native/admin unlock",
                    )?;
                    check(
                        !explicit
                            || self.map_world(target) == self.map_world(self.map)
                            || self.has_unlock("map", target)?
                            || self.authorized_story(self.map, target)?,
                        "Cross-world point lacks story access",
                    )?;
                    let source = self.map;
                    self.travel.departed = Some(source);
                    self.prepare_return(source, target, explicit)?;
                    self.remember_parallel(source, target, r)?;
                    if !explicit {
                        self.preserve_story_position(source, target)?;
                    }
                    self.set_feature_bytes(
                        &self.travel_key("pending_map_travel")?,
                        format!("{source}:{target}").as_bytes(),
                    )?;
                    self.map = target;
                }
                if self.phase == Phase::Entered || explicit {
                    self.select_point(self.map, teleport, savepoint)?;
                }
                if explicit {
                    self.db()?.execute(
                        "DELETE FROM qy_quest_spawn WHERE role=?1 AND map=?2",
                        params![self.role()?, self.map],
                    )?;
                } else {
                    self.db()?.execute(
                        "UPDATE qy_quest_spawn SET active=1 WHERE role=?1 AND map=?2",
                        params![self.role()?, self.map],
                    )?;
                }
                self.phase = Phase::MapReady;
                let ready = self.map_reply("SC_MAP_READY_NTF", json!({}))?;
                let accepted = self.map_reply(
                    "SC_ENTER_MAP",
                    json!({"result":0,"role_id":self.role()?,"map_info":self.clock_info()?}),
                )?;
                return Ok(if self.travel.departed.is_some() && !role_entry {
                    vec![accepted, ready]
                } else {
                    vec![ready, accepted]
                });
            }
            let duplicate = self.phase == Phase::Entered && self.travel.completed == Some(target);
            check(
                target == self.map && (self.phase == Phase::MapReady || duplicate),
                "Map completion differs from admitted entry",
            )?;
            let mut changed = Vec::new();
            let mut arrived = Vec::new();
            let changed_map = self.travel.departed.is_some();
            if !duplicate {
                self.db()?.execute(
                    "UPDATE qy_player SET map=?1 WHERE id=?2",
                    params![self.map, self.role()?],
                )?;
                if self.travel.savepoint > 0 {
                    self.db()?.execute("INSERT INTO qy_savepoint_current VALUES(?1,?2,?3) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id",params![self.role()?,self.map_world(self.map),self.travel.savepoint])?;
                }
                if self.travel.departed.is_some() {
                    self.clear_travel_key("quest_initial_map")?;
                    self.clear_travel_key("pending_map_travel")?;
                    if self.temporary.current.is_some() {
                        let retired = self
                            .temporary
                            .characters
                            .keys()
                            .copied()
                            .collect::<Vec<_>>();
                        self.temporary = Default::default();
                        changed.push(self.teams_reply()?);
                        if !retired.is_empty() {
                            changed
                                .push(self.r("SC_TMP_CHARACTER_DEL_NTF", json!({"list":retired}))?);
                        }
                    }
                    self.battles.clear_data();
                    self.travel.departed = None;
                    arrived.extend(self.settle_quest_map(self.map)?);
                }
                self.travel.completed = Some(self.map);
            }
            self.phase = Phase::Entered;
            self.complete_return(self.map, false)?;
            for q in query(
                self.db()?,
                "SELECT type,task FROM offline_quest WHERE role=?1 AND finished=1 ORDER BY type,task",
                [self.role()?],
            )? {
                if let Some(d) = self.content.tasks.get(&(i(&q, "type"), i(&q, "task")))
                    && i(d, "reward_id") > 0
                {
                    arrived.extend(
                        self.reward(
                            &format!("quest:{}:{}", i(&q, "type"), i(&q, "task")),
                            i(d, "reward_id"),
                        )?
                        .1,
                    );
                }
            }
            let p = query(
                self.db()?,
                "SELECT name,second_name FROM qy_player WHERE id=?1",
                [self.role()?],
            )?
            .remove(0);
            let (conf, attrs) = self.energy()?;
            let reply=self.map_reply("SC_FIN_ENTER_MAP",json!({"result":0,"role_id":self.role()?,"role_info":{"base_info":{"role_id":self.role()?,"role_name":p["name"],"second_role_name":p["second_name"],"gender":self.content.enum_value("EnmGender","ENM_GENDER_MALE")?,"role_name_inited":true,"level_data":self.level()?,"money":query(self.db()?,"SELECT type,amount FROM qy_wallet WHERE role=?1 ORDER BY type",[self.role()?])?,"player_attr":attrs},"map_info":self.clock_info()?,"global_conf":conf},"task_data":self.task_data()?}))?;
            if !duplicate && !changed_map {
                arrived.extend(self.settle_quest_map(self.map)?);
            }
            let mut out = vec![reply];
            out.extend(changed);
            out.extend(arrived);
            Ok(out)
        })();
        match operation {
            Ok(v) => {
                self.db()?.execute_batch("RELEASE map_travel_operation")?;
                Ok(Some(v))
            }
            Err(e) if e.downcast_ref::<RuleViolation>().is_some() => {
                self.db()?.execute_batch(
                    "ROLLBACK TO map_travel_operation; RELEASE map_travel_operation",
                )?;
                self.phase = phase;
                self.map = map;
                self.travel = travel;
                self.temporary = temporary;
                self.battles = battles;
                tracing::warn!(event="MAP_TRAVEL_REJECTED",target,reason=%e);
                Ok(Some(vec![
                    self.r(&response, json!({"result":self.invalid()?}))?,
                ]))
            }
            Err(e) => {
                self.db()?.execute_batch(
                    "ROLLBACK TO map_travel_operation; RELEASE map_travel_operation",
                )?;
                self.phase = phase;
                self.map = map;
                self.travel = travel;
                self.temporary = temporary;
                self.battles = battles;
                Err(e)
            }
        }
    }
    fn map_world(&self, id: i64) -> i64 {
        self.content.maps.get(&id).map_or(0, |m| i(m, "WorldID"))
    }
    fn map_kind(&self, id: i64) -> i64 {
        self.content.maps.get(&id).map_or(0, |m| i(m, "WorldType"))
    }
    fn travel_key(&self, name: &str) -> Result<String> {
        Ok(format!("{name}_{}", self.role()?))
    }
    fn clear_travel_key(&self, name: &str) -> Result<()> {
        self.db()?.execute(
            "DELETE FROM local_feature_setting WHERE name=?1",
            [self.travel_key(name)?],
        )?;
        Ok(())
    }
    fn return_mode(&self, name: &str) -> Result<i64> {
        Ok(i64::from(self.content.enum_value("EnmReturnPos", name)?))
    }
    fn valid_return(&self, mode: i64) -> Result<bool> {
        Ok([
            self.return_mode("ENM_RETURN_POS_IGNORE")?,
            self.return_mode("ENM_RETURN_POS_USE")?,
            self.return_mode("ENM_RETURN_POS_NO_USE")?,
        ]
        .contains(&mode))
    }
    fn parallel_context(&self) -> Result<Option<Value>> {
        let b = self.feature_bytes(&self.travel_key("parallel_return")?)?;
        if b.is_empty() {
            return Ok(None);
        }
        ensure!(b.len() <= 2048, "Parallel context exceeds bound");
        let c: Value = serde_json::from_slice(&b)?;
        let keys = c
            .as_object()
            .context("Parallel context must be an object")?;
        let legacy = keys.len() == 3
            && ["world", "parallel", "mode"]
                .iter()
                .all(|k| keys.contains_key(*k));
        let allowed = [
            "world",
            "parallel",
            "mode",
            "version",
            "entry",
            "returning",
            "restore_entry",
        ];
        ensure!(
            (legacy
                || i(&c, "version") == 2
                    && keys.keys().all(|k| allowed.contains(&k.as_str()))
                    && c["returning"].is_boolean()
                    && c["restore_entry"].is_boolean())
                && self.valid_return(i(&c, "mode"))?
                && self.map_kind(i(&c, "world"))
                    == i64::from(self.content.enum_value("EnmMapType", "ENM_MAP_WORLD")?)
                && self.map_kind(i(&c, "parallel"))
                    == i64::from(
                        self.content
                            .enum_value("EnmMapType", "ENM_MAP_PARALLEL_WORLD")?
                    )
                && self.content.loadable.contains(&i(&c, "world"))
                && self.content.loadable.contains(&i(&c, "parallel")),
            "Parallel context identities invalid"
        );
        if let Some(entry) = c.get("entry") {
            let keys = entry
                .as_object()
                .context("Parallel entry must be an object")?;
            ensure!(
                keys.contains_key("position")
                    && keys
                        .keys()
                        .all(|k| ["position", "rotation"].contains(&k.as_str())),
                "Parallel entry shape invalid"
            );
            for key in keys.keys() {
                let v = &entry[key];
                ensure!(
                    v.as_object().is_some_and(|o| o.len() == 3),
                    "Parallel vector shape invalid"
                );
                xyz(v, if key == "position" { 10_000_000 } else { 360 })?;
            }
        }
        ensure!(
            c["restore_entry"] != true || c["returning"] == true && c.get("entry").is_some(),
            "Parallel restoration lacks entry/admission"
        );
        Ok(Some(c))
    }
    fn main_world(&self, map: i64) -> Result<i64> {
        Ok(self
            .parallel_context()?
            .filter(|c| i(c, "parallel") == map)
            .map_or(map, |c| i(&c, "world")))
    }
    fn parallel_return(&self, source: i64, target: i64) -> Result<bool> {
        Ok(self
            .parallel_context()?
            .is_some_and(|c| i(&c, "parallel") == source && i(&c, "world") == target))
    }
    fn stored_position(&self, map: i64) -> Result<Option<Value>> {
        if let Some(p) = query(
            self.db()?,
            "SELECT x,y,z FROM offline_position WHERE role=?1 AND map=?2",
            params![self.role()?, map],
        )?
        .first()
        {
            xyz(p, 10_000_000)?;
            return Ok(Some(json!({"position":p,"source":"location_sync"})));
        }
        let world = self.map_world(map);
        for c in self
            .content
            .table("catalog", "qyokala_resume_checkpoints")
            .iter()
            .filter(|r| i(r, "world_id") == world)
        {
            let k = i(c, "task_type");
            let task = i(c, "task_id");
            let q = self.quest(k, task)?;
            if q.as_ref().is_none_or(|(q, done)| {
                *done || !numbers(c, "valid_steps").contains(&i(&q["current_step"], "step_id"))
            }) {
                continue;
            }
            let complete=query(self.db()?,"SELECT progress FROM offline_quest_action WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,k,task,i(c,"completed_action")])?.first().is_some_and(|r|i(r,"progress")==1);
            if !complete {
                continue;
            }
            let p = rows(c, "position");
            let r = rows(c, "rotation");
            ensure!(
                p.len() == 3
                    && r.len() == 3
                    && p.iter().chain(r).all(|n| n
                        .as_f64()
                        .is_some_and(|v| v.is_finite() && v.abs() <= 10_000_000.0)),
                "Scene checkpoint transform invalid"
            );
            return Ok(Some(
                json!({"position":{"x":p[0].as_f64().unwrap().floor() as i64,"y":p[1].as_f64().unwrap().floor() as i64,"z":p[2].as_f64().unwrap().floor() as i64},"rotation":{"x":r[0].as_f64().unwrap().round() as i64,"y":r[1].as_f64().unwrap().round() as i64,"z":r[2].as_f64().unwrap().round() as i64},"source":"scene_exit"}),
            ));
        }
        Ok(None)
    }
    fn store_position(&self, map: i64, p: &Value) -> Result<()> {
        ensure!(self.content.maps.contains_key(&map), "Unknown position map");
        let [x, y, z] = xyz(p, 10_000_000)?;
        self.db()?.execute("INSERT INTO offline_position VALUES(?1,?2,?3,?4,?5) ON CONFLICT(role,map) DO UPDATE SET x=excluded.x,y=excluded.y,z=excluded.z WHERE x!=excluded.x OR y!=excluded.y OR z!=excluded.z",params![self.role()?,map,x,y,z])?;
        Ok(())
    }
    fn savepoint(&self, id: i64) -> Option<&Value> {
        rows(&self.content.systems["tables"], "p_functionalnpctable_main")
            .iter()
            .find(|r| {
                i(r, "ID") == id
                    && i(r, "Type")
                        == i(
                            &self.content.systems["enums"]["FunctionalNPCType"],
                            "SavePoint",
                        )
            })
    }
    fn savepoint_unlocked(&self, p: &Value) -> Result<bool> {
        let t = rows(&self.content.systems["tables"], "p_savepointtemplatetable")
            .iter()
            .find(|r| i(r, "ID") == i(p, "TemplateID"))
            .context("Savepoint template missing")?;
        Ok(flag(t, "bDefault")
            || !query(
                self.db()?,
                "SELECT 1 AS present FROM qy_savepoint WHERE role=?1 AND id=?2",
                params![self.role()?, i(p, "ID")],
            )?
            .is_empty())
    }
    fn teleport_unlocked(&self, p: &Value) -> Result<bool> {
        Ok(
            i(p, "TemplateID") == i(self.content.domain("travel"), "default_teleport_template")
                || self.has_unlock("teleport", i(p, "ID"))?,
        )
    }
    fn point_targets(&self, p: &Value, target: i64) -> bool {
        self.content.loadable.contains(&target)
            && self.map_world(i(p, "MapID")) > 0
            && self.map_world(i(p, "MapID")) == self.map_world(target)
            && self
                .content
                .maps
                .get(&i(p, "MapID"))
                .zip(self.content.maps.get(&target))
                .is_some_and(|(a, b)| a["LevelPath"] == b["LevelPath"])
    }
    fn valid_point(&self, target: i64, teleport: i64, savepoint: i64) -> Result<bool> {
        if teleport < 0 || savepoint < 0 || teleport != 0 && savepoint != 0 {
            return Ok(false);
        }
        if teleport > 0 {
            return if let Some(p) =
                self.content
                    .row("travel", "p_functionalnpctable_main", teleport)
            {
                Ok(self.point_targets(p, target) && self.teleport_unlocked(p)?)
            } else {
                Ok(false)
            };
        }
        if savepoint > 0 {
            return if let Some(p) = self.savepoint(savepoint) {
                Ok(self.point_targets(p, target) && self.savepoint_unlocked(p)?)
            } else {
                Ok(false)
            };
        }
        Ok(false)
    }
    fn select_point(&mut self, target: i64, teleport: i64, savepoint: i64) -> Result<()> {
        self.travel.teleport = teleport;
        self.travel.savepoint = savepoint;
        self.travel.stale_logged = false;
        if teleport == 0 && savepoint == 0 {
            self.clear_travel_key("map_entry_point")?;
        } else {
            self.set_feature_bytes(
                &self.travel_key("map_entry_point")?,
                &serde_json::to_vec(
                    &json!({"map":target,"teleport":teleport,"savepoint":savepoint}),
                )?,
            )?;
        }
        Ok(())
    }
    fn stored_point(&self, target: i64) -> Result<(i64, i64)> {
        let b = self.feature_bytes(&self.travel_key("map_entry_point")?)?;
        if b.is_empty() {
            return Ok((0, 0));
        }
        ensure!(b.len() <= 256, "Stored entry point exceeds bound");
        let v: Value = serde_json::from_slice(&b)?;
        ensure!(
            v.as_object().is_some_and(|o| o.len() == 3
                && ["map", "teleport", "savepoint"]
                    .iter()
                    .all(|k| o.get(*k).is_some_and(Value::is_i64)))
                && i(&v, "map") == target
                && self.valid_point(target, i(&v, "teleport"), i(&v, "savepoint"))?,
            "Stored entry point differs from unlocked destination"
        );
        Ok((i(&v, "teleport"), i(&v, "savepoint")))
    }
    fn active_spawn(&self, map: i64) -> Result<Option<Value>> {
        let row = query(
            self.db()?,
            "SELECT type,task,action,x,y,z,pitch,yaw,roll FROM qy_quest_spawn WHERE role=?1 AND map=?2 AND active=1",
            params![self.role()?, map],
        )?;
        let Some(r) = row.first() else {
            return Ok(None);
        };
        let k = i(r, "type");
        let a = self
            .content
            .actions
            .get(&(k, i(r, "action")))
            .context("Stored spawn action missing")?;
        ensure!(i(a,"server_target_type")==44&&self.content.steps.get(&(k,i(a,"origin_step"))).is_some_and(|s|i(s,"origin_task_id")==i(r,"task"))&&super::quest_actions::positive(a["server_param1"].as_str().context("Spawn destination missing")?)?==map&&super::quest_actions::transform(a["server_param2"].as_str().context("Spawn position missing")?,false)?==[i(r,"x"),i(r,"y"),i(r,"z")]&&super::quest_actions::transform(a["server_param3"].as_str().context("Spawn rotation missing")?,true)?==[i(r,"pitch"),i(r,"yaw"),i(r,"roll")]&&!query(self.db()?,"SELECT 1 AS present FROM qy_quest_effect WHERE role=?1 AND type=?2 AND task=?3 AND action=?4",params![self.role()?,k,i(r,"task"),i(r,"action")])?.is_empty(),"Stored quest spawn differs from committed authored transform");
        Ok(Some(
            json!({"position":{"x":i(r,"x"),"y":i(r,"y"),"z":i(r,"z")},"rotation":{"x":i(r,"pitch"),"y":i(r,"yaw"),"z":i(r,"roll")},"source":"authored_quest_spawn"}),
        ))
    }
    fn has_spawn(&self, map: i64) -> Result<bool> {
        Ok(!query(
            self.db()?,
            "SELECT 1 AS present FROM qy_quest_spawn WHERE role=?1 AND map=?2",
            params![self.role()?, map],
        )?
        .is_empty())
    }
    fn authorized_story(&self, source: i64, target: i64) -> Result<bool> {
        if !self.content.loadable.contains(&target) || !self.content.maps.contains_key(&source) {
            return Ok(false);
        }
        for q in query(
            self.db()?,
            "SELECT type,task,step FROM offline_quest WHERE role=?1 AND activated=1 AND finished=0",
            [self.role()?],
        )? {
            let k = i(&q, "type");
            let Some(s) = self.content.steps.get(&(k, i(&q, "step"))) else {
                continue;
            };
            if i(s, "origin_task_id") != i(&q, "task") {
                continue;
            }
            for id in numbers(s, "actions") {
                if let Some(a) = self.content.actions.get(&(k, id))
                    && i(a, "origin_step") == i(&q, "step")
                    && flag(a, "necessary")
                    && i(a, "server_target_type") == 46
                    && a["server_param1"].as_str() == Some(target.to_string().as_str())
                    && i(a, "MapID") == self.map_world(source)
                {
                    return Ok(true);
                }
            }
        }
        Ok(false)
    }
    fn unfinished_map_quests(&self, map: i64) -> Result<Vec<Value>> {
        let mut out = Vec::new();
        for q in query(
            self.db()?,
            "SELECT type,task,step FROM offline_quest WHERE role=?1 AND activated=1 AND finished=0 LIMIT 2048",
            [self.role()?],
        )? {
            let k = i(&q, "type");
            if let Some(s) = self.content.steps.get(&(k, i(&q, "step")))
                && numbers(s, "actions").iter().any(|id| {
                    self.content.actions.get(&(k, *id)).is_some_and(|a| {
                        flag(a, "necessary") && [map, self.map_world(map)].contains(&i(a, "MapID"))
                    })
                })
            {
                out.push(json!({"type":k,"task":i(&q,"task")}));
            }
        }
        Ok(out)
    }
    fn authored_exit(&self, source: i64, target: i64) -> Result<bool> {
        let expected = target.to_string();
        for q in query(
            self.db()?,
            "SELECT type,task,step FROM offline_quest WHERE role=?1 AND activated=1 AND finished=0 LIMIT 2048",
            [self.role()?],
        )? {
            let k = i(&q, "type");
            let task = i(&q, "task");
            let steps = numbers(
                self.content
                    .tasks
                    .get(&(k, task))
                    .context("Exit quest missing")?,
                "steps",
            );
            let index = steps
                .iter()
                .position(|s| *s == i(&q, "step"))
                .context("Exit step outside quest")?;
            for (offset, &step) in steps[index.saturating_sub(1)..=index].iter().enumerate() {
                let current = step == i(&q, "step");
                let _ = offset;
                for id in numbers(
                    self.content
                        .steps
                        .get(&(k, step))
                        .context("Exit step missing")?,
                    "actions",
                ) {
                    let Some(a) = self.content.actions.get(&(k, id)) else {
                        continue;
                    };
                    if ![source, self.map_world(source)].contains(&i(a, "MapID")) {
                        continue;
                    }
                    if current
                        && (i(a, "target_type") == 1011
                            || [1002, 1021].contains(&i(a, "target_type"))
                                && a["client_param1"] == expected)
                    {
                        return Ok(true);
                    }
                    if !current&&i(a,"target_type")==1011&&!query(self.db()?,"SELECT 1 AS present FROM offline_quest_action WHERE role=?1 AND type=?2 AND task=?3 AND action=?4 AND progress=1",params![self.role()?,k,task,id])?.is_empty(){return Ok(true)}
                }
            }
        }
        Ok(false)
    }
    fn can_resume(&self, source: i64, target: i64) -> Result<bool> {
        let b = self.feature_bytes(&self.travel_key("parallel_resume")?)?;
        if b.is_empty() {
            return Ok(false);
        }
        ensure!(b.len() <= 8192, "Parallel resume exceeds bound");
        let s: Value = serde_json::from_slice(&b)?;
        let q = rows(&s, "quests");
        ensure!(
            s.as_object().is_some_and(|o| o.len() == 3)
                && ["world", "parallel", "quests"]
                    .iter()
                    .all(|k| s.get(*k).is_some())
                && (1..=32).contains(&q.len())
                && self.content.loadable.contains(&i(&s, "world"))
                && self.content.loadable.contains(&i(&s, "parallel"))
                && self.map_kind(i(&s, "world"))
                    == i64::from(self.content.enum_value("EnmMapType", "ENM_MAP_WORLD")?)
                && self.map_kind(i(&s, "parallel"))
                    == i64::from(
                        self.content
                            .enum_value("EnmMapType", "ENM_MAP_PARALLEL_WORLD")?
                    )
                && q.iter().all(|q| q.as_object().is_some_and(|o| o.len() == 2)
                    && self
                        .content
                        .tasks
                        .contains_key(&(i(q, "type"), i(q, "task")))),
            "Parallel resume identities invalid"
        );
        if source != i(&s, "world") || target != i(&s, "parallel") {
            return Ok(false);
        }
        let active = self.unfinished_map_quests(target)?;
        Ok(q.iter().any(|q| {
            active
                .iter()
                .any(|a| i(a, "type") == i(q, "type") && i(a, "task") == i(q, "task"))
        }))
    }
    fn return_position(&self, target: i64) -> Result<Option<Value>> {
        Ok(self
            .parallel_context()?
            .filter(|c| i(c, "world") == target && c["restore_entry"] == true)
            .map(|c| c["entry"].clone()))
    }
    fn complete_return(&self, target: i64, location: bool) -> Result<()> {
        if let Some(c) = self.parallel_context()?
            && i(&c, "world") == target
            && (location
                || c["restore_entry"] != true
                    && i(&c, "mode") != self.return_mode("ENM_RETURN_POS_NO_USE")?)
        {
            self.clear_travel_key("parallel_return")?;
        }
        Ok(())
    }
}
