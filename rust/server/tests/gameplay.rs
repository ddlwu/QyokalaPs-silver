use anyhow::Result;
use qyokala_server::{
    accounts::Accounts,
    game::{Game, content::Content},
    protocol::{Catalog, Envelope},
    transport::Application,
};
use serde_json::{Value, json};
use std::{collections::BTreeMap, path::PathBuf, sync::Arc};

struct Environment {
    _directory: tempfile::TempDir,
    accounts: Arc<Accounts>,
    content: Arc<Content>,
    capacity: Arc<tokio::sync::Semaphore>,
}
#[test]
fn economic_grants_are_atomic_account_scoped_and_gacha_commits_exact_costs() -> Result<()> {
    let env = Environment::new()?;
    let mut alice = env.game();
    let role = env.login(&mut alice, "economy", "skip")?;
    let mut bob = env.game();
    env.login(&mut bob, "separate", "skip")?;
    let wallet = env.content.table("economy", "p_moneytable")[0]["ItemID"]
        .as_i64()
        .unwrap();
    let reason = env
        .content
        .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REWARD")?;
    assert!(
        alice
            .grant_assets(&[(wallet, 3), (i64::from(u32::MAX), 1)], "rollback", reason)
            .is_err()
    );
    let db = rusqlite::Connection::open(
        env._directory
            .path()
            .join(format!("profiles/{}.sqlite3", role - 10000)),
    )?;
    let balances: i64 = db.query_row(
        "SELECT COALESCE(SUM(amount),0) FROM qy_wallet WHERE role=?1",
        [role],
        |r| r.get(0),
    )?;
    assert_eq!(balances, 0);
    let pool = &env.content.gacha.pools[&1001];
    let currency = pool.currencies[0];
    alice.grant_assets(&[(currency, 100)], "gacha-test", reason)?;
    let output = env.request(
        &mut alice,
        "CS_Do_Gacha_Req",
        json!({"pool_id":1001,"is_mult":false}),
    )?;
    assert_eq!(output.last().unwrap()["result"], 0);
    let (total,draws):(i64,i64)=db.query_row("SELECT total,(SELECT COUNT(*) FROM qy_gacha_draw WHERE role=?1) FROM qy_gacha_state WHERE role=?1 AND pool=1001",[role],|r|Ok((r.get(0)?,r.get(1)?)))?;
    assert_eq!((total, draws), (1, 1));
    let held: i64 = db.query_row(
        "SELECT count FROM offline_inventory WHERE role=?1 AND item=?2",
        rusqlite::params![role, currency],
        |r| r.get(0),
    )?;
    assert_eq!(held, 100 - pool.single_cost);
    let unpaid = env.request(&mut bob, "CS_Do_Gacha_Req", json!({"pool_id":1001}))?;
    assert_eq!(
        unpaid[0]["result"],
        env.catalog().code("ENM_TEXT_GACHA_COST_ERR")?
    );
    let counters = qyokala_server::game::gacha::Counters {
        total: 80,
        ssr: pool.ssr_pity - 1,
        sr: pool.sr_pity - 1,
        featured: 0,
    };
    let (reward, next) = qyokala_server::game::gacha::roll(pool, counters, |_| Ok(0))?;
    assert_eq!(reward.tier, "ssr");
    assert_eq!(next.ssr, 0);
    assert_eq!(next.sr, 0);
    assert_eq!(qyokala_server::game::gacha::day(0, 420), "19700101");
    assert_eq!(qyokala_server::game::gacha::day(86400, -60), "19700101");
    Ok(())
}
impl Environment {
    fn new() -> Result<Self> {
        let dir = tempfile::tempdir()?;
        let data = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../server");
        let accounts = Arc::new(Accounts::open(dir.path(), data.join("schema.sql"))?);
        let content = Arc::new(Content::load(&data, accounts.seeds.clone())?);
        Ok(Self {
            _directory: dir,
            accounts,
            content,
            capacity: Arc::new(tokio::sync::Semaphore::new(4)),
        })
    }
    fn game(&self) -> Game {
        Game::new(
            self.accounts.clone(),
            self.content.clone(),
            self.capacity.clone(),
        )
    }
    fn catalog(&self) -> &Catalog {
        &self.content.seeds.catalog
    }
    fn request(&self, game: &mut Game, name: &str, fields: Value) -> Result<Vec<Value>> {
        let id = self.catalog().ids[name];
        let request = Envelope {
            header: BTreeMap::from([(1, 1), (2, u64::from(id))]),
            body: self
                .catalog()
                .encode(self.catalog().command_type(id)?, &fields)?,
        };
        game.process(request, 123456789, 31214)?
            .iter()
            .map(|e| {
                self.catalog()
                    .decode(self.catalog().command_type(e.command()?)?, &e.body)
            })
            .collect()
    }
    fn login(&self, game: &mut Game, name: &str, mode: &str) -> Result<i64> {
        let r = self.request(
            game,
            "CS_ACCOUNT_LOGIN",
            json!({"userid":format!("QY1|{mode}|{name}"),"passwd":"test-password"}),
        )?;
        assert_eq!(r[0]["result"], 0);
        Ok(r[0]["brief_role"]["role_id"].as_i64().unwrap())
    }
}
#[test]
fn native_login_role_map_guides_and_position_remain_account_scoped() -> Result<()> {
    let env = Environment::new()?;
    let mut alice = env.game();
    let mut bob = env.game();
    assert!(
        env.request(&mut alice, "CS_ROOKIE_GUIDE_INFOS_REQ", json!({}))
            .is_err()
    );
    let alice_role = env.login(&mut alice, "alice", "skip")?;
    let bob_role = env.login(&mut bob, "bob", "play")?;
    assert_ne!(alice_role, bob_role);
    let wrong = env.request(&mut alice, "CS_ROLE_LOGIN", json!({"role_id":bob_role}))?;
    assert_ne!(wrong[0]["result"], 0);
    let role = env.request(&mut alice, "CS_ROLE_LOGIN", json!({"role_id":alice_role}))?;
    assert_eq!(role[0]["map_id"], 100001001001i64);
    assert_eq!(role[0]["login_id"], 123456789);
    let role = env.request(&mut bob, "CS_ROLE_LOGIN", json!({"role_id":bob_role}))?;
    assert_eq!(role[0]["map_id"], 205001001001i64);
    let guides = env.request(&mut alice, "CS_ROOKIE_GUIDE_INFOS_REQ", json!({}))?;
    assert_eq!(guides[0]["guide_infos"].as_array().unwrap().len(), 343);
    assert!(
        guides[0]["guide_infos"]
            .as_array()
            .unwrap()
            .iter()
            .all(|g| g["is_guide_complete"] == true)
    );
    let guides = env.request(&mut bob, "CS_ROOKIE_GUIDE_INFOS_REQ", json!({}))?;
    assert!(guides[0].get("guide_infos").is_none());
    let graphics = env.request(&mut alice, "CS_REQ_GUIDE_INFO", json!({}))?;
    assert_eq!(graphics[0]["guide_list"].as_array().unwrap().len(), 110);
    let enter = json!({"role_id":alice_role,"map_id":100001001001i64});
    let replies = env.request(&mut alice, "CS_ENTER_MAP", enter.clone())?;
    assert_eq!(replies.len(), 2);
    assert_eq!(replies[1]["result"], 0);
    let finished = env.request(&mut alice, "CS_FIN_ENTER_MAP", enter)?;
    assert_eq!(finished[0]["result"], 0);
    assert_eq!(finished[0]["role_info"]["base_info"]["role_id"], alice_role);
    assert_eq!(
        finished[0]["task_data"]["processing_tasks"][0]["task_id"],
        11002
    );
    let characters = env.request(&mut alice, "CS_REQ_CHARACTER_LIST", json!({}))?;
    let instance = characters[0]["list"][0]["inst_id"].as_i64().unwrap();
    let attributes = env.request(
        &mut alice,
        "CS_OUTSIDE_ATTRIB_QUERY",
        json!({"inst_id":[instance]}),
    )?;
    assert_eq!(attributes[0]["result"], 0);
    assert!(
        !attributes[0]["data"][0]["attrib_data"]
            .as_array()
            .unwrap()
            .is_empty()
    );
    env.request(
        &mut alice,
        "CS_LOCATION_SYNC",
        json!({"map_id":100001001001i64,"location":{"x":10,"y":20,"z":30}}),
    )?;
    assert!(
        env.request(
            &mut alice,
            "CS_LOCATION_SYNC",
            json!({"map_id":205001001001i64,"location":{"x":1,"y":1,"z":1}})
        )
        .is_err()
    );
    env.request(
        &mut alice,
        "CS_REQ_ROLE_LOGOUT",
        json!({"role_id":alice_role}),
    )?;
    drop(alice);
    let mut alice = env.game();
    assert_eq!(env.login(&mut alice, "ALICE", "play")?, alice_role);
    env.request(&mut alice, "CS_ROLE_LOGIN", json!({"role_id":alice_role}))?;
    let position = env.request(
        &mut alice,
        "CS_ENTER_MAP",
        json!({"role_id":alice_role,"map_id":100001001001i64}),
    )?;
    assert_eq!(
        position[0]["last_logout_location"],
        json!({"x":10,"y":20,"z":30})
    );
    Ok(())
}
#[test]
fn native_settings_persist_per_account_and_reject_duplicate_keys() -> Result<()> {
    let env = Environment::new()?;
    let mut a = env.game();
    let mut b = env.game();
    env.login(&mut a, "settings-a", "play")?;
    env.login(&mut b, "settings-b", "play")?;
    let update = json!({"version":1,"changes":[{"module_type":1,"sub_version":2,"settings":[{"key":9,"value":[1,2,3]}]}],"custom_settings":[{"key":7,"value":[4,5],"version":6}]});
    assert_eq!(
        env.request(&mut a, "CS_REQ_SET_SETTING", update)?[0]["result"],
        0
    );
    let state = env.request(&mut a, "CS_REQ_SETTING", json!({}))?;
    assert_eq!(state[0]["version"], 1);
    assert_eq!(
        state[0]["modules"][0]["settings"][0]["value"],
        json!([1, 2, 3])
    );
    let state = env.request(&mut b, "CS_REQ_SETTING", json!({}))?;
    assert_eq!(state[0]["version"], 0);
    assert!(state[0].get("modules").is_none());
    let invalid = env.request(
        &mut a,
        "CS_REQ_SET_SETTING",
        json!({"version":99,"changes":[{"module_type":1},{"module_type":1}]}),
    )?;
    assert_ne!(invalid[0]["result"], 0);
    assert_eq!(
        env.request(&mut a, "CS_REQ_SETTING", json!({}))?[0]["version"],
        1
    );
    Ok(())
}
#[test]
fn skipped_tutorial_acknowledges_the_actual_step_without_regressing_completion() -> Result<()> {
    let env = Environment::new()?;
    let mut game = env.game();
    env.login(&mut game, "tutorial", "skip")?;
    let (&guide, steps) = env
        .content
        .guide_steps
        .iter()
        .find(|(_, steps)| !steps.is_empty())
        .unwrap();
    let &step = steps.iter().next().unwrap();
    let r = env.request(
        &mut game,
        "CS_ROOKIE_GUIDE_STEP_START_REQ",
        json!({"guide_id":guide,"step_id":step}),
    )?;
    assert_eq!(r[0]["result"], 0);
    assert_eq!(r[0]["guide_info"]["step_id"], step);
    assert_eq!(r[0]["guide_info"]["is_guide_complete"], true);
    let r = env.request(
        &mut game,
        "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ",
        json!({"guide_id":guide}),
    )?;
    assert_eq!(r[0]["guide_info"]["step_id"], 0);
    assert_eq!(r[0]["guide_info"]["is_guide_complete"], true);
    let list = env.request(&mut game, "CS_REQ_TASK_LIST", json!({}))?;
    assert_eq!(
        list[0]["task_data"]["finished_tasks"]
            .as_array()
            .unwrap()
            .len(),
        3
    );
    let track = env.request(
        &mut game,
        "CS_TASK_TRACK_REQ",
        json!({"world_map_id":100,"task":{"task_type":1,"task_id":11002}}),
    )?;
    assert_eq!(track[0]["result"], 0);
    let tracked = env.request(&mut game, "CS_TASK_TRACK_DATA_REQ", json!({}))?;
    assert_eq!(tracked[0]["tracked"][0]["task"]["task_id"], 11002);
    Ok(())
}

