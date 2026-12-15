use super::storage::{flag, integer as i, rows};
use crate::profiles::ProfileSeeds;
use anyhow::{Context, Result, ensure};
use serde_json::Value;
use std::{
    collections::{HashMap, HashSet},
    path::Path,
    sync::Arc,
};
pub struct Content {
    pub seeds: Arc<ProfileSeeds>,
    pub initial: Value,
    pub contracts: Value,
    pub systems: Value,
    pub attributes: super::attributes::OwnedAttributes,
    pub tasks: HashMap<(i64, i64), Value>,
    pub steps: HashMap<(i64, i64), Value>,
    pub actions: HashMap<(i64, i64), Value>,
    pub variables: HashMap<(i64, i64), Value>,
    pub maps: HashMap<i64, Value>,
    pub loadable: HashSet<i64>,
    pub guide_steps: HashMap<i64, HashSet<i64>>,
    pub response_pairs: HashMap<String, String>,
    pub domains: HashMap<String, Value>,
    pub gacha: super::gacha::Rules,
    pub motive_profiles: HashMap<(i64, i64, i64, i64), usize>,
    indexed_tables: HashMap<String, HashMap<String, HashMap<i64, usize>>>,
}
impl Content {
    pub fn audit(&self) -> Value {
        let configured = rows(self.domain("quest_action_rules"), "rules");
        let supported = configured
            .iter()
            .map(|r| i(r, "type"))
            .chain([0, 4, 46])
            .collect::<HashSet<_>>();
        let mut pending = std::collections::BTreeMap::<i64, usize>::new();
        for a in self.actions.values() {
            let kind = i(a, "server_target_type");
            if !supported.contains(&kind) {
                *pending.entry(kind).or_default() += 1;
            }
        }
        serde_json::json!({"client_sha256":crate::CLIENT_SHA256,"scope":"source-and-content-audit-not-live-gameplay","http":"hyper","gameplay_ready":false,"task_count":self.tasks.len(),"step_count":self.steps.len(),"action_count":self.actions.len(),"implemented_configured_quest_operations":configured,"special_quest_operations":{"0":"client-reported action","4":"admitted map arrival","46":"admitted story map arrival"},"pending_quest_types":pending.into_iter().map(|(kind,count)|serde_json::json!({"type":kind,"authored_actions":count,"evidence":rows(self.domain("quest_action_rules"),"pending_rules").iter().find(|r|i(r,"type")==kind).cloned().unwrap_or_else(||serde_json::json!({"reason":"No recovered server operation or validated local rule","next_evidence":"Matching official request/state transition or authored subsystem contract"}))})).collect::<Vec<_>>(),"item_count":self.table("catalog","p_itemtable").len(),"gacha_pools":self.gacha.pools.len(),"gacha_rules_sha256":self.gacha.sha256,"loadable_map_count":self.loadable.len(),"case_count":self.table("case_mechanics","p_casetable").len(),"clue_count":self.table("case_mechanics","p_casecluetable").len(),"legacy_template_contracts":{"reads":self.contracts["reads"].as_object().map_or(0,|r|r.len()),"pairs":self.contracts["pairs"].as_object().map_or(0,|r|r.len())}})
    }
    pub fn load(data: &Path, seeds: Arc<ProfileSeeds>) -> Result<Self> {
        let initial: Value =
            serde_json::from_slice(&std::fs::read(data.join("content/initial_character.json"))?)?;
        let manifest: Value = serde_json::from_slice(&std::fs::read(
            data.join("content/initial_character_manifest.json"),
        )?)?;
        use sha2::{Digest, Sha256};
        ensure!(
            hex::encode(Sha256::digest(std::fs::read(
                data.join("content/initial_character.json")
            )?)) == manifest["initial_character_sha256"]
                .as_str()
                .context("Missing initial character hash")?,
            "Initial attributes hash differs"
        );
        ensure!(
            initial["client_sha256"] == crate::CLIENT_SHA256,
            "Initial character build differs"
        );
        let contracts = serde_json::from_slice(&std::fs::read(data.join("contracts.json"))?)?;
        let system_bytes = std::fs::read(data.join("content/systems.json"))?;
        let manifest: Value =
            serde_json::from_slice(&std::fs::read(data.join("content/systems_manifest.json"))?)?;
        ensure!(
            hex::encode(Sha256::digest(&system_bytes))
                == manifest["systems_sha256"]
                    .as_str()
                    .context("Missing systems hash")?,
            "Systems hash differs"
        );
        let systems: Value = serde_json::from_slice(&system_bytes)?;
        ensure!(
            systems["client_sha256"] == crate::CLIENT_SHA256,
            "Systems build differs"
        );
        let profile: Value =
            serde_json::from_slice(&std::fs::read(data.join("build_profile.json"))?)?;
        let attributes = super::attributes::OwnedAttributes::load(data)?;
        let mut domains = HashMap::new();
        for name in [
            "economy",
            "motive_progression",
            "world_mechanics",
            "menus",
            "events",
            "exposure",
            "travel",
            "case_mechanics",
            "affinity",
            "quest_letters",
            "quest_action_rules",
            "battle_attributes",
            "temporary_characters",
        ] {
            let file = data.join(format!("content/{name}.json"));
            let bytes = std::fs::read(&file)?;
            ensure!(
                bytes.len() <= 16 * 1024 * 1024,
                "Domain content exceeds bound"
            );
            let manifest: Value = serde_json::from_slice(&std::fs::read(
                data.join(format!("content/{name}_manifest.json")),
            )?)?;
            let key = match name {
                "quest_action_rules" => "rules_sha256".to_owned(),
                "quest_letters" => "letters_sha256".to_owned(),
                _ => format!("{name}_sha256"),
            };
            ensure!(
                hex::encode(Sha256::digest(&bytes)).eq_ignore_ascii_case(
                    manifest[&key]
                        .as_str()
                        .with_context(|| format!("Missing {key}"))?
                ),
                "Domain content hash differs: {name}"
            );
            let document: Value = serde_json::from_slice(&bytes)?;
            ensure!(
                document["client_sha256"]
                    .as_str()
                    .is_some_and(|s| s.eq_ignore_ascii_case(crate::CLIENT_SHA256)),
                "Domain build differs: {name}"
            );
            domains.insert(name.to_owned(), document);
        }
        let mut result = Self {
            gacha: super::gacha::Rules::default(),
            motive_profiles: HashMap::new(),
            indexed_tables: HashMap::new(),
            domains,
            attributes,
            seeds,
            initial,
            contracts,
            systems,
            tasks: HashMap::new(),
            steps: HashMap::new(),
            actions: HashMap::new(),
            variables: HashMap::new(),
            maps: HashMap::new(),
            loadable: rows(&profile, "available_map_ids")
                .iter()
                .filter_map(Value::as_i64)
                .collect(),
            guide_steps: HashMap::new(),
            response_pairs: HashMap::new(),
        };
        let policy_bytes = std::fs::read(data.join("content/events_policy.json"))?;
        ensure!(policy_bytes.len() <= 65536, "Event policy exceeds bound");
        let policy: Value = serde_json::from_slice(&policy_bytes)?;
        ensure!(
            policy["client_sha256"] == crate::CLIENT_SHA256
                && policy["scope"] == "private-server-local-policy"
                && policy["reset_offset_minutes"]
                    .as_i64()
                    .is_some_and(|n| (-840..=840).contains(&n))
                && policy["permanent_task_activities"].is_boolean(),
            "Invalid event policy"
        );
        result.domains.insert("events_policy".into(), policy);
        for suffix in ["", "_questmain", "_poiquest", "_wanted", "_dailytask"] {
            for (prefix, target) in [
                ("p_taskslist", &mut result.tasks),
                ("p_tasksteps", &mut result.steps),
                ("p_taskactions", &mut result.actions),
                ("p_tasklocalvar", &mut result.variables),
            ] {
                for r in rows(&result.seeds.tables, &format!("{prefix}{suffix}")) {
                    let kind = i(r, "TaskType");
                    let key = (if kind == 0 { 1 } else { kind }, i(r, "ID"));
                    target.insert(key, r.clone());
                }
            }
        }
        for map in rows(&result.seeds.tables, "p_mapdatatable") {
            result.maps.insert(i(map, "ID"), map.clone());
        }
        ensure!(
            result
                .loadable
                .iter()
                .all(|id| result.maps.contains_key(id)),
            "Loadable map is absent from build"
        );
        let steps: HashMap<_, _> = rows(&result.seeds.collectibles["tables"], "c_guidesteptable")
            .iter()
            .map(|r| (i(r, "ID"), r))
            .collect();
        for guide in rows(&result.seeds.collectibles["tables"], "p_guideplatformtable") {
            let mut reachable = HashSet::new();
            for platform in ["GuideID_PC", "GuideID_Mobile", "GuideID_Gamepad"] {
                let mut next = i(guide, platform);
                let mut path = HashSet::new();
                while next > 0 && path.insert(next) {
                    ensure!(path.len() <= 2048, "Guide chain exceeds bound");
                    let Some(step) = steps.get(&next) else { break };
                    reachable.insert(next);
                    next = i(step, "GuideInstanceID");
                }
            }
            result.guide_steps.insert(i(guide, "ID"), reachable);
        }
        let cat = &result.seeds.catalog;
        let status = |name: &str| {
            cat.ids
                .get(name)
                .and_then(|id| cat.command_type(*id).ok())
                .and_then(|t| cat.messages.get(t.trim_start_matches('.')))
                .is_some_and(|m| {
                    m.field.iter().any(|f| {
                        matches!(f.name(), "result" | "ret")
                            && matches!(
                                f.r#type(),
                                prost_types::field_descriptor_proto::Type::Int32
                                    | prost_types::field_descriptor_proto::Type::Uint32
                            )
                            && f.label() != prost_types::field_descriptor_proto::Label::Repeated
                            && f.oneof_index.is_none()
                    })
                })
        };
        let mut groups: HashMap<String, Vec<String>> = HashMap::new();
        for command in cat.commands.values().filter(|c| {
            c.name.starts_with("SC_")
                && !c.name.contains("_NTF")
                && !c.name.contains("_NOTIFY")
                && status(&c.name)
        }) {
            groups
                .entry(pair_key(&command.name))
                .or_default()
                .push(command.name.clone());
        }
        for command in cat.commands.values().filter(|c| c.name.starts_with("CS_")) {
            let direct = format!("SC_{}", &command.name[3..]);
            if status(&direct) {
                result.response_pairs.insert(command.name.clone(), direct);
            } else if let Some(group) = groups.get(&pair_key(&command.name))
                && group.len() == 1
            {
                result
                    .response_pairs
                    .insert(command.name.clone(), group[0].clone());
            }
        }
        let paths = result
            .loadable
            .iter()
            .filter_map(|id| {
                result
                    .maps
                    .get(id)
                    .and_then(|m| m["LevelPath"].as_str())
                    .filter(|p| !p.is_empty())
                    .map(str::to_owned)
            })
            .collect::<HashSet<_>>();
        result.loadable.extend(
            result
                .maps
                .values()
                .filter(|m| {
                    m["LevelPath"].as_str().is_some_and(|p| paths.contains(p))
                        && !flag(m, "bClientOnly")
                        && flag(m, "bManipulateRole")
                })
                .map(|m| i(m, "ID")),
        );
        let destinations = result
            .actions
            .values()
            .filter(|a| i(a, "server_target_type") == 46)
            .filter_map(|a| {
                a["server_param1"]
                    .as_str()
                    .and_then(|s| s.parse::<i64>().ok())
            })
            .collect::<HashSet<_>>();
        for level in rows(result.domain("world_mechanics"), "verified_story_levels").to_vec() {
            for id in rows(&level, "story_map_ids")
                .iter()
                .filter_map(Value::as_i64)
            {
                let m = result.maps.get(&id).context("Verified story map missing")?;
                ensure!(
                    destinations.contains(&id)
                        && m["LevelPath"] == level["level_path"]
                        && !flag(m, "bClientOnly")
                        && flag(m, "bManipulateRole"),
                    "Verified story physical level differs"
                );
                result.loadable.insert(id);
            }
        }
        for source in ["catalog".to_owned(), "collectibles".to_owned()]
            .into_iter()
            .chain(result.domains.keys().cloned())
            .collect::<Vec<_>>()
        {
            let doc = match source.as_str() {
                "catalog" => &result.seeds.tables,
                "collectibles" => &result.seeds.collectibles,
                _ => result.domain(&source),
            };
            let root = doc.get("tables").unwrap_or(doc);
            let mut tables = HashMap::new();
            if let Some(object) = root.as_object() {
                for (name, value) in object {
                    if let Some(rows) = value.as_array() {
                        let mut index = HashMap::new();
                        for (position, row) in rows.iter().enumerate() {
                            if let Some(id) = row["ID"].as_i64().or_else(|| row["id"].as_i64()) {
                                index.entry(id).or_insert(position);
                            }
                        }
                        tables.insert(name.clone(), index);
                    }
                }
            }
            result.indexed_tables.insert(source, tables);
        }
        let indices = rows(result.domain("motive_progression"), "attribute_profiles")
            .iter()
            .enumerate()
            .map(|(index, row)| {
                result.attributes.validate(rows(row, "attributes"))?;
                Ok((
                    (
                        i(row, "id"),
                        i(row, "level"),
                        i(row, "break_level"),
                        i(row, "refine"),
                    ),
                    index,
                ))
            })
            .collect::<Result<Vec<_>>>()?;
        for (key, index) in indices {
            ensure!(
                result.motive_profiles.insert(key, index).is_none(),
                "Duplicate Motive attribute profile"
            );
        }
        for effect in [
            "AddCoin",
            "AddCharacter",
            "AddEquipment",
            "AddMotive",
            "AddStamina",
            "AddTeamExp",
            "AddHeadIcon",
            "AddHeadFrame",
            "AddTitle",
            "AddProfileDecoration",
            "AddCharacterSkin",
            "AddVehicleSkin",
            "ConvertFurniture",
            "AddSilverCreature",
            "OpenBookUI",
            "UnlockComposeRecipe",
            "AddDrop",
            "SelectAward",
        ] {
            ensure!(
                result.effect(effect) > 0,
                "Required item effect {effect} is missing from build metadata"
            );
        }
        result.gacha =
            super::gacha::Rules::load(&result, &data.join("gacha-private-defaults.json"))?;
        Ok(result)
    }
    pub fn enum_value(&self, kind: &str, name: &str) -> Result<i32> {
        self.seeds
            .catalog
            .enums
            .get(&format!("msg.{kind}"))
            .and_then(|e| e.get(name))
            .copied()
            .context("Missing build enum")
    }
    pub fn domain(&self, name: &str) -> &Value {
        &self.domains[name]
    }
    pub fn table(&self, source: &str, name: &str) -> &[Value] {
        let document = match source {
            "catalog" => &self.seeds.tables,
            "collectibles" => &self.seeds.collectibles,
            _ => &self.domains[source],
        };
        if document.get("tables").is_some() {
            rows(&document["tables"], name)
        } else {
            rows(document, name)
        }
    }
    pub fn row(&self, source: &str, table: &str, id: i64) -> Option<&Value> {
        let position = *self.indexed_tables.get(source)?.get(table)?.get(&id)?;
        self.table(source, table).get(position)
    }
    pub fn effect(&self, name: &str) -> i64 {
        i(&self.domains["economy"]["enums"]["UseEffectType"], name)
    }
    pub fn item(&self, id: i64) -> Option<&Value> {
        self.row("catalog", "p_itemtable", id)
    }
    pub fn currency(&self, item: i64) -> Option<i64> {
        let r = self.item(item)?;
        if i(r, "UseType") == self.effect("AddCoin") {
            rows(r, "Param").first().and_then(Value::as_i64)
        } else {
            None
        }
    }
}
fn pair_key(name: &str) -> String {
    let uppercase = name[3..].to_ascii_uppercase();
    let mut parts: Vec<_> = uppercase.split('_').collect();
    let marker = |s: &str| {
        matches!(
            s,
            "REQ" | "REQUEST" | "RES" | "RSP" | "RESP" | "RESPONSE" | "ACK"
        )
    };
    if parts.len() > 1 && marker(parts[0]) {
        parts.remove(0);
    }
    if parts.len() > 1 && marker(parts[parts.len() - 1]) {
        parts.pop();
    }
    parts.join("_")
}
