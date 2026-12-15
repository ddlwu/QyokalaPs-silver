use super::*;
use crate::{accounts::TutorialMode, transport::Application};
use rusqlite::params;
struct TestGame {
    game: Game,
    _state: tempfile::TempDir,
}
#[test]
fn administration_caps_unlocks_and_menu_changes_preserve_story_and_are_repeatable() -> Result<()> {
    let mut env = TestGame::new()?;
    let before = env.game.task_data()?;
    env.reply(
        "CS_NEWBIE_GET_DATA_REQUEST",
        json!({}),
        "SC_NEWBIE_GET_DATA_RESPONSE",
    )?;
    env.reply("CS_ACHIEVEMENT_QUERY", json!({}), "SC_ACHIEVEMENT_QUERY")?;
    let revision = env.game.db()?.total_changes();
    env.game.admin_command("/give all characters")?;
    for command in [
        "/level max",
        "/character max",
        "/talent max",
        "/constellation max",
    ] {
        let result = env.game.admin_command(command)?;
        assert!(result.0.starts_with("Local admin:"));
    }
    assert!(!env.game.menu_updates(revision, &[])?.is_empty());
    let no_change = env.game.db()?.total_changes();
    assert!(env.game.menu_updates(no_change, &[])?.is_empty());
    for command in [
        "/level max",
        "/character max",
        "/talent max",
        "/constellation max",
    ] {
        assert!(env.game.admin_command(command)?.1.is_empty(), "{command}");
    }
    env.game.admin_command("/unlock all")?;
    let role = env.game.role()?;
    let savepoints: i64 = env.game.db()?.query_row(
        "SELECT COUNT(*) FROM qy_savepoint WHERE role=?1",
        [role],
        |r| r.get(0),
    )?;
    let expected = rows(
        &env.game.content.systems["tables"],
        "p_functionalnpctable_main",
    )
    .iter()
    .filter(|r| {
        i(r, "Type")
            == i(
                &env.game.content.systems["enums"]["FunctionalNPCType"],
                "SavePoint",
            )
    })
    .count();
    assert!(expected > 0);
    assert_eq!(savepoints, expected as i64);
    assert_eq!(env.game.task_data()?, before);
    let cases = env.game.cases("CS_CASE_DATA", &json!({}))?.unwrap();
    let case_type = env.game.catalog().command_type(cases[0].command()?)?;
    let data = env.game.catalog().decode(case_type, &cases[0].body)?;
    assert_eq!(
        rows(&data, "processing_case").len(),
        env.game
            .content
            .table("case_mechanics", "p_casetable")
            .len()
    );
    let count = env.game.db()?.total_changes();
    env.game.admin_command("/unlock all")?;
    assert_eq!(env.game.db()?.total_changes(), count);
    assert_eq!(env.game.task_data()?, before);
    Ok(())
}
#[test]
fn delayed_position_packets_during_map_loading_do_not_persist_or_disconnect() -> Result<()> {
    let mut env = TestGame::new()?;
    env.game.phase = Phase::MapReady;
    let before = query(env.game.db()?, "SELECT * FROM offline_position", [])?;
    assert!(
        env.call(
            "CS_LOCATION_SYNC",
            json!({"map_id":205001001001i64,"location":{"x":100,"y":200,"z":300}})
        )?
        .is_empty()
    );
    assert_eq!(
        query(env.game.db()?, "SELECT * FROM offline_position", [])?,
        before
    );
    assert_eq!(env.game.phase, Phase::MapReady);
    Ok(())
}
#[test]
fn interrupted_encounter_replays_only_its_authored_checkpoint_interval() -> Result<()> {
    let env = TestGame::new()?;
    let role = env.game.role()?;
    env.game.db()?.execute("DELETE FROM offline_quest", [])?;
    env.game.quest_begin(1, 10001)?;
    env.game.db()?.execute(
        "UPDATE offline_quest SET step=1000186 WHERE role=?1 AND type=1 AND task=10001",
        [role],
    )?;
    for action in [100017000i64, 100017700, 100017601, 100018000, 100018300] {
        env.game.db()?.execute(
            "INSERT INTO offline_quest_action VALUES(?1,1,10001,?2,1)",
            params![role, action],
        )?;
    }
    assert_eq!(env.game.recover_interrupted_battles()?, 1);
    assert_eq!(
        env.game.quest(1, 10001)?.unwrap().0["current_step"]["step_id"],
        1000177
    );
    assert_eq!(
        query(
            env.game.db()?,
            "SELECT action FROM offline_quest_action WHERE role=?1",
            [role]
        )?
        .iter()
        .map(|r| i(r, "action"))
        .collect::<Vec<_>>(),
        vec![100017000]
    );
    assert_eq!(env.game.recover_interrupted_battles()?, 0);
    Ok(())
}
impl TestGame {
    fn reply(&mut self, name: &str, fields: Value, response: &str) -> Result<Value> {
        let request = self.game.catalog().reply(name, &fields)?;
        let replies = self.game.process(request, 123456789, 31214)?;
        let id = self.game.catalog().ids[response];
        let e = replies
            .iter()
            .find(|e| e.command().ok() == Some(id))
            .context("Expected native reply missing")?;
        self.game
            .catalog()
            .decode(self.game.catalog().command_type(id)?, &e.body)
    }
    fn new() -> Result<Self> {
        let state = tempfile::tempdir()?;
        let data = std::path::PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../server");
        let accounts = Arc::new(Accounts::open(state.path(), data.join("schema.sql"))?);
        let content = Arc::new(Content::load(&data, accounts.seeds.clone())?);
        let login = accounts.login("native-tests", "test-password", TutorialMode::Skip)?;
        let mut game = Game::new(
            accounts.clone(),
            content,
            Arc::new(tokio::sync::Semaphore::new(4)),
        );
        game.db = Some(accounts.profile(&login.account)?);
        game.account = Some(login.account);
        game.map = 100001001001;
        game.phase = Phase::Entered;
        game.initialize_economy()?;
        Ok(Self {
            game,
            _state: state,
        })
    }
    fn call(&mut self, name: &str, fields: Value) -> Result<Vec<Value>> {
        let request = self.game.catalog().reply(name, &fields)?;
        let replies = self.game.process(request, 123456789, 31214)?;
        replies
            .iter()
            .map(|e| {
                self.game
                    .catalog()
                    .decode(self.game.catalog().command_type(e.command()?)?, &e.body)
            })
            .collect()
    }
}

