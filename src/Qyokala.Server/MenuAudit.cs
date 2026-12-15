using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server;

public static class MenuAudit
{
    public static Message Audit(Content content)
    {
        var entries = new (string Label, long Jump, string Status, string Queries, string Remaining)[]
        {
            ("City Events",11701,"local availability and supported rewards; UI verification pending","CS_ACTIVITY_LIST_REQ,CS_SIGNIN_ACTIVITY_DATA,CS_SIGNIN_ACTIVITY_REWARD,CS_TASK_ACTIVITY_DATA_REQ","Fifteen authored sign-in/permanent-task entries use explicit local availability. Sign-in attendance/claims and the authored day-7 vehicle skin persist. Timed resets and unknown objective predicates remain gated."),
            ("Agenda",10107,"partial; native Abyss preview implemented","CS_DUNGEONS_FULL_DATA,CS_DAILY_MISSION_QUERY,CS_TASK_ACTIVITY_DATA_REQ,CS_REQ_ABYSS_INFO","Abyss query returns three authored definitions and 24 unplayed layers instead of error 100. Authored dates use the configured local timezone. Challenge combat, daily missions and full dungeon progression remain incomplete."),
            ("Characters",11201,"implemented backend; gameplay verification pending","CS_REQ_CHARACTER_LIST,CS_TALENT_QUERY,CS_CONSTELLATION_QUERY_REQ","Owned instances, growth, costumes, equipment, talents, constellations and recovered attributes are implemented; individual effects still require gameplay checks."),
            ("Partners",11501,"implemented backend; gameplay verification pending","CS_CHARACTER_TEAMS,CS_CHARACTER_CUR_TEAM_REQ","The native jump targets MainMenu_TeamShow. Saved teams, names and playable member changes are implemented; this menu is not the weapon catalog."),
            ("City Affairs",13401,"initialization only","CS_INTEL_CENTER_INFO_REQ,CS_INTEL_RISK_VALUE_REQ","Intel center progression, periodic income and unlock effects are not implemented."),
            ("Inventory",11101,"partial","CS_ITEM_BAG_GET_LIST,CS_EQUIPMENT_DATA,CS_MOTIVE_QUERY","Native stacks, currencies, instance gear, gems and supported consumables are implemented. Buffs, expiration and unknown automatic effects remain gated."),
            ("Commissions",10801,"partial","CS_REQ_TASK_LIST,CS_TASK_TRACK_DATA_REQ","Authored quest state/tracking and implemented actions are available. Unknown server actions and missing encounter/NPC state remain incomplete."),
            ("Phase Plan",10109,"new backend implementation; gameplay verification pending","CS_NEWBIE_GET_DATA_REQUEST,CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST,CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST","All 52 targets and 8 stages are represented; only supported state predicates progress. Sequential stage unlock is an explicit local policy because official unlock rules are absent."),
            ("Store",26001,"new backend implementation; gameplay verification pending","CS_STORE_GOODS_LIST_REQ,CS_STORE_GOODS_BUY_REQ,CS_MONEY_CHARGE_GOODS_LIST_REQ","All 42 authored products are listed. Static game-currency exchanges work. Real-money orders, reset schedules, unknown requirements and unavailable rewards remain disabled."),
            ("Revelation",11001,"configurable local profile; UI verification pending","CS_Get_Pool_Info_Req,CS_Do_Gacha_Req","Seven banners use explicitly non-official, operator-editable weights/costs/guarantees/conversions. Native awards, costs and retry receipts are implemented. Official odds and game animation parity are not claimed."),
            ("Map",10607,"partial; native fast travel implemented in backend","CS_MAP_GET_ALL_TARGETS,CS_REQ_REGION_PROGRESS,CS_SAVEPOINT_SYNC,CS_REQ_UNLOCK_TELEPORT,CS_REQ_CHECK_TELEPORT,CS_ENTER_MAP,CS_FIN_ENTER_MAP","Native teleport/savepoint travel, same-map position recording, supported logical-map access, reconnect-safe spawn selectors and the observed werewolf story handoff are implemented. Dynamic exploration targets, rewards, unavailable physical levels and monster state remain incomplete."),
            ("Acquaintances",13302,"native gift and quest-quota backend; gameplay verification pending","CS_REQ_AFFINITY_INFO,CS_REQ_AFFINITY_GIFT,CS_REQ_AFFINITY_REWARD,CS_REQ_AFFINITY_READ_STAGE,CS_REQ_AFFINITY_READ_INTEL,CS_REQ_AFFINITY_READ_VOICE","Nineteen authored acquaintances, 190 level rows, 27 gift definitions, dedicated quest quotas, ordinary limits, fixed level rewards and unlocked read state persist. Return-gift threshold behavior remains gated; appointments, assistants, memoir progression and activity events remain incomplete."),
            ("Detective Talents",27000,"native upgrades and persistence implemented; effects verification pending","CS_WORLD_SKILL_TREE_DATA_REQ,CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ","Both trees use 45 nodes and 78 authored levels with prerequisite/unlock gates and atomic point/item/coin costs. Explicit local admin funding is available. Official point earning, riding/lockpicking effects and full UI behavior remain unverified."),
            ("Property",12001,"initialization only","CS_HOUSE_INFO_REQ,CS_HOUSE_INTERIOR_DATA_REQ","Furniture inventory exists. Property acquisition, rent/income, resident dispatch and interior task progression are incomplete."),
            ("Argent Port",12106,"partial","CS_SHOP_GOODS,CS_SHOP_BUY","Native jump selects CommonShopUI with shop ID 302. Static shop transactions exist; timed stock, schedules and unknown preconditions are gated."),
            ("Evidence Board",12601,"native state and deduction implemented; UI verification pending","CS_CASE_DATA,CS_CASE_CLUE_PUT,CS_CASE_CLUE_UNPUT_REQ,CS_CASE_CLUE_DEDUCE_REQ,CS_CASE_EVIDENCE_DECRYPTED,CS_CASE_PUBLISH_REQ,CS_CASE_BACK_REQ,CS_CASE_CLAIM_REWARD_REQ,CS_CASE_MARK_VIDEO_PLAYED_REQ","Twenty-eight cases, 221 clues, task stages, publication, checkpoint rollback/traceback, performance flags and transactional rewards are implemented from build-matched metadata. Advance type 4 in five stages and one unmatched client stage remain gated. No full story completion is claimed."),
            ("Sparrow Mail",20901,"native quest-letter backend; gameplay verification pending","CS_LETTER_ALL_REQ,CS_LETTER_READ_REQ,CS_LETTER_REPLY_REQ,CS_LETTER_GET_REWARD_REQ","Authored quest-receive letters, reading, template-validated text/item replies, fixed rewards and quest predicates persist. Other delivery events, delays and affinity submissions remain gated.")
        };
        var jumps = content.Menus.Tables.Rows("c_systemjumptable").ToDictionary(r => r.I("ID"));
        var types = content.Menus.Tables.Rows("c_systemjumptype").ToDictionary(r => r.I("ID"));
        var available = content.Menus.Tables.Rows("c_mainmenulefttable").Concat(content.Menus.Tables.Rows("c_mainmenurighttable")).Select(r => r.I("JumpID")).ToHashSet();
        var rows = entries.Select(e =>
        {
            if (!available.Contains(e.Jump) || !jumps.TryGetValue(e.Jump, out var jump) || !types.TryGetValue(jump.I("JumpTypeID"), out var target)) throw new ProtocolException("Screenshot menu jump is absent from the verified native table: " + e.Label);
            return Of(("label", e.Label), ("jump_id", e.Jump), ("native_group", target.Text("SystemFunctionGroup")), ("native_arguments", jump.Numbers("IntArgs")),
                ("status", e.Status), ("backend_commands", e.Queries.Split(',')), ("remaining", e.Remaining), ("ui_tested_this_audit", false));
        }).ToArray();
        var extras = new[]
        {
            Of(("label","Camera"),("status","client-side capture UI; not exercised while the user is playing")),
            Of(("label","Mail"),("status","empty local mailbox initialization exists; reward-bearing mail is not generated")),
            Of(("label","Notices"),("status","local announcement HTML route is implemented and HTTP-tested")),
            Of(("label","Settings"),("status","native settings reads, bounded writes, and SQLite persistence are implemented")),
            Of(("label","Exit"),("status","client-side flow; not invoked during the user's gameplay")),
            Of(("label","Unstuck"),("status","not invoked; teleporting the current player was not authorized during this audit"))
        };
        return Of(("client_sha256", Catalog.ClientSha256), ("counts", Of(("screenshot_main_menus", rows.Length), ("utility_entries", extras.Length), ("store_products",content.Menus.StoreGoods.Count),
            ("phase_plan_targets",content.Menus.NewbieTargets.Count),("phase_plan_stages",content.Menus.NewbieStages.Count),("achievement_definitions",content.Menus.Achievements.Count),("world_skill_nodes",content.Menus.WorldSkillNodes.Count),
            ("teleport_points",content.Travel.Teleports.Count),("savepoints",content.Systems.Savepoints.Count),("subregions",content.Travel.Subregions.Count),("map_ids_with_verified_level",content.Travel.LoadableMaps.Count))),
            ("scope","Backend audit only. No claim that every menu was clicked or visually validated. Exact native jump mappings are verified against the installed build's metadata."),
            ("main_menus",rows),("utility_entries",extras));
    }
}