#[test]
fn motive_progression_matches_reference_and_protects_locked_materials() -> Result<()> {
    let env = Environment::new()?;
    let fixture: Value = serde_json::from_slice(&std::fs::read(
        PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .join("../../tests/Fixtures/motive_progression_reference.json"),
    )?)?;
    for row in fixture["plans"].as_array().unwrap() {
        let plan = env.content.motive_plan(
            row["rare"].as_i64().unwrap(),
            1,
            0,
            0,
            row["total_exp"].as_i64().unwrap(),
        )?;
        assert_eq!(plan.level, row["level"].as_i64().unwrap());
        assert_eq!(plan.exp, row["exp"].as_i64().unwrap());
        assert_eq!(plan.money, row["money"].as_i64().unwrap());
    }
    let mut game = env.game();
    env.login(&mut game, "motive", "skip")?;
    let reason = env
        .content
        .enum_value("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REWARD")?;
    let template = env
        .content
        .table("economy", "p_motivetable")
        .iter()
        .find(|r| r["Rare"] == 3)
        .unwrap()["ID"]
        .as_i64()
        .unwrap();
    game.grant_assets(&[(template, 3)], "motive-test", reason)?;
    let list = env.request(&mut game, "CS_MOTIVE_QUERY", json!({}))?;
    let motives = list[0]["motive_elems"].as_array().unwrap();
    let target = motives[0]["motive_uniq_id"].as_i64().unwrap();
    let feed = motives[1]["motive_uniq_id"].as_i64().unwrap();
    let other = motives[2]["motive_uniq_id"].as_i64().unwrap();
    env.request(
        &mut game,
        "CS_MOTIVE_LOCK",
        json!({"motive_uniq_id":feed,"lock_state":true}),
    )?;
    let denied = env.request(
        &mut game,
        "CS_MOTIVE_REFINEUP",
        json!({"motive_uniq_id":target,"refine_motive_uniq_ids":[other,feed]}),
    )?;
    assert_eq!(
        denied[0]["result"],
        env.catalog().code("ENM_TEXT_MOTIVE_LOCKED")?
    );
    assert_eq!(
        env.request(&mut game, "CS_MOTIVE_QUERY", json!({}))?[0]["motive_elems"]
            .as_array()
            .unwrap()
            .len(),
        3
    );
    let refined = env.request(
        &mut game,
        "CS_MOTIVE_REFINEUP",
        json!({"motive_uniq_id":target,"refine_motive_uniq_ids":[other]}),
    )?;
    assert_eq!(refined[0]["result"], 0);
    assert_eq!(refined[0]["old_refine"], 1);
    assert_eq!(refined[0]["current_refine"], 2);
    let token = env.content.motive_constant("LevelUpItemID1")?;
    let currency_type = env.content.motive_constant("LevelUpCurrencyID")?;
    let currency = env
        .content
        .row("economy", "p_moneytable", currency_type)
        .unwrap()["ItemID"]
        .as_i64()
        .unwrap();
    game.grant_assets(&[(token, 1), (currency, 100000)], "motive-exp-test", reason)?;
    let amplified = env.request(
        &mut game,
        "CS_MOTIVE_LEVEUP",
        json!({"motive_uniq_id":target,"items":[{"item_id":token,"count":1}]}),
    )?;
    assert_eq!(amplified[0]["result"], 0);
    assert!(amplified[0]["new_level"].as_i64().unwrap() >= 1);
    Ok(())
}