#[test]
fn combat_registration_encrypted_rows_and_logout_cleanup_follow_native_identity() -> Result<()> {
    let mut env = TestGame::new()?;
    let field = i(
        &env.game
            .content
            .table("catalog", "c_battlefieldsystemtable")[0],
        "ID",
    );
    let invalid = env
        .game
        .content
        .enum_value("EBattleType", "ENM_BATTLE_TYPE_INVALID")?;
    let max = env
        .game
        .content
        .enum_value("EBattleType", "ENM_BATTLE_TYPE_MAX")?;
    let kind = *env.game.catalog().enums["msg.EBattleType"]
        .values()
        .filter(|v| **v > invalid && **v < max)
        .min()
        .unwrap();
    let source = env
        .game
        .content
        .enum_value("EnmMonsterFromType", "EMONSTER_FROM_INVALID")?;
    let request = json!({"battle_type":kind,"battle_field_id":field,"battle_inst_id":0,"monster_from_type":source,"battle_play_id":1});
    let first = env.reply("CS_ENTER_BATTLE", request.clone(), "SC_ENTER_BATTLE")?;
    assert_eq!(first["ret"], 0);
    let uid = first["battle_uid"].as_u64().unwrap();
    let repeated = env.reply("CS_ENTER_BATTLE", request, "SC_ENTER_BATTLE")?;
    assert_eq!(first, repeated);
    let data = env.reply(
        "CS_GET_BATTLE_DATA_REQ",
        json!({"battle_key":1,"play_data":{"type":1,"id":2,"attr_ids":[15]}}),
        "SC_GET_BATTLE_DATA_RSP",
    )?;
    assert_eq!(data["result"], 0);
    let cipher = blob(&data["data"][0]["data"])?;
    let plaintext = super::battle_codec::decrypt(env.game.role()? as u64, 1, 15, &cipher)?;
    let row = super::battle_codec::decode_row(&plaintext)?;
    assert_eq!(row["AttributeID"], 15);
    assert_eq!(row["MAXHP"], 7000);
    assert_ne!(
        env.reply(
            "CS_GET_BATTLE_DATA_REQ",
            json!({"battle_key":1,"play_data":{"type":1,"id":3,"attr_ids":[15]}}),
            "SC_GET_BATTLE_DATA_RSP"
        )?["result"],
        0
    );
    let result = env
        .game
        .content
        .enum_value("EBattleResultType", "ENM_BATTLE_RESULT_TYPE_FORCE_FAIL")?;
    let mut leave = json!({"battle_uid":uid,"battle_type":kind,"battle_field_id":field,"battle_inst_id":0,"monster_from_type":source,"battle_play_id":2,"battle_result":result});
    assert_ne!(
        env.reply("CS_LEAVE_BATTLE", leave.clone(), "SC_LEAVE_BATTLE")?["ret"],
        0
    );
    leave["battle_play_id"] = json!(1);
    assert_eq!(
        env.reply("CS_LEAVE_BATTLE", leave.clone(), "SC_LEAVE_BATTLE")?["ret"],
        0
    );
    assert_ne!(
        env.reply("CS_LEAVE_BATTLE", leave, "SC_LEAVE_BATTLE")?["ret"],
        0
    );
    let role = env.game.role()?;
    assert_eq!(
        env.call("CS_REQ_ROLE_LOGOUT", json!({"role_id":role}))?[0]["result"],
        0
    );
    assert!(
        env.reply(
            "CS_ALL_BATTLE_DATA_REQ",
            json!({}),
            "SC_ALL_BATTLE_DATA_RSP"
        )?
        .get("entries")
        .is_none()
    );
    Ok(())
}

