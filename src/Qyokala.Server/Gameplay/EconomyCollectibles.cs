using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private static readonly Dictionary<string, (string Notification, string Field)> CosmeticMessages = new(StringComparer.Ordinal)
    {
        ["head_icon"] = ("SC_PROFILE_HEAD_ICON_UNLOCK_NTF", "unlocked_head_icon_list"),
        ["head_frame"] = ("SC_PROFILE_HEAD_FRAME_UNLOCK_NTF", "unlocked_head_frame_list"),
        ["title"] = ("SC_PROFILE_TITLE_UNLOCK_NTF", "unlocked_title_list"),
        ["decoration"] = ("SC_PROFILE_DECORATION_UNLOCK_NTF", "unlocked_decoration_list")
    };
    public long[] Unlocks(string kind) => db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind=$p1 ORDER BY id", role, kind).Select(r => r.I("id")).ToArray();
    private bool HasUnlock(string kind, long id) => db.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind=$p1 AND id=$p2", role, kind, id).Length != 0;
    private void InitializeCollectibles()
    {
        foreach (var (kind, rows) in content.Collectibles.Cosmetics)
            foreach (var row in rows.Values.Where(r => r.Flag("DefaultUnlock"))) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,$p1,$p2)", role, kind, row.I("ID"));
    }
    private bool GrantCollectible(long item, long count, Message definition, string source, int reason, List<Envelope> changes, HashSet<long> chain, int depth)
    {
        if (GrantVehicleSkin(item, definition, count, source, reason, changes)) return true;
        var use = definition.I("UseType"); string? kind = content.Collectibles.CosmeticEffects.GetValueOrDefault(use);
        if (use == Effect("AddSilverCreature"))
        {
            Quantity(count, 128); var template = definition.Numbers("Param").Single(); var row = content.Collectibles.SilverCreatures[template];
            var current = db.Query("SELECT COUNT(*) AS n FROM qy_silver_creature WHERE role=$p0 AND template=$p1", role, template)[0].I("n");
            var limit = content.Items.Values.Where(i => i.I("UseType") == use && i.Numbers("Param").FirstOrDefault() == template).Min(i => i.I("HoldLimit"));
            if (count > limit - current) throw new ArgumentException("Silver creature holding limit exceeded.");
            List<Message> added = [];
            for (long n = 0; n < count; n++)
            {
                db.Execute("INSERT INTO qy_silver_creature(role,template,level) VALUES($p0,$p1,$p2)", role, template, row.I("Level"));
                added.Add(Of(("silver_creature_id", template), ("uniq_id", db.Query("SELECT last_insert_rowid() AS id")[0].I("id")), ("level", row.I("Level"))));
            }
            db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item); Audit(source, item, count, current + count);
            changes.Add(R("SC_SILVER_CREATURE_ADD_NTF", ("add_list", added.ToArray()))); return true;
        }
        if (use == Effect("ConvertFurniture"))
        {
            var furniture = definition.Numbers("Param").Single(); var current = FurnitureCount(furniture); var limit = definition.I("HoldLimit");
            if (count > limit - current) throw new ArgumentException("Furniture holding limit exceeded.");
            db.Execute("INSERT INTO qy_furniture VALUES($p0,$p1,$p2) ON CONFLICT(role,id) DO UPDATE SET count=excluded.count", role, furniture, current + count);
            db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item); Audit(source, item, count, current + count);
            changes.Add(R("SC_FURNITURE_INVENTORY_NTF", ("inventory", new[] { Of(("furniture_id", furniture), ("count", current + count), ("used_count", 0)) }))); return true;
        }
        var skin = use == Effect("AddCharacterSkin"); if (kind == null && !skin) return false;
        Quantity(count, 1); var id = definition.Numbers("Param").Single(); kind ??= "character_skin";
        var fresh = db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,$p1,$p2)", role, kind, id) == 1;
        db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item);
        Audit(source, item, fresh ? 1 : 0, 1);
        if (!fresh) return true;
        if (skin)
        {
            changes.Add(R("SC_CHARACTER_SKIN_UNLOCK_NTF", ("unlocked_skin_ids", new[] { id })));
            foreach (var extra in content.Collectibles.CharacterSkins[id].Numbers("UnlockGainItems"))
                GrantCore(extra, 1, source, reason, changes, chain, depth + 1);
        }
        else
        {
            var message = CosmeticMessages[kind]; changes.Add(R(message.Notification, (message.Field, new[] { id })));
        }
        return true;
    }
    public long FurnitureCount(long id) => db.Query("SELECT count FROM qy_furniture WHERE role=$p0 AND id=$p1", role, id).FirstOrDefault()?.I("count") ?? 0;
    public Message[] FurnitureInventory() => db.Query("SELECT id AS furniture_id,count FROM qy_furniture WHERE role=$p0 AND count>0 ORDER BY id", role).Select(r => Of(("furniture_id", r.I("furniture_id")), ("count", r.I("count")), ("used_count", 0))).ToArray();
    public Message[] SilverCreatures() => db.Query("SELECT uid AS uniq_id,template AS silver_creature_id,level FROM qy_silver_creature WHERE role=$p0 ORDER BY uid", role);
    private long ActiveSilverCreature()
    {
        var raw = db.Setting("silver_creature_active_" + role); if (raw.Length == 0) return 0;
        if (raw.Length > 20 || !long.TryParse(Encoding.ASCII.GetString(raw), out var id) || id <= 0 || !SilverCreatures().Any(r => r.I("uniq_id") == id)) throw new ProtocolException("Persisted silver creature selection is invalid");
        return id;
    }
    public Message ProfileData(Message? brief = null, bool full = false)
    {
        var profile = brief?.Copy();
        if (profile == null)
        {
            var player = db.Query("SELECT name FROM qy_player WHERE id=$p0", role).Single();
            profile = Of(("uid", role), ("name", player.Bytes("name")), ("gender", catalog.Enum("EnmGender", "ENM_GENDER_MALE")), ("platform_data", new Message()));
        }
        var level = LevelData(); profile["level"] = level.I("team_level"); profile["world_level"] = level.I("world_level_max");
        foreach (var kind in CosmeticMessages.Keys)
        {
            var raw = db.Setting("profile_" + role + "_" + kind);
            if (raw.Length == 0) continue;
            if (raw.Length > 10 || !long.TryParse(Encoding.ASCII.GetString(raw), out var id) || id < 0 || id > int.MaxValue || id != 0 && !HasUnlock(kind, id)) throw new ProtocolException("Persisted profile decoration is invalid");
            profile[kind + "_id"] = id;
        }
        var introduction = db.Setting("profile_" + role + "_introduction"); if (introduction.Length != 0) profile["introduction"] = introduction;
        if (full) { profile["character_unlock_count"] = Characters().Length; profile["motive_unlock_count"] = Motives().Select(m => m.I("motive_id")).Distinct().Count(); }
        return profile;
    }
    private List<Envelope>? Collectibles(string name, Message request)
    {
        switch (name)
        {
            case "CS_FURNITURE_GET_INVENTORY_REQ": return [R("SC_FURNITURE_GET_INVENTORY_RSP", ("result", 0), ("inventory", FurnitureInventory()))];
            case "CS_FURNITURE_SAVE_HOUSE_PLACEMENT_REQ": return [R("SC_FURNITURE_SAVE_HOUSE_PLACEMENT_RSP", ("result", Unsupported))];
            case "CS_SILVER_CREATURE_REQ": return [R("SC_SILVER_CREATURE_RSP", ("result", 0), ("silver_creature_info_list", SilverCreatures()), ("in_battle_uniq_id", ActiveSilverCreature()), ("institute_info", new Message()))];
            case "CS_REQ_SILVER_CREATURE_IN_BATTLE":
                var creature = request.I("uniq_id"); var found = creature > 0 && SilverCreatures().Any(r => r.I("uniq_id") == creature);
                if (found) db.SetSetting("silver_creature_active_" + role, Encoding.ASCII.GetBytes(creature.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return [R("SC_RES_SILVER_CREATURE_IN_BATTLE_RESULT", ("result", found ? 0 : Invalid), ("uniq_id", creature))];
            case "CS_REQ_SILVER_CREATURE_LEAVE_BATTLE":
                var previous = ActiveSilverCreature(); db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", "silver_creature_active_" + role);
                return [R("SC_RES_SILVER_CREATURE_LEAVE_BATTLE_RESULT", ("result", 0), ("uniq_id", previous))];
            case "CS_PROFILE_FULL_DATA_REQ":
                var fields = Of(("result", 0), ("profile_data", ProfileData(full: true)));
                foreach (var (category, message) in CosmeticMessages) fields[message.Field] = Unlocks(category).Cast<object>().ToArray();
                return [catalog.Reply("SC_PROFILE_FULL_DATA_RSP", fields)];
            case "CS_PROFILE_CHANGE_HEAD_ICON_REQ": case "CS_PROFILE_CHANGE_HEAD_FRAME_REQ": case "CS_PROFILE_CHANGE_TITLE_REQ": case "CS_PROFILE_CHANGE_DECORATION_REQ":
                var kind = name switch { "CS_PROFILE_CHANGE_HEAD_ICON_REQ" => "head_icon", "CS_PROFILE_CHANGE_HEAD_FRAME_REQ" => "head_frame", "CS_PROFILE_CHANGE_TITLE_REQ" => "title", _ => "decoration" };
                var id = request.I(kind + "_id"); var valid = id == 0 || content.Collectibles.Cosmetics[kind].ContainsKey(id) && HasUnlock(kind, id);
                if (valid) db.SetSetting("profile_" + role + "_" + kind, Encoding.ASCII.GetBytes(id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return [R(name.Replace("CS_", "SC_", StringComparison.Ordinal).Replace("_REQ", "_RSP", StringComparison.Ordinal), ("result", valid ? 0 : Invalid), (kind + "_id", id))];
            case "CS_PROFILE_INTRODUCTION_REQ":
                var introduction = request.Bytes("introduction"); var accepted = introduction.Length <= 500; // Local profile storage policy.
                if (accepted) db.SetSetting("profile_" + role + "_introduction", introduction);
                return [R("SC_PROFILE_INTRODUCTION_RSP", ("result", accepted ? 0 : Invalid), ("introduction", accepted ? introduction : Array.Empty<byte>()))];
            case "CS_URBAN_MEMORY_READ_BOOK_REQUEST":
                var value = request.I("book_item_id");
                // The current client helper receives a BookUIID; older paths pass ItemID.
                var item = content.Collectibles.Books.TryGetValue(value, out var book) ? book.I("ItemID") : value;
                var owned = content.Collectibles.BookItems.Contains(item) && Stack(item) > 0;
                if (owned) db.Execute("INSERT OR IGNORE INTO qy_book_read VALUES($p0,$p1)", role, item);
                return [R("SC_URBAN_MEMORY_READ_BOOK_RESPONSE", ("result", owned ? 0 : Invalid), ("book_item_id", value))];
            case "CS_CHARACTER_CHANGE_SKIN_REQ":
                var instance = request.I("inst_id"); var selected = request.I("skin_id"); var character = Characters().FirstOrDefault(c => c.I("inst_id") == instance);
                var isDefault = character != null && (selected == 0 || selected == content.Characters[character.I("character_id")].I("DefaultSkinID"));
                var unlocked = character != null && content.Collectibles.CharacterSkins.TryGetValue(selected, out var definition) && definition.I("CharacterID") == character.I("character_id") && HasUnlock("character_skin", selected);
                if (character != null && (isDefault || unlocked))
                {
                    if (isDefault) selected = 0;
                    db.Execute("INSERT INTO qy_character_skin VALUES($p0,$p1) ON CONFLICT(instance) DO UPDATE SET skin=excluded.skin", instance, selected);
                    return [R("SC_CHARACTER_CHANGE_SKIN_RSP", ("result", 0), ("inst_id", instance), ("skin_id", selected)), .. CharacterChanges(instance)];
                }
                return [R("SC_CHARACTER_CHANGE_SKIN_RSP", ("result", Invalid), ("inst_id", instance), ("skin_id", selected))];
            default: return null;
        }
    }
}
