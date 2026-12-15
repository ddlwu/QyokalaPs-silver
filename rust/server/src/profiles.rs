use crate::{
    accounts::{Account, TutorialMode},
    protocol::Catalog,
};
use anyhow::{Context, Result, ensure};
use rusqlite::{Transaction, params};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{fs, path::Path};

pub struct ProfileSeeds {
    policy: Value,
    pub(crate) tables: Value,
    pub(crate) collectibles: Value,
    pub(crate) graphics: Value,
    pub catalog: Catalog,
}
fn load(path: &Path) -> Result<Value> {
    Ok(serde_json::from_slice(&fs::read(path)?)?)
}
fn verified(data: &Path, name: &str, manifest: &str, key: &str) -> Result<Value> {
    let m = load(&data.join(manifest))?;
    ensure!(
        m["client_sha256"]
            .as_str()
            .is_some_and(|h| h.eq_ignore_ascii_case(crate::CLIENT_SHA256)),
        "Content build differs"
    );
    let b = fs::read(data.join(name))?;
    ensure!(b.len() <= 16 * 1024 * 1024, "Content exceeds bound");
    ensure!(
        hex::encode(Sha256::digest(&b))
            .eq_ignore_ascii_case(m[key].as_str().context("Missing content hash")?),
        "Content hash differs: {name}"
    );
    Ok(serde_json::from_slice(&b)?)
}
impl ProfileSeeds {
    pub fn load(data: &Path) -> Result<Self> {
        let content = data.join("content");
        let tables = verified(&content, "catalog.json", "manifest.json", "catalog_sha256")?;
        let collectibles = verified(
            &content,
            "collectibles.json",
            "collectibles_manifest.json",
            "collectibles_sha256",
        )?;
        let graphics = verified(
            &content,
            "graphic_guides.json",
            "graphic_guides_manifest.json",
            "graphic_guides_sha256",
        )?;
        let policy = load(&data.join("profile-defaults.json"))?;
        let build = load(&data.join("build_profile.json"))?;
        ensure!(
            policy["client_sha256"] == crate::CLIENT_SHA256
                && build["client_sha256"] == crate::CLIENT_SHA256,
            "Starting profile build differs"
        );
        let result = Self {
            policy,
            tables,
            collectibles,
            graphics,
            catalog: Catalog::load(&data.join("protocol"))?,
        };
        for mode in ["play", "skip"] {
            let spec = &result.policy[mode];
            let map = spec["map_id"].as_i64().context("Missing start map")?;
            ensure!(
                build["available_map_ids"]
                    .as_array()
                    .context("Missing map allowlist")?
                    .iter()
                    .any(|v| v.as_i64() == Some(map)),
                "Start map is not admitted by this build"
            );
            result.task(
                spec["task_type"].as_i64().context("Missing task type")?,
                spec["task_id"].as_i64().context("Missing initial task")?,
            )?;
            for id in spec["completed_tasks"]
                .as_array()
                .context("Missing completed tasks")?
            {
                result.task(1, id.as_i64().context("Invalid completed task")?)?;
            }
        }
        Ok(result)
    }
    pub fn map(&self, mode: TutorialMode) -> Result<i64> {
        self.policy[mode_name(mode)]["map_id"]
            .as_i64()
            .context("Invalid start map")
    }
    pub fn task(&self, kind: i64, id: i64) -> Result<&Value> {
        // The official task-type 1 tables supersede legacy debug quest rows.
        let names = if kind == 1 {
            vec!["p_taskslist_questmain", "p_taskslist"]
        } else {
            vec![
                "p_taskslist_poiquest",
                "p_taskslist_wanted",
                "p_taskslist_dailytask",
            ]
        };
        for name in names {
            if let Some(row) = self.tables[name].as_array().and_then(|a| {
                a.iter().find(|r| {
                    r["ID"].as_i64() == Some(id) && r["TaskType"].as_i64().unwrap_or(1) == kind
                })
            }) {
                return Ok(row);
            }
        }
        anyhow::bail!("Starting quest {kind}/{id} was not found")
    }
    pub fn seed(&self, tx: &Transaction<'_>, account: &Account) -> Result<()> {
        let role = account.role_id;
        let male = self.tables["p_characterconstconfig"]
            .as_array()
            .context("Missing character constants")?
            .iter()
            .find(|r| r["Key"] == "MaleMainCharacterID")
            .and_then(|r| r["Value"].as_i64())
            .context("Male protagonist is unknown")?;
        ensure!(
            self.tables["p_charactertable"]
                .as_array()
                .context("Missing character table")?
                .iter()
                .any(|r| r["ID"].as_i64() == Some(male)),
            "Protagonist does not exist in build"
        );
        tx.execute(
            "INSERT INTO qy_character(role,character,level) VALUES(?1,?2,1)",
            params![role, male],
        )?;
        let instance = tx.last_insert_rowid();
        let team=self.catalog.encode("msg.TeamData",&json!({"team_id":1,"name":"Qyokala","member_data":[{"member_slot_id":1,"inst_id":instance,"character_id":male}]}))?;
        tx.execute("INSERT INTO qy_team VALUES(?1,?2,1)", params![role, &team])?;
        tx.execute(
            "INSERT INTO qy_saved_team VALUES(?1,1,?2)",
            params![role, &team],
        )?;
        tx.execute("INSERT INTO qy_progression(role) VALUES(?1)", [role])?;
        let spec = &self.policy[mode_name(account.tutorial)];
        for id in spec["completed_tasks"].as_array().unwrap() {
            let id = id.as_i64().unwrap();
            let task = self.task(1, id)?;
            let step = task["steps"]
                .as_array()
                .and_then(|a| a.last())
                .and_then(Value::as_i64)
                .context("Missing final quest step")?;
            tx.execute(
                "INSERT INTO offline_quest VALUES(?1,1,?2,?3,1,1)",
                params![role, id, step],
            )?;
            if let Some(reward) = task["reward_id"].as_i64().filter(|n| *n > 0) {
                tx.execute(
                    "INSERT INTO qy_reward_receipt VALUES(?1,?2,?3,'granted',?4)",
                    params![
                        role,
                        format!("quest:1:{id}"),
                        reward,
                        "Local skip checkpoint; no quest reward imported or granted"
                    ],
                )?;
            }
        }
        let kind = spec["task_type"].as_i64().unwrap();
        let task_id = spec["task_id"].as_i64().unwrap();
        let task = self.task(kind, task_id)?;
        let first = task["steps"]
            .as_array()
            .and_then(|a| a.first())
            .and_then(Value::as_i64)
            .context("Initial step unavailable")?;
        tx.execute(
            "INSERT INTO offline_quest VALUES(?1,?2,?3,?4,?5,0)",
            params![
                role,
                kind,
                task_id,
                first,
                i64::from(task["ActiveState"].as_i64() == Some(1))
            ],
        )?;
        if account.tutorial == TutorialMode::Skip {
            for guide in self.collectibles["tables"]["p_guideplatformtable"]
                .as_array()
                .context("Guide catalog unavailable")?
            {
                let id = guide["ID"].as_i64().context("Invalid guide ID")?;
                tx.execute(
                    "INSERT INTO qy_guide_state VALUES(?1,?2,0,0,1)",
                    params![role, id],
                )?;
                for index in 1..=3 {
                    if guide[format!("EventType{index}")].as_i64().unwrap_or(0) > 0 {
                        tx.execute(
                            "INSERT INTO qy_guide_event VALUES(?1,?2,?3)",
                            params![role, id, index],
                        )?;
                    }
                }
            }
            for guide in self.graphics["guides"]
                .as_array()
                .context("Graphic guides unavailable")?
            {
                tx.execute(
                    "INSERT INTO qy_unlock VALUES(?1,'graphic_guide',?2)",
                    params![role, guide["ID"].as_i64().context("Invalid graphic guide")?],
                )?;
            }
        }
        // Neither profile receives /give-all rewards. This is a starter profile.
        Ok(())
    }
}
fn mode_name(mode: TutorialMode) -> &'static str {
    match mode {
        TutorialMode::Play => "play",
        TutorialMode::Skip => "skip",
    }
}