#[test]
fn temporary_story_team_uses_verified_profiles_and_preserves_owned_characters() -> Result<()> {
    let mut env = TestGame::new()?;
    let role = env.game.role()?;
    env.game.db()?.execute("DELETE FROM offline_quest", [])?;
    env.game.quest_begin(1, 10001)?;
    env.game.map = 205001001001;
    env.game.db()?.execute(
        "UPDATE offline_quest SET step=1000186,activated=1 WHERE role=?1 AND type=1 AND task=10001",
        [role],
    )?;
    let kind = env
        .game
        .content
        .enum_value("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_WORLD")?;
    let source = json!({"src":100010135u64,"src_ext":1});
    let request = json!({"team_type":kind,"team_src":source});
    let reply = env.reply(
        "CS_SET_TMP_TEAM_REQ",
        request.clone(),
        "SC_SET_TMP_TEAM_RSP",
    )?;
    assert_eq!(reply["result"], 0);
    let members = &reply["cur_team"]["team_data"]["member_data"];
    assert_eq!(members.as_array().unwrap().len(), 2);
    assert_eq!(members[0]["character_id"], 1002);
    assert_eq!(members[1]["character_id"], 1001);
    let repeated = env.reply("CS_SET_TMP_TEAM_REQ", request, "SC_SET_TMP_TEAM_RSP")?;
    assert_eq!(repeated["cur_team"]["team_data"]["member_data"], *members);
    let ids = members
        .as_array()
        .unwrap()
        .iter()
        .map(|m| i(m, "inst_id"))
        .collect::<Vec<_>>();
    let attributes = env.reply(
        "CS_OUTSIDE_ATTRIB_QUERY",
        json!({"inst_id":ids}),
        "SC_OUTSIDE_ATTRIB_QUERY",
    )?;
    assert_eq!(attributes["result"], 0);
    assert_eq!(attributes["data"].as_array().unwrap().len(), 2);
    assert_eq!(
        env.reply(
            "CS_CHARACTER_SWITCH_MEMBER",
            json!({"member_slot":2}),
            "SC_CHARACTER_SWITCH_MEMBER"
        )?["result"],
        0
    );
    assert_eq!(
        env.reply(
            "CS_CHARACTER_CUR_TEAM_REQ",
            json!({}),
            "SC_CHARACTER_CUR_TEAM_RSP"
        )?["cur_team"]["using_member_slot"],
        2
    );
    assert_ne!(
        env.reply(
            "CS_CHARACTER_SWITCH_TEAM",
            json!({"team_id":1}),
            "SC_CHARACTER_SWITCH_TEAM"
        )?["result"],
        0
    );
    assert_eq!(
        env.reply("CS_SET_TMP_TEAM_REQ", json!({}), "SC_SET_TMP_TEAM_RSP")?["result"],
        0
    );
    assert_eq!(env.game.characters()?.len(), 1);
    assert!(env.game.temporary.characters.is_empty());
    Ok(())
}

