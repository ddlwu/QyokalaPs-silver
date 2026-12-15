using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    public Message[] Characters() => db.Query("SELECT c.instance,c.character,c.level,COALESCE(g.exp,0) AS exp,COALESCE(g.break_level,0) AS break_level FROM qy_character c LEFT JOIN qy_character_growth g ON g.instance=c.instance WHERE c.role=$p0 ORDER BY c.instance", role).Select(r =>
        Of(("inst_id", r.I("instance")), ("character_id", r.I("character")), ("level", r.I("level")), ("exp", r.I("exp")), ("break_level", r.I("break_level")),
            ("motive_uniq_id", db.Query("SELECT uid FROM qy_motive WHERE role=$p0 AND owner=$p1", role, r.I("instance")).FirstOrDefault()?.I("uid") ?? 0),
            ("skin_id", db.Query("SELECT skin FROM qy_character_skin WHERE instance=$p0", r.I("instance")).FirstOrDefault()?.I("skin") ?? 0))).ToArray();

    public Message[]? Attributes(long instance)
    {
        var character = Characters().FirstOrDefault(c => c.I("inst_id") == instance); if (character == null) return null;
        var equipment = Equipment().Where(e => e.I("owner_uid") == instance).ToArray();
        if (equipment.Any(e => e.Numbers("refine_level_array").Any(n => n != 0) || e.Child("enchant_data").Rows("slots").Any(s => s.I("id") != 0))) return null;
        var motive = Motives().FirstOrDefault(m => m.I("motive_uniq_id") == character.I("motive_uniq_id"));
        var motiveAttributes = motive == null ? null : content.MotiveProgression.Profile(motive.I("motive_id"), motive.I("level"), motive.I("break_level"), motive.I("refine"));
        if (motive != null && (motiveAttributes == null || !content.MotiveProgression.ValidState(motive.I("motive_id"), Definitions.Motives[motive.I("motive_id")].I("Rare"), motive))) return null;
        return content.OwnedAttributes.Build(character.I("character_id"), character.I("level"), character.I("break_level"), equipment.Select(e => e.I("tid")), motive?.I("motive_id") ?? 0, TraitAttributes(character), motiveAttributes);
    }
    private List<Envelope> CharacterChanges(params long[] instances)
    {
        var ids = instances.Where(id => id > 0).ToHashSet(); List<Envelope> notifications = [];
        notifications.Add(R("SC_NTF_CHARACTER_UPDATE", ("characters", Characters().Where(c => ids.Contains(c.I("inst_id"))).ToArray())));
        foreach (var id in ids)
        {
            var attributes = Attributes(id) ?? throw new ProtocolException("Owned attribute calculation is unavailable for the new state");
            notifications.Add(R("SC_OUTSIDE_ATTRIB_NTF", ("data", Of(("inst_id", id), ("attrib_data", attributes)))));
        }
        return notifications;
    }
    private List<Envelope> Wear(string name, Message request)
    {
        var equipment = name.StartsWith("CS_EQUIPMENT_", StringComparison.Ordinal);
        var response = name.Replace("CS_", "SC_", StringComparison.Ordinal);
        var instance = request.I(equipment ? "owner_uid" : "inst_id"); var uid = request.I(equipment ? "uid" : "motive_uniq_id");
        var unequip = name is "CS_EQUIPMENT_UNWEAR" or "CS_MOTIVE_UNEQUIP";
        var character = Characters().FirstOrDefault(c => c.I("inst_id") == instance);
        var table = equipment ? "qy_equipment" : "qy_motive";
        var selected = db.Query("SELECT uid,template,owner FROM " + table + " WHERE role=$p0 AND uid=$p1", role, uid).FirstOrDefault();
        Envelope Reply(int result, long other = 0, long oldOwner = 0)
        {
            var fields = Of(("result", result), (equipment ? "uid" : "motive_uniq_id", uid), (equipment ? "owner_uid" : "inst_id", instance));
            if (equipment && !unequip) { fields["other_uid"] = other; fields["other_owner_uid"] = oldOwner; }
            return catalog.Reply(response, fields);
        }
        if (character == null || selected == null || instance == 0 || unequip && selected.I("owner") != instance) return [Reply(Invalid)];
        if (!equipment && Definitions.Motives[selected.I("template")].I("Identity") != content.Characters[character.I("character_id")].I("Identity_Type")) return [Reply(Invalid)];
        if (equipment && !unequip)
        {
            var definition = Definitions.MainEquipment.GetValueOrDefault(selected.I("template")) ?? Definitions.SubEquipment[selected.I("template")];
            if (character.I("level") < definition.I("EquipmentLevel")) return [Reply(Invalid)];
        }
        var previous = selected.I("owner");
        if (!unequip && previous == instance) return [Reply(0)];
        long displaced = 0; List<Envelope> updates = [];
        try
        {
            db.Atomic(() =>
            {
                if (!unequip)
                {
                    var other = db.Query("SELECT uid,template FROM " + table + " WHERE role=$p0 AND owner=$p1 AND uid<>$p2", role, instance, uid)
                        .FirstOrDefault(r => !equipment || Definitions.Slot(r.I("template")) == Definitions.Slot(selected.I("template")));
                    displaced = other?.I("uid") ?? 0;
                    if (other != null && previous != 0 && equipment)
                    {
                        var oldCharacter = Characters().Single(c => c.I("inst_id") == previous);
                        var oldDefinition = Definitions.MainEquipment.GetValueOrDefault(other.I("template")) ?? Definitions.SubEquipment[other.I("template")];
                        if (oldCharacter.I("level") < oldDefinition.I("EquipmentLevel")) throw new ArgumentException("Displaced equipment exceeds the previous owner's level.");
                    }
                    if (other != null) db.Execute("UPDATE " + table + " SET owner=$p0 WHERE role=$p1 AND uid=$p2", previous, role, displaced);
                }
                db.Execute("UPDATE " + table + " SET owner=$p0 WHERE role=$p1 AND uid=$p2", unequip ? 0 : instance, role, uid);
                updates = CharacterChanges(instance, previous);
            });
            return [Reply(0, displaced, previous), .. updates];
        }
        catch (ArgumentException) { return [Reply(Invalid)]; }
        catch (ProtocolException) { return [Reply(Unsupported)]; }
    }
    private void SaveCharacterGrowth(long instance, long level, long exp, long breakLevel)
    {
        db.Execute("UPDATE qy_character SET level=$p0 WHERE role=$p1 AND instance=$p2", level, role, instance);
        db.Execute("INSERT INTO qy_character_growth VALUES($p0,$p1,$p2) ON CONFLICT(instance) DO UPDATE SET exp=excluded.exp,break_level=excluded.break_level", instance, exp, breakLevel);
    }
    private List<Envelope> CharacterLevelUp(Message request)
    {
        var id = request.I("inst_id"); var items = request.Rows("items");
        var character = Characters().FirstOrDefault(c => c.I("inst_id") == id);
        Envelope Reply(int result) => R("SC_RES_CHARACTER_LEVEL_UP", ("result", result));
        if (character == null || items.Length is < 1 or > 4 || items.Select(i => i.I("item_id")).Distinct().Count() != items.Length || items.Any(i => i.I("count") is <= 0 or > 1_000_000)) return [Reply(Invalid)];
        var constants = content.Tables.Rows("p_characterconstconfig").ToDictionary(r => r.Text("Key"), r => r.I("Value"));
        var allowed = Enumerable.Range(1, 4).Select(n => constants["LevelUpItemID" + n]).ToHashSet();
        if (items.Any(i => !allowed.Contains(i.I("item_id")))) return [Reply(Invalid)];
        var level = character.I("level"); var breakLevel = character.I("break_level"); var initialExp = character.I("exp");
        var cap = Definitions.Tables.Rows("p_leveluptemplatetable").Where(r => r.I("BreakLevel") == breakLevel).Max(r => r.I("Level"));
        cap = Math.Min(cap, Definitions.WorldLevels[LevelData().I("world_level_max")].I("max_character_level"));
        if (level >= cap) return [Reply(Invalid)];
        var rarity = content.Characters[character.I("character_id")].I("Rare_Type");
        var costs = Definitions.Tables.Rows("p_levelupcosttable").Where(r => r.I("Rare") == rarity).ToDictionary(r => r.I("Level"));
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                var exp = items.Aggregate(initialExp, (sum, row) => checked(sum + content.Items[row.I("item_id")].Numbers("Param").Single() * row.I("count"))); long money = 0;
                while (level < cap)
                {
                    if (!costs.TryGetValue(level, out var cost) || cost.I("MaxExp") <= 0) throw new ArgumentException("Character level cost is unavailable.");
                    if (exp < cost.I("MaxExp")) break;
                    exp -= cost.I("MaxExp"); money = checked(money + cost.I("Money")); level++;
                }
                // Server-side rounding/recycling has not been observed. Preserve all
                // resources instead of guessing a refund when the request exceeds a cap.
                if (level == cap && exp != 0) throw new ArgumentException("Experience exceeds the current character cap.");
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_CHARACTER_LEVEL_UP");
                foreach (var row in items) Spend(row.I("item_id"), row.I("count"), "character-level:" + id, reason, changes);
                if (money > 0) Spend(Definitions.Money[constants["CurrencyID"]].I("ItemID"), money, "character-level:" + id, reason, changes);
                SaveCharacterGrowth(id, level, exp, breakLevel); changes.AddRange(CharacterChanges(id));
            });
            return [R("SC_RES_CHARACTER_LEVEL_UP", ("result", 0), ("current_data", Characters().Single(c => c.I("inst_id") == id))), .. Batch(changes)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
    private List<Envelope> CharacterBreak(Message request)
    {
        var id = request.I("inst_id"); var character = Characters().FirstOrDefault(c => c.I("inst_id") == id);
        Envelope Reply(int result) => R("SC_CHARACTER_LEVEL_BREAK", ("result", result));
        if (character == null) return [Reply(Invalid)];
        var current = character.I("break_level"); var next = current + 1;
        var cap = Definitions.Tables.Rows("p_leveluptemplatetable").Where(r => r.I("BreakLevel") == current).Max(r => r.I("Level"));
        var limit = Definitions.Tables.Rows("p_breaklimittable").FirstOrDefault(r => r.I("BreakLevel") == next);
        var template = content.Characters[character.I("character_id")].I("Break_Up_TemplateID");
        var cost = Definitions.Tables.Rows("p_breaktemplatetable").FirstOrDefault(r => r.I("Template_Id") == template && r.I("BreakLevel") == current);
        if (character.I("level") != cap || limit == null || LevelData().I("world_level_max") < limit.I("NeedWorldLevel") || cost == null) return [Reply(Invalid)];
        var ids = cost.Numbers("CostItemID"); var counts = cost.Numbers("CostItemCount");
        if (ids.Length != counts.Length) return [Reply(Unsupported)];
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_CHARACTER_BREAK");
                for (var n = 0; n < ids.Length; n++) Spend(ids[n], counts[n], "character-break:" + id, reason, changes);
                if (cost.I("CostCurrency") > 0)
                {
                    var money = content.Tables.Rows("p_characterconstconfig").Single(r => r.Text("Key") == "CurrencyID").I("Value");
                    Spend(Definitions.Money[money].I("ItemID"), cost.I("CostCurrency"), "character-break:" + id, reason, changes);
                }
                SaveCharacterGrowth(id, character.I("level"), character.I("exp"), next); changes.AddRange(CharacterChanges(id));
            });
            return [R("SC_CHARACTER_LEVEL_BREAK", ("result", 0), ("current_data", Characters().Single(c => c.I("inst_id") == id))), .. Batch(changes)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
