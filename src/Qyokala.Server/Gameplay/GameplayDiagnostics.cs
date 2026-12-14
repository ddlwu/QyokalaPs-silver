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
            "CS_PROGRESS_EVENT_TRIGGER" => ["event"],
            "CS_TASK_ACTION_UPDATE" => ["task_type", "action_id", "progress"],
            "CS_ENTER_MAP" => ["role_id", "map_id", "map_type", "teleport_id", "savepoint_id", "next_return_pos"],
            "CS_FIN_ENTER_MAP" => ["role_id", "map_id", "map_type"],
            "CS_ITEM_USE_COUNT" => ["item_id", "item_num", "expire_time"],
            "CS_EQUIPMENT_DATA" or "CS_MOTIVE_QUERY" => ["page"],
            "CS_EQUIPMENT_WEAR" or "CS_EQUIPMENT_UNWEAR" => ["uid", "owner_uid"],
            "CS_EQUIPMENT_LOCK" => ["uid", "lock_state"],
            "CS_MOTIVE_EQUIP" or "CS_MOTIVE_UNEQUIP" => ["motive_uniq_id", "inst_id"],
            "CS_MOTIVE_LOCK" => ["motive_uniq_id", "lock_state"],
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
            _ => null
        };
        if (fields == null) return null;
        var request = catalog.Decode(envelope); var result = Of(("command_name", command.Name));
        foreach (var field in fields) if (request.TryGetValue(field, out var value)) result[field] = value;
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
            "SC_PLAYER_LEVEL_DATA_NTF" => ["result", "before_list", "update_list"],
            "SC_RES_CHARACTER_LEVEL_UP" or "SC_CHARACTER_LEVEL_BREAK" => ["result", "current_data"],
            "SC_URBAN_MEMORY_READ_BOOK_RESPONSE" => ["result", "book_item_id"],
            "SC_CHARACTER_CHANGE_SKIN_RSP" => ["result", "inst_id", "skin_id"],
            _ => null
        };
        if (fields == null) return null;
        var message = catalog.Decode(envelope); var result = Of(("command_name", command.Name));
        foreach (var field in fields) if (message.TryGetValue(field, out var value)) result[field] = value;
        return result;
    }
}