#[test]
fn authored_map_arrival_commits_only_after_confirmation_and_retires_temporary_team() -> Result<()> {
    let mut env = TestGame::new()?;
    let role = env.game.role()?;
    env.game.db()?.execute("DELETE FROM offline_quest", [])?;
    env.game.quest_begin(1, 10001)?;
    env.game.map = 205001001001;
    env.game
        .db()?
        .execute("UPDATE qy_player SET map=205001001001 WHERE id=?1", [role])?;
    env.game.db()?.execute(
        "UPDATE offline_quest SET step=1000195,activated=1 WHERE role=?1 AND type=1 AND task=10001",
        [role],
    )?;
    for action in [100018600i64, 100019500, 100019501, 100019502, 100019503] {
        env.game.db()?.execute(
            "INSERT INTO offline_quest_action VALUES(?1,1,10001,?2,1)",
            params![role, action],
        )?;
    }
    let target = 211001001001i64;
    let map = json!({"role_id":role,"map_id":target});
    let rejected = env.reply("CS_FIN_ENTER_MAP", map.clone(), "SC_FIN_ENTER_MAP")?;
    assert_ne!(rejected["result"], 0);
    let pending = env.reply(
        "CS_TASK_ACTION_UPDATE",
        json!({"task_type":1,"action_id":100019504i64,"progress":1}),
        "SC_TASK_ACTION_UPDATE",
    )?;
    assert_eq!(pending["progress"], 0);
    assert!(!env.game.quest(1, 10001)?.unwrap().1);
    assert_eq!(
        env.reply("CS_ENTER_MAP", map.clone(), "SC_ENTER_MAP")?["result"],
        0
    );
    let saved: i64 =
        env.game
            .db()?
            .query_row("SELECT map FROM qy_player WHERE id=?1", [role], |r| {
                r.get(0)
            })?;
    assert_eq!(saved, 205001001001);
    assert!(!env.game.quest(1, 10001)?.unwrap().1);
    let finished = env.reply("CS_FIN_ENTER_MAP", map, "SC_FIN_ENTER_MAP")?;
    assert_eq!(finished["result"], 0);
    assert!(env.game.quest(1, 10001)?.unwrap().1);
    assert_eq!(
        env.game.quest(1, 11001)?.unwrap().0["current_step"]["step_id"],
        1100140
    );
    assert!(
        finished["task_data"]["finished_tasks"]
            .as_array()
            .unwrap()
            .iter()
            .any(|q| q["task_id"] == 10001)
    );
    assert_eq!(
        env.game
            .db()?
            .query_row("SELECT map FROM qy_player WHERE id=?1", [role], |r| r
                .get::<_, i64>(0))?,
        target
    );
    Ok(())
}

