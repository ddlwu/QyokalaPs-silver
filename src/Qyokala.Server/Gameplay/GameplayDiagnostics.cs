using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public static class GameplayDiagnostics
{
    public static Message? Request(Catalog catalog, Envelope envelope)
    {
        if (!catalog.Commands.TryGetValue(envelope.Command, out var command)) return null;
        var fields = command.Name switch
        {
            "CS_ENTER_BATTLE" => new[] { "battle_type", "battle_field_id", "battle_inst_id", "monster_from_type", "blackboard_group", "battle_play_id" },
            "CS_LEAVE_BATTLE" => ["battle_uid", "battle_type", "battle_field_id", "battle_result", "battle_inst_id", "monster_from_type", "blackboard_group", "battle_play_id", "battle_key"],
            "CS_GET_BATTLE_DATA_REQ" => ["battle_key"],
            "CS_SET_TMP_TEAM_REQ" or "CS_CHARACTER_TMP_TEAM_QUERY" => ["team_type"],
            "CS_SAVEPOINT_UNLOCK" or "CS_SAVEPOINT_SYNC" => ["savepoint_id"],
            "CS_EXPOSE_GET_MONSTER_LIST" => ["subregion"],
            "CS_REQ_UNLOCK_TELEPORT" => ["teleport_id"],
            "CS_REQ_CHECK_TELEPORT" => ["teleport_id", "location"],
            "CS_PROGRESS_EVENT_TRIGGER" => ["event"],
            "CS_TASK_ACTION_UPDATE" => ["task_type", "action_id", "progress"],
            "CS_CASE_CLUE_PUT" => ["clues"],
            "CS_CASE_CLUE_UNPUT_REQ" => ["clue_id"],
            "CS_CASE_CLUE_DEDUCE_REQ" => ["clue_ids"],
            "CS_CASE_BACK_REQ" => ["case_id", "back_type"],
            "CS_CASE_PUBLISH_REQ" or "CS_CASE_CLAIM_REWARD_REQ" => ["case_id"],
            "CS_CASE_MARK_VIDEO_PLAYED_REQ" => ["case_id", "video_playid"],
            "CS_CASE_EVIDENCE_DECRYPTED" => ["evidence_id"],
            "CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ" => ["node_id", "tree_type"],
            "CS_TASK_TRACK_REQ" or "CS_TASK_CANCEL_TRACK_REQ" => ["task", "world_map_id"],
            "CS_GAMETIME_SETUP_REQ" => ["slip_to_time", "weather", "lock", "unlock"],
            "CS_VEHICLE_CHANGE_REQ" => ["uid", "skin_id"],
            "CS_ENTER_MAP" => ["role_id", "map_id", "map_type", "teleport_id", "savepoint_id", "next_return_pos"],
            "CS_FIN_ENTER_MAP" => ["role_id", "map_id", "map_type"],
            "CS_ITEM_USE_COUNT" => ["item_id", "item_num", "expire_time"],
            "CS_EQUIPMENT_DATA" or "CS_MOTIVE_QUERY" => ["page"],
            "CS_EQUIPMENT_WEAR" or "CS_EQUIPMENT_UNWEAR" => ["uid", "owner_uid"],
            "CS_EQUIPMENT_LOCK" => ["uid", "lock_state"],
            "CS_MOTIVE_EQUIP" or "CS_MOTIVE_UNEQUIP" => ["motive_uniq_id", "inst_id"],
            "CS_MOTIVE_LOCK" => ["motive_uniq_id", "lock_state"],
            "CS_MOTIVE_LEVEUP" => ["motive_uniq_id"],
            "CS_MOTIVE_BREAK" => ["motive_uniq_id"],
            "CS_MOTIVE_REFINEUP" => ["motive_uniq_id"],
            "CS_MOTIVE_DECOMPOSE" => Array.Empty<string>(),
            "CS_MOTIVE_CHANGE_SKIN_REQ" => ["motive_uniq_id", "skin_id"],
            "CS_CHARACTER_SWITCH_TEAM" => ["team_id"],
            "CS_CHARACTER_SWITCH_MEMBER" => ["member_slot"],
            "CS_TALENT_LEVEL_UP" => ["inst_id", "node_id"],
            "CS_CONSTELLATION_ACTIVE_REQ" => ["unique_id", "point"],
            "CS_CHANGE_WORLD_LEVEL" => ["world_level"],
            "CS_TASK_ACTIVITY_DATA_REQ" or "CS_TASK_ACTIVITY_CLAIM_ALL_REQ" => ["activity_id"],
            "CS_TASK_ACTIVITY_REWARD_REQ" => ["activity_task_id"],
            "CS_Do_Gacha_Req" => ["pool_id", "is_mult", "action_id"],
            "CS_GACHA_REBATE_CLAIM_REQ" => ["pool_id", "count_trigger"],
            "CS_GACHA_SELF_SELECT_CLAIM_REQ" => ["pool_id", "selected_item_id"],
            "CS_SHOP_GOODS" or "CS_SHOP_BUY" => ["shop_id"],
            "CS_REQ_CHARACTER_LEVEL_UP" or "CS_CHARACTER_LEVEL_BREAK" => ["inst_id"],
            "CS_COMPOSE_EXECUTE" => ["recipe_id", "compose_times"],
            "CS_URBAN_MEMORY_READ_BOOK_REQUEST" => ["book_item_id"],
            "CS_CHARACTER_CHANGE_SKIN_REQ" => ["inst_id", "skin_id", "action_id"],
            "CS_PROFILE_CHANGE_HEAD_ICON_REQ" => ["head_icon_id"],
            "CS_PROFILE_CHANGE_HEAD_FRAME_REQ" => ["head_frame_id"],
            "CS_PROFILE_CHANGE_TITLE_REQ" => ["title_id"],
            "CS_PROFILE_CHANGE_DECORATION_REQ" => ["decoration_id"],
            "CS_ROOKIE_GUIDE_STEP_START_REQ" or "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ" => ["guide_id", "step_id"],
            "CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ" => ["guide_id", "index_completed"],
            "CS_REQ_READ_GUIDE" => ["guide_id"],
            "CS_STORE_GOODS_LIST_REQ" => ["charge_type"],
            "CS_STORE_GOODS_BUY_REQ" => ["charge_type", "id", "num"],
            "CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST" => ["newbie_id"],
            "CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST" => ["stage_id"],
            "CS_ACHIEVEMENT_CLAIM_REWARD" => ["all_achievement_ids", "all_achievement_group_ids"],
            _ => null
        };
        if (fields == null) return null;
        var request = catalog.Decode(envelope); var result = Of(("command_name", command.Name));
        foreach (var field in fields) if (request.TryGetValue(field, out var value)) result[field] = value;
        if (command.Name == "CS_ITEM_USE_COUNT") result["params"] = request.Numbers("params").Take(128).ToArray();
        if (command.Name == "CS_MOTIVE_LEVEUP")
        {
            result["items"] = request.Rows("items").Take(4).Select(i => Of(("item_id", i.I("item_id")), ("count", i.I("count")))).ToArray();
            result["motive_uniq_ids"] = request.Numbers("motive_uniq_ids").Take(50).ToArray();
            result["item_entries"] = request.List("items").Length; result["motive_entries"] = request.List("motive_uniq_ids").Length;
        }
        if (command.Name is "CS_MOTIVE_REFINEUP" or "CS_MOTIVE_DECOMPOSE")
        {
            var field = command.Name == "CS_MOTIVE_REFINEUP" ? "refine_motive_uniq_ids" : "motive_uniq_ids";
            result[field] = request.Numbers(field).Take(50).ToArray(); result["requested_material_count"] = request.List(field).Length;
        }
        if (command.Name == "CS_SHOP_BUY") result["goods"] = request.Rows("goods").Take(64).Select(g => Of(("id", g.I("id")), ("num", g.I("num")))).Cast<object>().ToArray();
        if (command.Name == "CS_GET_BATTLE_DATA_REQ")
        {
            var play = request.Child("play_data");
            result["play_data"] = Of(("type", play.I("type")), ("id", play.I("id")),
                ("attr_ids", play.Numbers("attr_ids").Take(20).ToArray()), ("attr_id_count", play.List("attr_ids").Length),
                ("monsters", play.Numbers("monsters").Take(1024).ToArray()), ("monster_count", play.List("monsters").Length));
        }
        if (command.Name == "CS_SET_TMP_TEAM_REQ")
        {
            var source = request.Child("team_src"); result["team_src"] = Of(("src", source.U("src")), ("src_ext", source.U("src_ext")));
        }
        if (command.Name == "CS_CHARACTER_TMP_TEAM_QUERY")
            result["team_src"] = request.Rows("team_src").Take(128).Select(source => Of(("src", source.U("src")), ("src_ext", source.U("src_ext")))).Cast<object>().ToArray();
        if (command.Name == "CS_REQ_CHARACTER_LEVEL_UP")
        {
            result["items"] = request.Rows("items").Take(128).Select(r => Of(("item_id", r.I("item_id")), ("count", r.I("count")))).Cast<object>().ToArray();
            result["item_count"] = request.Rows("items").Length;
        }
        if (command.Name == "CS_COMPOSE_EXECUTE")
        {
            result["consume_groups"] = request.Rows("consume_groups").Take(64).Select(g => Of(("consume_id", g.I("consume_id")),
                ("items", g.Rows("items").Take(128).Select(r => Of(("item_id", r.I("item_id")), ("count", r.I("count")))).ToArray()))).Cast<object>().ToArray();
            result["consume_group_count"] = request.Rows("consume_groups").Length;
        }
        return result;
    }
    public static Message? Reply(Catalog catalog, Envelope envelope)
    {
        if (!catalog.Commands.TryGetValue(envelope.Command, out var command)) return null;
        var fields = command.Name switch
        {
            "SC_MONEY_UPDATE" => new[] { "result", "type", "amount" },
            "SC_COMPOSE_EXECUTE" => ["result", "recipe_id", "compose_times"],
            "SC_ITEM_USE_COUNT" => ["result", "item_id", "success", "total"],
            "SC_EQUIPMENT_WEAR" or "SC_EQUIPMENT_UNWEAR" => ["result", "uid", "owner_uid", "other_uid", "other_owner_uid"],
            "SC_MOTIVE_EQUIP" or "SC_MOTIVE_UNEQUIP" => ["result", "motive_uniq_id", "inst_id"],
            "SC_MOTIVE_LEVEUP" => ["result", "motive_uniq_id", "old_level", "new_level", "exp", "recycle_items"],
            "SC_MOTIVE_BREAK" => ["result", "motive_uniq_id", "old_break_level", "new_break_level"],
            "SC_MOTIVE_REFINEUP" => ["result", "motive_uniq_id", "old_refine", "current_refine"],
            "SC_MOTIVE_DECOMPOSE" => ["result", "recycle_items"],
            "SC_PLAYER_LEVEL_DATA_NTF" => ["result", "before_list", "update_list"],
            "SC_RES_CHARACTER_LEVEL_UP" or "SC_CHARACTER_LEVEL_BREAK" => ["result", "current_data"],
            "SC_URBAN_MEMORY_READ_BOOK_RESPONSE" => ["result", "book_item_id"],
            "SC_CHARACTER_CHANGE_SKIN_RSP" => ["result", "inst_id", "skin_id"],
            "SC_MOTIVE_CHANGE_SKIN_RSP" => ["result", "motive_uniq_id", "skin_id"],
            "SC_TALENT_LEVEL_UP" => ["result", "inst_id", "node_info"],
            "SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP" => ["result", "tree_info"],
            "SC_WORLD_SKILL_TREE_DATA_RSP" => ["result", "trees"],
            "SC_CONSTELLATION_ACTIVE_RSP" => ["result", "constellation_elem"],
            "SC_CHARACTER_SWITCH_MEMBER" => ["result", "member_slot"],
            "SC_CHARACTER_SWITCH_TEAM" => ["result", "team_id", "using_member_slot"],
            "SC_SHOP_BUY" => ["result", "shop_id", "goods"],
            "SC_Gacha_Result" => ["result", "cost", "pool_info"],
            "SC_GACHA_REBATE_CLAIM_RSP" or "SC_GACHA_SELF_SELECT_CLAIM_RSP" => ["result"],
            "SC_TASK_ACTIVITY_REWARD_RSP" => ["result", "activity_task_id", "reward_items"],
            "SC_TASK_ACTIVITY_CLAIM_ALL_RSP" => ["result", "activity_id", "claimed_task_ids"],
            "SC_SAVEPOINT_UNLOCK" or "SC_SAVEPOINT_SYNC" => ["result", "savepoint_id"],
            "SC_RES_UNLOCK_TELEPORT" or "SC_RES_CHECK_TELEPORT" => ["result", "teleport_id"],
            "SC_ENTER_MAP" => ["result", "map_id", "teleport_id", "savepoint_id"],
            "SC_MAP_READY_NTF" => ["map_id", "born_pos_type", "teleport_id", "savepoint_id", "last_logout_location"],
            "SC_FIN_ENTER_MAP" => ["result", "map_id", "born_pos_type", "current_savepoint", "last_logout_location"],
            "SC_CHANGE_WORLD_LEVEL" => ["result", "world_level"],
            "SC_PLAYER_ATTR_UPDATE_NTF" => ["update_attrs"],
            "SC_RES_READ_GUIDE" => ["result", "guide_info"],
            "SC_STORE_GOODS_BUY_RSP" => ["result", "charge_type", "id", "num"],
            "SC_NEWBIE_CLAIM_NEWBIE_REWARD_RESPONSE" => ["result", "newbie_id"],
            "SC_NEWBIE_CLAIM_STAGE_REWARD_RESPONSE" => ["result", "stage_id"],
            "SC_ACHIEVEMENT_CLAIM_REWARD" => ["result", "all_achievement_ids", "all_achievement_group_ids"],
            _ => null
        };
        if (fields == null) return null;
        var message = catalog.Decode(envelope); var result = Of(("command_name", command.Name));
        foreach (var field in fields) if (message.TryGetValue(field, out var value)) result[field] = value;
        return result;
    }
}
