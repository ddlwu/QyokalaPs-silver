use super::economy::numbers;
use super::*;
#[derive(Clone, Default)]
pub(super) struct BattleState {
    next: u64,
    encounters: HashMap<Identity, (u64, i32)>,
    issued: HashMap<i64, (i64, i64, HashSet<i64>)>,
}
impl BattleState {
    pub(super) fn clear(&mut self) {
        self.encounters.clear();
        self.issued.clear();
    }
    pub(super) fn clear_data(&mut self) {
        self.issued.clear();
    }
    pub(super) fn active(&self) -> bool {
        !self.encounters.is_empty()
    }
}
#[derive(Clone, PartialEq, Eq, Hash)]
struct Identity {
    kind: i64,
    field: i64,
    instance: i64,
    source: i64,
    play: u64,
}
impl Identity {
    fn from(r: &Value) -> Self {
        Self {
            kind: i(r, "battle_type"),
            field: i(r, "battle_field_id"),
            instance: i(r, "battle_inst_id"),
            source: i(r, "monster_from_type"),
            play: r["battle_play_id"].as_u64().unwrap_or(0),
        }
    }
}
impl Game {
    pub(super) fn battle(&mut self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        let out = match name {
            "CS_ENTER_BATTLE" => {
                let identity = Identity::from(r);
                let valid = self.phase == Phase::Entered
                    && identity.kind
                        > i64::from(
                            self.content
                                .enum_value("EBattleType", "ENM_BATTLE_TYPE_INVALID")?,
                        )
                    && identity.kind
                        < i64::from(
                            self.content
                                .enum_value("EBattleType", "ENM_BATTLE_TYPE_MAX")?,
                        )
                    && self
                        .content
                        .table("catalog", "c_battlefieldsystemtable")
                        .iter()
                        .any(|f| i(f, "ID") == identity.field)
                    && identity.source
                        >= i64::from(
                            self.content
                                .enum_value("EnmMonsterFromType", "EMONSTER_FROM_INVALID")?,
                        )
                    && identity.source
                        <= i64::from(
                            self.content
                                .enum_value("EnmMonsterFromType", "EMONSTER_FROM_TASK")?,
                        );
                let mut v = json!({"ret":self.invalid()?,"battle_type":identity.kind,"battle_field_id":identity.field});
                if valid {
                    if i(r, "blackboard_group") != 0
                        || (!self.battles.encounters.contains_key(&identity)
                            && self.battles.encounters.len() >= 16)
                    {
                        v["ret"] = json!(self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?);
                    } else {
                        if !self.battles.encounters.contains_key(&identity) {
                            let mut bytes = [0; 4];
                            getrandom::fill(&mut bytes)
                                .map_err(|e| anyhow::anyhow!("Battle entropy failed: {e}"))?;
                            let seed =
                                (u32::from_le_bytes(bytes) % (i32::MAX as u32 - 1) + 1) as i32;
                            let uid = self.battles.next.max(1);
                            self.battles.next =
                                uid.checked_add(1).context("Battle session UID overflow")?;
                            self.battles
                                .encounters
                                .insert(identity.clone(), (uid, seed));
                            tracing::info!(
                                event = "BATTLE_REGISTERED",
                                battle_uid = uid,
                                field = identity.field,
                                play = identity.play
                            );
                        }
                        let (uid, seed) = self.battles.encounters[&identity];
                        v["ret"] = json!(0);
                        v["battle_uid"] = json!(uid);
                        v["random_seed"] = json!(seed);
                        v["blackboard_group"] = json!(0);
                    }
                }
                vec![self.r("SC_ENTER_BATTLE", v)?]
            }
            "CS_LEAVE_BATTLE" => {
                let identity = Identity::from(r);
                let uid = r["battle_uid"].as_u64().unwrap_or(0);
                let result = i(r, "battle_result");
                let valid =
                    self.phase == Phase::Entered
                        && self
                            .battles
                            .encounters
                            .get(&identity)
                            .is_some_and(|b| b.0 == uid)
                        && result
                            > i64::from(self.content.enum_value(
                                "EBattleResultType",
                                "ENM_BATTLE_RESULT_TYPE_INVALID",
                            )?)
                        && i32::try_from(result).ok().is_some_and(|n| {
                            self.catalog().enums["msg.EBattleResultType"]
                                .values()
                                .any(|v| *v == n)
                        });
                if valid {
                    self.battles.encounters.remove(&identity);
                    tracing::info!(
                        event = "BATTLE_LEFT",
                        battle_uid = uid,
                        result,
                        rewards_issued = false,
                        quest_advanced = false
                    );
                }
                vec![self.r("SC_LEAVE_BATTLE",json!({"ret":if valid{0}else{self.invalid()?},"battle_uid":uid,"battle_type":identity.kind,"battle_field_id":identity.field,"battle_result":result}))?]
            }
            "CS_GET_BATTLE_DATA_REQ" => {
                let key = i(r, "battle_key");
                let play = &r["play_data"];
                let ids = numbers(play, "attr_ids");
                let monsters = numbers(play, "monsters");
                let identity = json!({"type":i(play,"type"),"id":i(play,"id")});
                let valid = self.phase == Phase::Entered
                    && key > 0
                    && play.is_object()
                    && (1..=20).contains(&ids.len())
                    && ids.iter().all(|id| *id > 0)
                    && ids.iter().collect::<HashSet<_>>().len() == ids.len()
                    && monsters.len() <= 1024
                    && monsters.iter().all(|id| *id > 0)
                    && monsters.iter().collect::<HashSet<_>>().len() == monsters.len()
                    && self.battles.issued.get(&key).is_none_or(|(kind, id, _)| {
                        *kind == i(play, "type") && *id == i(play, "id")
                    });
                let definitions = rows(self.content.domain("battle_attributes"), "rows");
                let missing = ids
                    .iter()
                    .any(|id| !definitions.iter().any(|r| i(r, "AttributeID") == *id));
                let unavailable = missing
                    || !self.battles.issued.contains_key(&key) && self.battles.issued.len() >= 128;
                let mut v = json!({"battle_key":key,"result":if !valid{self.invalid()?}else if unavailable{self.catalog().code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")?}else{0},"play_data":identity});
                if valid && !unavailable {
                    let data = ids
                        .iter()
                        .map(|id| {
                            let row = definitions
                                .iter()
                                .find(|r| i(r, "AttributeID") == *id)
                                .context("Battle row disappeared")?;
                            let cipher = super::battle_codec::encrypt(
                                self.role()? as u64,
                                1,
                                u32::try_from(*id)?,
                                &super::battle_codec::encode_row(row)?,
                            )?;
                            Ok(json!({"result":0,"attr_id":id,"data":cipher}))
                        })
                        .collect::<Result<Vec<_>>>()?;
                    v["data"] = json!(data);
                    self.battles
                        .issued
                        .entry(key)
                        .or_insert_with(|| (i(play, "type"), i(play, "id"), HashSet::new()))
                        .2
                        .extend(ids);
                    tracing::info!(
                        event = "BATTLE_DATA_ISSUED",
                        battle_key = key,
                        role = self.role()?,
                        rows = data.len()
                    );
                }
                vec![self.r("SC_GET_BATTLE_DATA_RSP", v)?]
            }
            "CS_CLEAR_BATTLE_DATA_REQ" => {
                let keys = numbers(r, "battle_keys");
                let valid = keys.len() <= 128
                    && keys.iter().all(|k| *k > 0)
                    && keys.iter().collect::<HashSet<_>>().len() == keys.len();
                if valid {
                    if r["clear_all"] == true {
                        self.battles.issued.clear();
                    } else {
                        for key in keys {
                            self.battles.issued.remove(&key);
                        }
                    }
                }
                vec![self.r("SC_CLEAR_BATTLE_DATA_RSP",json!({"result":if valid{0}else{self.invalid()?},"remaining_count":self.battles.issued.len()}))?]
            }
            "CS_ALL_BATTLE_DATA_REQ" => {
                let mut entries: Vec<_> = self
                    .battles
                    .issued
                    .iter()
                    .map(|(key, (_, _, attrs))| {
                        let mut attrs: Vec<_> = attrs.iter().copied().collect();
                        attrs.sort_unstable();
                        json!({"battle_key":key,"attribute_ids":attrs})
                    })
                    .collect();
                entries.sort_by_key(|r| i(r, "battle_key"));
                vec![self.r(
                    "SC_ALL_BATTLE_DATA_RSP",
                    json!({"result":0,"entries":entries}),
                )?]
            }
            _ => return Ok(None),
        };
        Ok(Some(out))
    }
}