#[test]
fn menu_queries_and_claims_use_owned_progress_and_clock_persists() -> Result<()> {
    let env = Environment::new()?;
    let mut game = env.game();
    let role = env.login(&mut game, "menus", "skip")?;
    let phase = env.request(&mut game, "CS_NEWBIE_GET_DATA_REQUEST", json!({}))?;
    assert_eq!(phase[0]["result"], 0);
    assert_eq!(
        phase[0]["newbies"].as_array().unwrap().len(),
        env.content.table("menus", "p_newbietable").len()
    );
    let achievements = env.request(&mut game, "CS_ACHIEVEMENT_QUERY", json!({}))?;
    assert_eq!(achievements[0]["result"], 0);
    assert_eq!(
        achievements[0]["data"]["achievement_list"]
            .as_array()
            .unwrap()
            .len(),
        env.content.table("menus", "p_achievementtable").len()
    );
    assert_eq!(
        env.request(&mut game, "CS_ACTIVITY_LIST_REQ", json!({}))?[0]["result"],
        0
    );
    assert_eq!(
        env.request(&mut game, "CS_REQ_ABYSS_INFO", json!({}))?[0]["result"],
        0
    );
    let id = env.content.table("events", "p_signinactivityrewardtable")[0]["ActivityID"]
        .as_i64()
        .unwrap();
    assert_eq!(
        env.request(
            &mut game,
            "CS_SIGNIN_ACTIVITY_DATA",
            json!({"activity_id":id})
        )?[0]["activity_data"]["signin_datas"][0]["is_signed_in"],
        true
    );
    let reward = env.request(
        &mut game,
        "CS_SIGNIN_ACTIVITY_REWARD",
        json!({"activity_id":id}),
    )?;
    assert_eq!(reward[0]["result"], 0);
    let repeated = env.request(
        &mut game,
        "CS_SIGNIN_ACTIVITY_REWARD",
        json!({"activity_id":id}),
    )?;
    assert_eq!(repeated[0]["result"], 0);
    assert!(repeated[0].get("reward_items").is_none());
    env.request(&mut game, "CS_ROLE_LOGIN", json!({"role_id":role}))?;
    let map = json!({"role_id":role,"map_id":100001001001i64});
    env.request(&mut game, "CS_ENTER_MAP", map.clone())?;
    env.request(&mut game, "CS_FIN_ENTER_MAP", map)?;
    let result = env.request(
        &mut game,
        "CS_GAMETIME_SETUP_REQ",
        json!({"slip_to_time":1439,"weather":1}),
    )?;
    assert_eq!(result[0]["result"], 0);
    let time = env.request(&mut game, "CS_GAMETIME_ALIGN_REQ", json!({}))?;
    assert_eq!(time[0]["cur_time"], 1439);
    assert_eq!(time[0]["cur_weather"], 1);
    let denied = env.request(
        &mut game,
        "CS_GAMETIME_SETUP_REQ",
        json!({"slip_to_time":3000}),
    )?;
    assert_ne!(denied[0]["result"], 0);
    assert_eq!(
        env.request(&mut game, "CS_GAMETIME_ALIGN_REQ", json!({}))?[0]["cur_time"],
        1439
    );
    Ok(())
}
