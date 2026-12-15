use super::economy::{RuleViolation, check};
use super::*;
use rusqlite::params;
impl Game {
    fn equipment_definition(&self, id: i64) -> Result<&Value> {
        self.content
            .row("economy", "p_mainequipmenttable", id)
            .or_else(|| self.content.row("economy", "p_subequipmenttable", id))
            .context("Equipment template missing")
    }
    fn equipment_slot(&self, id: i64) -> Result<i64> {
        if self
            .content
            .row("economy", "p_mainequipmenttable", id)
            .is_some()
        {
            let r = self
                .content
                .table("economy", "p_equipmentconstconfig")
                .iter()
                .find(|r| r["Key"] == "MainEquipmentSlot")
                .context("Equipment main slot missing")?;
            Ok(r["Value"]
                .as_i64()
                .or_else(|| r["Value"].as_str().and_then(|s| s.parse().ok()))
                .context("Invalid main slot value")?)
        } else {
            Ok(i(self.equipment_definition(id)?, "Slot"))
        }
    }
    pub(super) fn wear(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if !matches!(
            name,
            "CS_EQUIPMENT_WEAR" | "CS_EQUIPMENT_UNWEAR" | "CS_MOTIVE_EQUIP" | "CS_MOTIVE_UNEQUIP"
        ) {
            return Ok(None);
        }
        let equipment = name.starts_with("CS_EQUIPMENT_");
        let unequip = matches!(name, "CS_EQUIPMENT_UNWEAR" | "CS_MOTIVE_UNEQUIP");
        let table = if equipment {
            "qy_equipment"
        } else {
            "qy_motive"
        };
        let instance = i(r, if equipment { "owner_uid" } else { "inst_id" });
        let uid = i(r, if equipment { "uid" } else { "motive_uniq_id" });
        let response = name.replacen("CS_", "SC_", 1);
        let fields = json!({if equipment{"uid"}else{"motive_uniq_id"}:uid,if equipment{"owner_uid"}else{"inst_id"}:instance});
        let result = self.economic_tx(|| {
            let characters = self.characters()?;
            let c = characters
                .iter()
                .find(|c| i(c, "inst_id") == instance)
                .ok_or_else(|| RuleViolation("Equipment owner not owned".into()))?;
            let selected = query(
                self.db()?,
                &format!("SELECT uid,template,owner FROM {table} WHERE role=?1 AND uid=?2"),
                params![self.role()?, uid],
            )?;
            check(
                instance > 0 && !selected.is_empty(),
                "Equipment instance not owned",
            )?;
            let selected = &selected[0];
            let previous = i(selected, "owner");
            check(
                !unequip || previous == instance,
                "Equipment is not worn by selected character",
            )?;
            if !equipment {
                let definition = self
                    .content
                    .row("economy", "p_motivetable", i(selected, "template"))
                    .context("Motive definition missing")?;
                let character = self
                    .content
                    .row("catalog", "p_charactertable", i(c, "character_id"))
                    .context("Character definition missing")?;
                check(
                    i(definition, "Identity") == i(character, "Identity_Type"),
                    "Motive identity is incompatible",
                )?;
            }
            if equipment && !unequip {
                check(
                    i(c, "level")
                        >= i(
                            self.equipment_definition(i(selected, "template"))?,
                            "EquipmentLevel",
                        ),
                    "Equipment level exceeds owner level",
                )?;
            }
            let mut v = fields.clone();
            v["result"] = json!(0);
            if !unequip && previous == instance {
                return Ok(vec![self.r(&response, v)?]);
            }
            let mut displaced = 0;
            if !unequip {
                for other in query(
                    self.db()?,
                    &format!(
                        "SELECT uid,template FROM {table} WHERE role=?1 AND owner=?2 AND uid<>?3"
                    ),
                    params![self.role()?, instance, uid],
                )? {
                    if equipment
                        && self.equipment_slot(i(&other, "template"))?
                            != self.equipment_slot(i(selected, "template"))?
                    {
                        continue;
                    }
                    displaced = i(&other, "uid");
                    if previous != 0 && equipment {
                        let old = characters
                            .iter()
                            .find(|c| i(c, "inst_id") == previous)
                            .context("Previous equipment owner missing")?;
                        check(
                            i(old, "level")
                                >= i(
                                    self.equipment_definition(i(&other, "template"))?,
                                    "EquipmentLevel",
                                ),
                            "Displaced equipment exceeds previous owner level",
                        )?;
                    }
                    self.db()?.execute(
                        &format!("UPDATE {table} SET owner=?1 WHERE role=?2 AND uid=?3"),
                        params![previous, self.role()?, displaced],
                    )?;
                    break;
                }
            }
            self.db()?.execute(
                &format!("UPDATE {table} SET owner=?1 WHERE role=?2 AND uid=?3"),
                params![if unequip { 0 } else { instance }, self.role()?, uid],
            )?;
            if equipment && !unequip {
                v["other_uid"] = json!(displaced);
                v["other_owner_uid"] = json!(previous);
            }
            let mut out = vec![self.r(&response, v)?];
            out.extend(self.character_changes(&[instance, previous])?);
            Ok(out)
        });
        Ok(Some(self.economic_result(result, &response, fields)?))
    }
    pub(super) fn motive_skin(&self, name: &str, r: &Value) -> Result<Option<Vec<Envelope>>> {
        if name != "CS_MOTIVE_CHANGE_SKIN_REQ" {
            return Ok(None);
        }
        let uid = i(r, "motive_uniq_id");
        let skin = i(r, "skin_id");
        let result = self.economic_tx(|| {
            let rows = query(
                self.db()?,
                "SELECT template,data FROM qy_motive WHERE role=?1 AND uid=?2",
                params![self.role()?, uid],
            )?;
            check(!rows.is_empty(), "Motive not owned")?;
            let row = &rows[0];
            let mut data = self
                .catalog()
                .decode("msg.CmdMotiveData", &blob(&row["data"])?)?;
            if skin != 0 {
                let definition = rows_of_skin(&self.content, skin)
                    .ok_or_else(|| RuleViolation("Motive skin unavailable".into()))?;
                check(
                    i(definition, "MotiveID") == i(row, "template"),
                    "Motive skin differs from template",
                )?;
                let motive = self
                    .content
                    .row("economy", "p_motivetable", i(row, "template"))
                    .context("Motive template missing")?;
                check(
                    if skin == i(motive, "BreakSkinID") {
                        i(&data, "break_level")
                            >= self.content.motive_constant("SkinRewardBreakLevel")?
                    } else {
                        self.has_unlock("motive_skin", skin)?
                    },
                    "Motive skin not unlocked",
                )?;
            }
            data["skin_id"] = json!(skin);
            self.db()?.execute(
                "UPDATE qy_motive SET data=?1 WHERE role=?2 AND uid=?3",
                params![
                    self.catalog().encode("msg.CmdMotiveData", &data)?,
                    self.role()?,
                    uid
                ],
            )?;
            Ok(vec![self.r(
                "SC_MOTIVE_CHANGE_SKIN_RSP",
                json!({"result":0,"motive_uniq_id":uid,"skin_id":skin}),
            )?])
        });
        Ok(Some(self.economic_result(
            result,
            "SC_MOTIVE_CHANGE_SKIN_RSP",
            json!({"motive_uniq_id":uid,"skin_id":skin}),
        )?))
    }
}
fn rows_of_skin(content: &Content, skin: i64) -> Option<&Value> {
    rows(&content.systems["tables"], "p_motiveskintable")
        .iter()
        .find(|r| i(r, "ID") == skin)
}