#[test]
fn early_parallel_exit_restores_immutable_position_and_rejects_stale_coordinates() -> Result<()> {
    let mut env = TestGame::new()?;
    let role = env.game.role()?;
    let city = 100001001001i64;
    let mind = 212001001001i64;
    env.game.db()?.execute("UPDATE offline_quest SET step=11002008,activated=1 WHERE role=?1 AND type=1 AND task=11002",[role])?;
    let source = json!({"x":154767,"y":39095,"z":32214});
    env.call("CS_LOCATION_SYNC", json!({"map_id":city,"location":source}))?;
    let no_use = env
        .game
        .content
        .enum_value("EnmReturnPos", "ENM_RETURN_POS_NO_USE")?;
    assert_eq!(
        env.reply(
            "CS_ENTER_MAP",
            json!({"role_id":role,"map_id":mind,"next_return_pos":no_use}),
            "SC_ENTER_MAP"
        )?["result"],
        0
    );
    assert_eq!(
        env.reply(
            "CS_FIN_ENTER_MAP",
            json!({"role_id":role,"map_id":mind}),
            "SC_FIN_ENTER_MAP"
        )?["result"],
        0
    );
    env.game.quest_begin(1, 91001)?;
    env.game.db()?.execute("UPDATE offline_quest SET step=91001006,activated=1 WHERE role=?1 AND type=1 AND task=91001",[role])?;
    env.game.db()?.execute(
        "UPDATE offline_position SET x=100,y=200,z=300 WHERE role=?1 AND map=?2",
        params![role, city],
    )?;
    let back = env.reply(
        "CS_ENTER_MAP",
        json!({"role_id":role,"map_id":city}),
        "SC_MAP_READY_NTF",
    )?;
    assert_eq!(back["last_logout_location"]["x"], 154767);
    let finished = env.reply(
        "CS_FIN_ENTER_MAP",
        json!({"role_id":role,"map_id":city}),
        "SC_FIN_ENTER_MAP",
    )?;
    assert_eq!(finished["last_logout_location"]["x"], 154767);
    env.call(
        "CS_LOCATION_SYNC",
        json!({"map_id":city,"location":{"x":100,"y":200,"z":300}}),
    )?;
    assert!(
        !env.game
            .feature_bytes(&format!("parallel_return_{role}"))?
            .is_empty()
    );
    env.call(
        "CS_LOCATION_SYNC",
        json!({"map_id":100001001002i64,"location":source}),
    )?;
    assert!(
        env.game
            .feature_bytes(&format!("parallel_return_{role}"))?
            .is_empty()
    );
    assert_eq!(
        env.reply(
            "CS_ENTER_MAP",
            json!({"role_id":role,"map_id":mind}),
            "SC_ENTER_MAP"
        )?["result"],
        0
    );
    Ok(())
}
#[test]
fn case_ownership_clues_and_failed_compound_effect_are_durable() -> Result<()> {
    let mut env = TestGame::new()?;
    let game = &env.game;
    assert!(game.case_unlock(1002)?.len() == 1);
    assert!(game.case_grant_clue(1002201)?.len() == 1);
    assert!(game.case_has_clue(1002201)?);
    assert!(game.case_grant_clue(1002201)?.is_empty());
    assert!(game.case_unlock(1002)?.is_empty());
    let before = query(game.db()?, "SELECT * FROM qy_case ORDER BY id", [])?;
    let failed: Result<()> = game.economic_tx(|| {
        game.case_unlock(4003)?;
        game.case_grant_clue(i64::MAX)?;
        Ok(())
    });
    assert!(failed.is_err());
    assert_eq!(
        before,
        query(game.db()?, "SELECT * FROM qy_case ORDER BY id", [])?
    );
    let data = env.call("CS_CASE_DATA", json!({}))?;
    assert_eq!(data[0]["processing_case"].as_array().unwrap().len(), 1);
    assert_eq!(
        data[0]["processing_case"][0]["clue_status"][0]["clue_id"],
        1002201
    );
    let invalid = env.call(
        "CS_CASE_CLUE_PUT",
        json!({"clues":[{"clue_id":1002201,"node_id":u32::MAX}]}),
    )?;
    assert_ne!(invalid[0]["result"], 0);
    assert_eq!(
        before,
        query(env.game.db()?, "SELECT * FROM qy_case ORDER BY id", [])?
    );
    env.game.case_hide(1002)?;
    let hidden = env.call("CS_CASE_DATA", json!({}))?;
    assert!(hidden[0].get("processing_case").is_none());
    env.game.case_unlock(1002)?;
    assert!(env.game.case_has_clue(1002201)?);
    Ok(())
}

