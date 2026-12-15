use super::storage::{integer as i, rows};
use anyhow::{Context, Result, ensure};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashMap},
    path::Path,
};
pub struct OwnedAttributes {
    characters: HashMap<(i64, i64, i64), Vec<Value>>,
    equipment: HashMap<i64, Vec<Value>>,
    motives: HashMap<i64, Vec<Value>>,
    bounds: HashMap<i64, (i64, i64)>,
    enums: Value,
}
impl OwnedAttributes {
    pub(super) fn maximum_character(&self, character: i64, cap: i64) -> Option<(i64, i64)> {
        self.characters
            .keys()
            .filter(|(id, level, _)| *id == character && *level <= cap)
            .map(|(_, level, tier)| (*level, *tier))
            .max()
    }
    pub fn load(data: &Path) -> Result<Self> {
        let bytes = std::fs::read(data.join("content/owned_attributes.json"))?;
        ensure!(
            bytes.len() <= 8 * 1024 * 1024,
            "Owned attributes exceed bound"
        );
        let manifest: Value = serde_json::from_slice(&std::fs::read(
            data.join("content/owned_attributes_manifest.json"),
        )?)?;
        ensure!(
            hex::encode(Sha256::digest(&bytes))
                == manifest["owned_attributes_sha256"]
                    .as_str()
                    .context("Missing owned attribute hash")?,
            "Owned attributes hash differs"
        );
        let doc: Value = serde_json::from_slice(&bytes)?;
        ensure!(
            doc["client_sha256"] == crate::CLIENT_SHA256,
            "Owned attribute build differs"
        );
        let bounds = rows(&doc, "bounds")
            .iter()
            .map(|r| {
                (
                    i(r, "attrib_type"),
                    (
                        i(r, "minimum"),
                        r["maximum"].as_i64().unwrap_or(i64::from(i32::MAX)),
                    ),
                )
            })
            .collect();
        let characters = rows(&doc, "characters")
            .iter()
            .map(|r| {
                (
                    (i(r, "id"), i(r, "level"), i(r, "break_level")),
                    rows(r, "attributes").to_vec(),
                )
            })
            .collect();
        let equipment = rows(&doc, "equipment")
            .iter()
            .map(|r| (i(r, "id"), rows(r, "attributes").to_vec()))
            .collect();
        let motives = rows(&doc, "motives")
            .iter()
            .map(|r| (i(r, "id"), rows(r, "attributes").to_vec()))
            .collect();
        let out = Self {
            characters,
            equipment,
            motives,
            bounds,
            enums: doc["enums"].clone(),
        };
        ensure!(
            (1..=10_000).contains(&out.characters.len())
                && out.equipment.len() <= 10_000
                && out.motives.len() <= 1000,
            "Owned attribute profile count exceeds bound"
        );
        for profile in out
            .characters
            .values()
            .chain(out.equipment.values())
            .chain(out.motives.values())
        {
            out.validate(profile)?;
        }
        Ok(out)
    }
    pub(super) fn validate(&self, profile: &[Value]) -> Result<()> {
        ensure!(
            (1..=256).contains(&profile.len()),
            "Attribute profile is incomplete"
        );
        let mut seen = std::collections::HashSet::new();
        for row in profile {
            let id = i(row, "attrib_type");
            ensure!(
                seen.insert(id)
                    && self.bounds.contains_key(&id)
                    && row.as_object().is_some_and(|o| o.len() == 4
                        && ["attrib_type", "total_base", "total_add", "total_multi"]
                            .iter()
                            .all(|k| o
                                .get(*k)
                                .and_then(Value::as_i64)
                                .is_some_and(|n| i32::try_from(n).is_ok()))),
                "Attribute profile has invalid fields"
            );
        }
        Ok(())
    }
    pub fn build(
        &self,
        character_profile: (i64, i64, i64),
        equipment: &[i64],
        motive: i64,
        additional: &[Value],
        motive_attributes: Option<&[Value]>,
    ) -> Result<Vec<Value>> {
        ensure!(
            equipment.len() <= 32 && additional.len() <= 256,
            "Attribute sources exceed bound"
        );
        let base = self
            .characters
            .get(&character_profile)
            .context("Character attribute profile unavailable")?;
        let mut result: BTreeMap<i64, [i64; 3]> = BTreeMap::new();
        let mut add = |profile: &[Value]| -> Result<()> {
            for r in profile {
                let row = result.entry(i(r, "attrib_type")).or_insert([0; 3]);
                for (n, key) in ["total_base", "total_add", "total_multi"]
                    .iter()
                    .enumerate()
                {
                    row[n] = row[n]
                        .checked_add(i(r, key))
                        .context("Attribute sum overflow")?;
                }
            }
            Ok(())
        };
        add(base)?;
        for id in equipment {
            add(self
                .equipment
                .get(id)
                .context("Equipment attribute profile unavailable")?)?;
        }
        if motive != 0 {
            let base = self
                .motives
                .get(&motive)
                .context("Motive attribute profile unavailable")?;
            if let Some(profile) = motive_attributes {
                self.validate(profile)?;
                add(profile)?;
            } else {
                add(base)?;
            }
        }
        if !additional.is_empty() {
            self.validate(additional)?;
            add(additional)?;
        }
        for (current, maximum) in [
            (i(&self.enums, "HP"), i(&self.enums, "MAXHP")),
            (
                i(&self.enums, "PERMANENT_LIQUID"),
                i(&self.enums, "PERMANENT_LIQUID_MAX"),
            ),
        ] {
            if let Some(&[base, add, multi]) = result.get(&maximum) {
                let &(minimum, maximum) = self
                    .bounds
                    .get(&maximum)
                    .context("Attribute bound missing")?;
                // Exact signed 1e-4 wire arithmetic, matching decimal.Floor.
                let total = ((i128::from(base) + i128::from(add)) * 10000
                    + i128::from(base) * i128::from(multi))
                .div_euclid(10000);
                let total = total.clamp(i128::from(minimum), i128::from(maximum));
                result.insert(current, [i64::try_from(total)?, 0, 0]);
            }
        }
        result.into_iter().map(|(id,row)|{ensure!(i32::try_from(id).is_ok()&&row.iter().all(|n|i32::try_from(*n).is_ok()),"Combined attributes exceed wire range");Ok(json!({"attrib_type":id,"total_base":row[0],"total_add":row[1],"total_multi":row[2]}))}).collect()
    }
}