#[test]
fn native_bot_bulk_grant_is_idempotent_and_all_new_menu_queries_encode() -> Result<()> {
    let mut env = TestGame::new()?;
    let request = json!({"peer_role_id":1,"msg_type":1,"content":"/give all"});
    let replies = env.call("CS_CHAT_SEND_MSG", request.clone())?;
    assert_eq!(replies[0]["result"], 0);
    let text = replies.last().unwrap()["msg"]["content"].as_str().unwrap();
    assert!(text.contains("item IDs updated"), "{text}");
    let before = env
        .game
        .db()?
        .query_row("SELECT COUNT(*) FROM qy_asset_audit", [], |r| {
            r.get::<_, i64>(0)
        })?;
    let repeated = env.call("CS_CHAT_SEND_MSG", request)?;
    let text = repeated.last().unwrap()["msg"]["content"].as_str().unwrap();
    assert!(text.contains("0 item IDs updated"), "{text}");
    assert_eq!(
        before,
        env.game
            .db()?
            .query_row("SELECT COUNT(*) FROM qy_asset_audit", [], |r| r
                .get::<_, i64>(0))?
    );
    for name in [
        "CS_PROFILE_FULL_DATA_REQ",
        "CS_VEHICLE_DATA_REQ",
        "CS_VEHICLE_HORSE_PARAM_REQ",
        "CS_FURNITURE_GET_INVENTORY_REQ",
        "CS_SILVER_CREATURE_REQ",
        "CS_TALENT_QUERY",
        "CS_CONSTELLATION_QUERY_REQ",
        "CS_WORLD_SKILL_TREE_DATA_REQ",
        "CS_CHARACTER_TEAMS",
        "CS_CHARACTER_CUR_TEAM_REQ",
        "CS_COMPOSE_GET_RECIPES",
        "CS_REQ_GUIDE_INFO",
        "CS_REQ_AFFINITY_INFO",
        "CS_ITEM_BAG_GET_LIST",
        "CS_EQUIPMENT_DATA",
        "CS_MOTIVE_QUERY",
    ] {
        let response = env.call(name, json!({}))?;
        assert_eq!(response[0]["result"], 0, "{name}");
    }
    let owned = env.game.characters()?;
    assert!(owned.len() > 1);
    let uid = i(&owned[0], "inst_id");
    assert_eq!(
        env.call("CS_OUTSIDE_ATTRIB_QUERY", json!({"inst_id":[uid]}))?[0]["result"],
        0
    );
    let types = env
        .game
        .content
        .table("menus", "c_newstoretable")
        .iter()
        .map(|r| i(r, "ChargeType"))
        .collect::<HashSet<_>>();
    for kind in types {
        assert_eq!(
            env.call("CS_STORE_GOODS_LIST_REQ", json!({"charge_type":kind}))?[0]["result"],
            0
        );
    }
    assert_eq!(
        env.call(
            "CS_CHARACTER_UPDATE_TEAM_NAME",
            json!({"team_id":1,"name":"Test Team"})
        )?[0]["result"],
        0
    );
    let no_points = env.game.content.table("menus", "p_worldskilltreenodetable")[0].clone();
    let _ = env.call(
        "CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ",
        json!({"node_id":i(&no_points,"ID"),"tree_type":i(&no_points,"TreeType")}),
    )?;
    assert_eq!(
        query(env.game.db()?, "PRAGMA foreign_key_check", [])?.len(),
        0
    );
    Ok(())
}
#[test]
fn authored_letters_require_read_and_matching_reply_before_quest_progress() -> Result<()> {
    let mut env = TestGame::new()?;
    env.game.db()?.execute("DELETE FROM offline_quest", [])?;
    assert_ne!(
        env.call("CS_LETTER_READ_REQ", json!({"letter_id":31150009}))?[0]["result"],
        0
    );
    env.game.quest_begin(1, 111001)?;
    let delivered = env.game.deliver_letters()?;
    assert!(
        delivered
            .iter()
            .any(|e| e.command().ok() == env.game.catalog().ids.get("SC_LETTER_RECV_NTF").copied())
    );
    assert!(env.game.deliver_letters()?.is_empty());
    assert_ne!(
        env.call(
            "CS_LETTER_REPLY_REQ",
            json!({"letter_id":31150009,"option_id":46001})
        )?[0]["result"],
        0
    );
    assert_eq!(
        env.call("CS_LETTER_READ_REQ", json!({"letter_id":31150009}))?[0]["result"],
        0
    );
    assert!(!env.game.letter_condition(31150009, Some(0))?);
    assert_ne!(
        env.call(
            "CS_LETTER_REPLY_REQ",
            json!({"letter_id":31150009,"option_id":6001})
        )?[0]["result"],
        0
    );
    let request = json!({"letter_id":31150009,"option_id":46001});
    assert_eq!(
        env.call("CS_LETTER_REPLY_REQ", request.clone())?[0]["result"],
        0
    );
    assert!(env.game.letter_condition(31150009, Some(46001))?);
    let before = query(env.game.db()?, "SELECT * FROM qy_letter ORDER BY id", [])?;
    assert_eq!(env.call("CS_LETTER_REPLY_REQ", request)?[0]["result"], 0);
    assert_eq!(
        before,
        query(env.game.db()?, "SELECT * FROM qy_letter ORDER BY id", [])?
    );
    env.game.quest_pump()?;
    assert_eq!(
        env.game.db()?.query_row(
            "SELECT progress FROM offline_quest_action WHERE role=?1 AND action=11100100101",
            [env.game.role()?],
            |r| r.get::<_, i64>(0)
        )?,
        1
    );
    Ok(())
}
#[test]
fn quest_gift_quota_is_prepared_before_its_interaction_signal_and_never_reissued() -> Result<()> {
    let mut env = TestGame::new()?;
    let row = env
        .game
        .content
        .actions
        .iter()
        .find(|(_, a)| i(a, "server_target_type") == 53)
        .context("Authored gift quota action missing")?;
    let (kind, action) = *row.0;
    let definition = row.1.clone();
    let step = i(&definition, "origin_step");
    let task = i(
        env.game.content.steps.get(&(kind, step)).unwrap(),
        "origin_task_id",
    );
    env.game.db()?.execute("DELETE FROM offline_quest", [])?;
    env.game.quest_begin(kind, task)?;
    env.game.db()?.execute(
        "UPDATE offline_quest SET step=?1,activated=1 WHERE role=?2 AND type=?3 AND task=?4",
        params![step, env.game.role()?, kind, task],
    )?;
    let authored_map = i(&definition, "MapID");
    if authored_map != 0 {
        env.game.map = env
            .game
            .content
            .maps
            .values()
            .find(|m| i(m, "ID") == authored_map || i(m, "WorldID") == authored_map)
            .context("Gift world missing")?["ID"]
            .as_i64()
            .unwrap();
    }
    env.game.quest_pump()?;
    let before = query(env.game.db()?, "SELECT * FROM qy_affinity_task_gift", [])?;
    assert_eq!(before.len(), 1);
    assert_eq!(before[0]["action"], action);
    assert_eq!(before[0]["given"], 0);
    env.game.quest_pump()?;
    assert_eq!(
        before,
        query(env.game.db()?, "SELECT * FROM qy_affinity_task_gift", [])?
    );
    assert!(
        !env.game
            .affinity_has_gift(kind, task, i(&before[0], "character"))?
    );
    let reply = env.call("CS_REQ_AFFINITY_INFO", json!({}))?;
    assert_eq!(reply[0]["result"], 0);
    assert!(
        !reply[0]["task_gift_quota_list"]
            .as_array()
            .unwrap()
            .is_empty()
    );
    Ok(())
}
