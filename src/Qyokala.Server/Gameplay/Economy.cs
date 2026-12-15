using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy(Catalog catalog, ProfileStore db, Content content, long role, Func<DateTimeOffset>? clock = null)
{
    private EconomyContent Definitions => content.Economy;
    private const int PageSize = 128; // Local transport policy, not an official pagination constant.
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private int Invalid => catalog.Code("ENM_TEXT_PARAM_NOT_VALID");
    private int Unsupported => catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
    private long Effect(string name) => Definitions.UseEffects.I(name);

    public void Initialize()
    {
        db.Execute("INSERT OR IGNORE INTO qy_progression(role) VALUES($p0)", role);
        InitializeCollectibles();
        // Older /give all stored aliases as independent stacks. Keep the largest known
        // balance, rather than multiplying that legacy grant by the number of aliases.
        foreach (var group in Definitions.CurrencyItems.GroupBy(p => p.Value))
        {
            var largest = Balance(group.Key);
            foreach (var entry in group) largest = Math.Max(largest, Stack(entry.Key));
            if (largest > CurrencyLimit(group.Key)) throw new ProtocolException("Legacy currency exceeds its verified limit");
            if (largest > Balance(group.Key)) SetBalance(group.Key, largest);
            foreach (var entry in group) db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, entry.Key);
        }
    }
    public long Stack(long item) => db.Query("SELECT count FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item).FirstOrDefault()?.I("count") ?? 0;
    public long Balance(long type) => db.Query("SELECT amount FROM qy_wallet WHERE role=$p0 AND type=$p1", role, type).FirstOrDefault()?.I("amount") ?? 0;
    public long OwnedQuantity(long item)
    {
        if (!content.Items.TryGetValue(item, out var definition)) return 0;
        if (Definitions.CurrencyItems.TryGetValue(item, out var type)) return Balance(type);
        var use = definition.I("UseType"); var parameter = definition.Numbers("Param").FirstOrDefault();
        if (use == Effect("AddCharacter")) return db.Query("SELECT COUNT(*) AS n FROM qy_character WHERE role=$p0 AND character=$p1", role, parameter)[0].I("n");
        if (use == Effect("AddEquipment") || use == Effect("AddMotive")) return db.Query("SELECT COUNT(*) AS n FROM " + (use == Effect("AddEquipment") ? "qy_equipment" : "qy_motive") + " WHERE role=$p0 AND template=$p1", role, parameter)[0].I("n");
        if (content.Collectibles.CosmeticEffects.TryGetValue(use, out var cosmetic)) return HasUnlock(cosmetic, parameter) ? 1 : 0;
        if (use == Effect("AddCharacterSkin")) return HasUnlock("character_skin", parameter) ? 1 : 0;
        if (use == Effect("AddVehicleSkin")) return HasUnlock("vehicle_skin", parameter) ? 1 : 0;
        if (use == Effect("AddStamina") && definition.Flag("AutoUse")) return Energy().I("stamina");
        if (use == Effect("ConvertFurniture")) return FurnitureCount(parameter);
        if (use == Effect("AddSilverCreature")) return db.Query("SELECT COUNT(*) AS n FROM qy_silver_creature WHERE role=$p0 AND template=$p1", role, parameter)[0].I("n");
        return Stack(item);
    }
    public List<Envelope> QuestItems((long Item, long Count)[] items, bool grant, string source)
    {
        List<Envelope> changes = []; var reason = catalog.Enum("EnmItemReason", grant ? "ENM_ITEM_CHANGE_TASK_ACTION_ADD" : "ENM_ITEM_CHANGE_TASK_ACTION_COST");
        db.Atomic(() =>
        {
            foreach (var item in items)
            {
                if (!grant) { Spend(item.Item, item.Count, source, reason, changes); continue; }
                Quantity(item.Count);
                if (content.Items.TryGetValue(item.Item, out var definition) && definition.Flag("AutoUse") && definition.I("UseType") == Effect("AddCharacter"))
                {
                    Quantity(item.Count, 1);
                    if (OwnedQuantity(item.Item) == 1)
                    {
                        // Story ownership is already satisfied after an admin unlock. No duplicate currency or first-unlock extras are invented.
                        Audit(source, item.Item, 0, 1); continue;
                    }
                }
                changes.AddRange(Grant(item.Item, item.Count, source, reason));
            }
        });
        return Batch(changes);
    }
    private long CurrencyLimit(long type) => content.Items[Definitions.Money[type].I("ItemID")].I("HoldLimit");
    private void SetBalance(long type, long amount) => db.Execute("INSERT INTO qy_wallet VALUES($p0,$p1,$p2) ON CONFLICT(role,type) DO UPDATE SET amount=excluded.amount", role, type, amount);
    public Message[] Wallet() => db.Query("SELECT type,amount FROM qy_wallet WHERE role=$p0 ORDER BY type", role);
    public Message[] Bag() => db.Query("SELECT item AS item_id,count AS item_num FROM offline_inventory WHERE role=$p0 AND count>0 ORDER BY item", role)
        .Where(row => !Definitions.CurrencyItems.ContainsKey(row.I("item_id")) && content.Items.TryGetValue(row.I("item_id"), out var definition) && definition.I("UseType") != Effect("AddEquipment") && definition.I("UseType") != Effect("AddMotive") && definition.I("UseType") != Effect("ConvertFurniture") && definition.I("UseType") != Effect("AddSilverCreature")).ToArray();
    public Message LevelData()
    {
        var p = db.Query("SELECT level,exp,world FROM qy_progression WHERE role=$p0", role).SingleOrDefault();
        var maximum = p?.I("world") ?? 1;
        var raw = db.Setting("world_current_" + role); var current = maximum;
        if (raw.Length != 0 && (raw.Length > 10 || !long.TryParse(System.Text.Encoding.ASCII.GetString(raw), out current) || current > maximum || !Definitions.WorldLevels.ContainsKey(current))) throw new ProtocolException("Stored current world level is invalid");
        return Of(("team_level", p?.I("level") ?? 1), ("team_exp", p?.I("exp") ?? 0), ("world_level_max", maximum), ("world_level_cur", current));
    }
    private void Audit(string source, long item, long delta, long resulting) => db.Execute("INSERT INTO qy_asset_audit(role,source,item,delta,resulting,created) VALUES($p0,$p1,$p2,$p3,$p4,$p5)", role, source, item, delta, resulting, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private static void Quantity(long count, long maximum = 1_000_000)
    {
        if (count <= 0 || count > maximum) throw new ArgumentException($"Quantity must be between 1 and {maximum}.");
    }
    public bool Supports(long item, out string reason)
        => Supports(content, item, out reason);
    public static bool Supports(Content content, long item, out string reason) => Supports(content, item, new HashSet<long>(), 0, out reason);
    private static bool Supports(Content content, long item, HashSet<long> chain, int depth, out string reason)
    {
        var Definitions = content.Economy;
        long Effect(string name) => Definitions.UseEffects.I(name);
        reason = "";
        if (depth > 12) { reason = "reward graph exceeds depth bound"; return false; }
        if (!content.Items.TryGetValue(item, out var d)) { reason = "unknown item"; return false; }
        var use = d.I("UseType");
        if (d.Flag("ExpireTimeType") || d.I("TimeLimitType") != 0) { reason = "expiration rules unavailable"; return false; }
        if (d.I("HoldLimit") is <= 0 or > uint.MaxValue) { reason = "invalid holding limit"; return false; }
        if (Definitions.CurrencyItems.ContainsKey(item)) return true;
        if (use == Effect("AddStamina"))
        {
            if (d.Numbers("Param") is { Length: 1 } stamina && stamina[0] is > 0 and <= 9999) return true;
            reason = "invalid stamina amount"; return false;
        }
        if (use == Effect("AddEquipment")) { var id = d.Numbers("Param").FirstOrDefault(); if (Definitions.MainEquipment.ContainsKey(id) || Definitions.SubEquipment.ContainsKey(id)) return true; reason = "equipment template unavailable"; return false; }
        if (use == Effect("AddMotive")) { if (Definitions.Motives.ContainsKey(d.Numbers("Param").FirstOrDefault())) return true; reason = "motive template unavailable"; return false; }
        if (use == Effect("OpenBookUI") && content.Collectibles.BookItems.Contains(item)) return true;
        if (use == Effect("ConvertFurniture"))
        {
            if (content.Collectibles.Furniture.ContainsKey(d.Numbers("Param").FirstOrDefault())) return true;
            reason = "furniture definition unavailable"; return false;
        }
        if (use == Effect("AddSilverCreature"))
        {
            if (content.Collectibles.SilverCreatures.ContainsKey(d.Numbers("Param").FirstOrDefault())) return true;
            reason = "silver creature template unavailable"; return false;
        }
        if (content.Collectibles.CosmeticEffects.TryGetValue(use, out var cosmetic))
        {
            if (content.Collectibles.Cosmetics[cosmetic].ContainsKey(d.Numbers("Param").FirstOrDefault())) return true;
            reason = "cosmetic definition unavailable"; return false;
        }
        if (use == Effect("AddCharacterSkin"))
        {
            if (!content.Collectibles.CharacterSkins.TryGetValue(d.Numbers("Param").FirstOrDefault(), out var skin) || skin.I("UnlockItemID") != item) { reason = "character skin mapping unavailable"; return false; }
            foreach (var extra in skin.Numbers("UnlockGainItems")) if (!Supports(content, extra, chain, depth + 1, out reason)) return false;
            return true;
        }
        if (use == Effect("AddVehicleSkin"))
        {
            if (content.WorldMechanics.VehicleSkins.TryGetValue(d.Numbers("Param").FirstOrDefault(), out var skin) && skin.I("GoodsId") == item) return true;
            reason = "vehicle skin mapping unavailable"; return false;
        }
        if (!d.Flag("AutoUse") || use == 0 || use == Effect("AddTeamExp")) return true;
        if (use == Effect("AddCharacter") && content.Characters.TryGetValue(d.Numbers("Param").FirstOrDefault(), out var character))
        {
            if (!content.OwnedAttributes.Characters.ContainsKey((character.I("ID"), 1, 0))) { reason = "character attribute profile unavailable"; return false; }
            foreach (var extra in character.Numbers("UnlockGainItems")) if (!Supports(content, extra, chain, depth + 1, out reason)) return false;
            return true;
        }
        if (use == Effect("UnlockComposeRecipe") && Definitions.Recipes.ContainsKey(d.Numbers("Param").FirstOrDefault())) return true;
        if (use == Effect("AddDrop"))
        {
            var drop = d.Numbers("Param").FirstOrDefault();
            if (!chain.Add(drop)) { reason = "cyclic reward graph"; return false; }
            try
            {
                foreach (var row in Definitions.FixedDrop(drop)) if (!Supports(content, row.Item, chain, depth + 1, out reason)) return false;
                return true;
            }
            catch (ArgumentException e) { reason = e.Message; return false; }
            finally { chain.Remove(drop); }
        }
        reason = $"automatic effect {use} is not implemented"; return false;
    }
    public List<Envelope> Grant(long item, long count, string source, int reason)
    {
        Quantity(count); if (source.Length is < 1 or > 120) throw new ArgumentException("Invalid asset source.");
        List<Envelope> changes = [];
        db.Atomic(() => GrantCore(item, count, source, reason, changes, new HashSet<long>(), 0));
        return Batch(changes);
    }
    private void GrantCore(long item, long count, string source, int reason, List<Envelope> changes, HashSet<long> chain, int depth)
    {
        if (depth > 12 || changes.Count > 8192) throw new ArgumentException("Reward expansion exceeds its bound.");
        if (!Supports(item, out var issue)) throw new ArgumentException($"Item {item}: {issue}.");
        var definition = content.Items[item]; var use = definition.I("UseType");
        if (GrantCollectible(item, count, definition, source, reason, changes, chain, depth)) return;
        if (use == Effect("OpenBookUI") && content.Collectibles.BookItems.Contains(item) && definition.I("HoldLimit") == 1 && Stack(item) == 1)
        {
            Quantity(count, 1); Audit(source, item, 0, 1); return; // Permanent book ownership has no duplicate economic conversion.
        }
        if (Definitions.CurrencyItems.TryGetValue(item, out var type))
        {
            var before = Balance(type); var limit = CurrencyLimit(type);
            if (before > limit || count > limit - before) throw new ArgumentException($"Currency {type} exceeds HoldLimit {limit}.");
            SetBalance(type, before + count); Audit(source, item, count, before + count);
            changes.Add(R("SC_MONEY_UPDATE", ("result", 0), ("type", type), ("amount", before + count))); return;
        }
        if (use == Effect("AddStamina") && definition.Flag("AutoUse"))
        {
            AddStamina(checked(definition.Numbers("Param").Single() * count), changes); Audit(source, item, count, Energy().I("stamina")); return;
        }
        if (use == Effect("AddEquipment") || use == Effect("AddMotive"))
        {
            Quantity(count, 128); var table = use == Effect("AddEquipment") ? "qy_equipment" : "qy_motive";
            if (db.Query("SELECT COUNT(*) AS n FROM " + table + " WHERE role=$p0", role)[0].I("n") > 20_000 - count) throw new ArgumentException("Instance inventory exceeds the local 20000 bound.");
            var template = definition.Numbers("Param").Single(); List<Message> rows = [];
            for (long n = 0; n < count; n++)
            {
                if (table == "qy_equipment")
                {
                    var data = Of(("tid", template), ("refine_level_array", Definitions.MainEquipment.ContainsKey(template) ? new long[5] : Array.Empty<long>()));
                    if (Definitions.MainEquipment.ContainsKey(template)) data["enchant_data"] = Of(("slots", Enumerable.Range(0, 4).Select(_ => Of(("id", 0), ("level", 0))).ToArray()));
                    db.Execute("INSERT INTO qy_equipment(role,template,data) VALUES($p0,$p1,$p2)", role, template, catalog.Encode("msg.CmdEquipmentData", data));
                    var uid = db.Query("SELECT last_insert_rowid() AS uid")[0].I("uid"); data["uid"] = uid; rows.Add(data);
                }
                else
                {
                    var data = Of(("motive_id", template), ("level", 1), ("refine", 1), ("claim_time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
                    db.Execute("INSERT INTO qy_motive(role,template,data) VALUES($p0,$p1,$p2)", role, template, catalog.Encode("msg.CmdMotiveData", data));
                    var uid = db.Query("SELECT last_insert_rowid() AS uid")[0].I("uid"); data["motive_uniq_id"] = uid; rows.Add(data);
                }
            }
            // Remove legacy raw vouchers only when an actual instance now exists.
            db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item);
            Audit(source, item, count, db.Query("SELECT COUNT(*) AS n FROM " + table + " WHERE role=$p0 AND template=$p1", role, template)[0].I("n"));
            changes.Add(table == "qy_equipment" ? R("SC_EQUIPMENT_ADD_NTF", ("data", rows.ToArray())) : R("SC_MOTIVE_ADD_NTF", ("reason", reason), ("motive_elems", rows.ToArray()))); return;
        }
        if (definition.Flag("AutoUse") && use == Effect("AddDrop"))
        {
            var drop = definition.Numbers("Param").Single();
            if (!chain.Add(drop)) throw new ArgumentException("Cyclic reward definition.");
            foreach (var row in FixedDrop(drop)) GrantCore(row.Item, checked(row.Count * count), source, reason, changes, chain, depth + 1);
            chain.Remove(drop); return;
        }
        if (definition.Flag("AutoUse") && use == Effect("AddTeamExp"))
        {
            AddExperience(count, changes); Audit(source, item, count, LevelData().I("team_exp")); return;
        }
        if (definition.Flag("AutoUse") && use == Effect("AddCharacter"))
        {
            Quantity(count, 1); var id = definition.Numbers("Param").Single();
            if (db.Query("SELECT instance FROM qy_character WHERE role=$p0 AND character=$p1", role, id).Length != 0) throw new ArgumentException("Character already owned; duplicate conversion data has not been recovered.");
            db.Execute("INSERT INTO qy_character(role,character,level) VALUES($p0,$p1,1)", role, id);
            var instance = db.Query("SELECT last_insert_rowid() AS id")[0].I("id");
            changes.Add(R("SC_NTF_CHARACTER_UPDATE", ("characters", new[] { Of(("inst_id", instance), ("character_id", id), ("level", 1)) })));
            foreach (var extra in content.Characters[id].Numbers("UnlockGainItems")) GrantCore(extra, 1, source, reason, changes, chain, depth + 1);
            Audit(source, item, 1, 1); return;
        }
        if (definition.Flag("AutoUse") && use == Effect("UnlockComposeRecipe"))
        {
            Quantity(count, 1); var recipe = definition.Numbers("Param").Single();
            if (db.Execute("INSERT OR IGNORE INTO qy_recipe VALUES($p0,$p1)", role, recipe) == 1)
                changes.Add(R("SC_COMPOSE_RECIPE_UNLOCK_NTF", ("recipe_id", recipe)));
            return;
        }
        var current = Stack(item); var maximum = definition.I("HoldLimit");
        if (current > maximum || count > maximum - current) throw new ArgumentException($"Item {item} exceeds HoldLimit {maximum}.");
        db.Execute("INSERT INTO offline_inventory VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, item, current + count);
        Audit(source, item, count, current + count);
        changes.Add(R("SC_ITEM_BAG_CHANGE_NTF", ("reason", reason), ("items", new[] { Of(("item_id", item), ("item_num", current + count), ("is_new", current == 0)) })));
    }
    public (long Item, long Count)[] FixedDrop(long id) => Definitions.FixedDrop(id);
    public (bool Granted, List<Envelope> Notifications) Reward(string source, long reward)
    {
        if (db.Query("SELECT state FROM qy_reward_receipt WHERE role=$p0 AND source=$p1", role, source).FirstOrDefault()?.Text("state") == "granted") return (false, []);
        List<Envelope> notifications = [];
        try
        {
            db.Atomic(() =>
            {
                foreach (var item in FixedDrop(reward)) notifications.AddRange(Grant(item.Item, item.Count, source, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_TASK")));
                db.Execute("INSERT INTO qy_reward_receipt VALUES($p0,$p1,$p2,'granted','') ON CONFLICT(role,source) DO UPDATE SET state='granted',detail=''", role, source, reward);
            });
            return (true, Batch(notifications));
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            db.Execute("INSERT INTO qy_reward_receipt VALUES($p0,$p1,$p2,'pending',$p3) ON CONFLICT(role,source) DO UPDATE SET detail=excluded.detail", role, source, reward, e.Message);
            return (false, []);
        }
    }
    private void AddExperience(long amount, List<Envelope> changes)
    {
        var before = LevelData(); var level = before.I("team_level"); var world = before.I("world_level_max");
        var experience = checked(before.I("team_exp") + amount); var cap = Definitions.WorldLevels[world].I("max_team_level");
        while (level < cap && Definitions.TeamLevels.TryGetValue(level, out var definition) && experience >= definition.I("require_team_exp"))
        {
            var cost = definition.I("require_team_exp"); if (cost <= 0) throw new ProtocolException("Team experience cost is invalid");
            experience -= cost; level++;
        }
        var maximum = Definitions.TeamLevels[level].I("maximum_exp");
        if (experience > maximum) throw new ArgumentException("Team experience exceeds the build's stored experience limit.");
        db.Execute("UPDATE qy_progression SET level=$p0,exp=$p1 WHERE role=$p2", level, experience, role);
        changes.Add(R("SC_PLAYER_LEVEL_DATA_NTF", ("result", 0), ("before_list", before), ("update_list", LevelData())));
    }
    public Message[] Equipment() => db.Query("SELECT uid,template,owner,locked,data FROM qy_equipment WHERE role=$p0 ORDER BY uid", role).Select(r =>
    {
        var m = catalog.Decode("msg.CmdEquipmentData", r.Bytes("data")); m["uid"] = r.I("uid"); m["tid"] = r.I("template"); m["owner_uid"] = r.I("owner"); m["is_lock"] = r.Flag("locked"); return m;
    }).ToArray();
    public Message[] Motives() => db.Query("SELECT uid,template,data FROM qy_motive WHERE role=$p0 ORDER BY uid", role).Select(r =>
    {
        var m = catalog.Decode("msg.CmdMotiveData", r.Bytes("data")); m["motive_uniq_id"] = r.I("uid"); m["motive_id"] = r.I("template"); return m;
    }).ToArray();
    internal List<Envelope> Batch(IEnumerable<Envelope> notifications)
    {
        var all = notifications.ToArray(); List<Envelope> result = [];
        foreach (var group in all.GroupBy(n => n.Command))
        {
            var name = catalog.Commands[group.Key].Name;
            var field = name switch { "SC_ITEM_BAG_CHANGE_NTF" => "items", "SC_EQUIPMENT_ADD_NTF" => "data", "SC_MOTIVE_ADD_NTF" => "motive_elems", "SC_NTF_CHARACTER_UPDATE" => "characters", "SC_FURNITURE_INVENTORY_NTF" => "inventory", "SC_SILVER_CREATURE_ADD_NTF" => "add_list", _ => null };
            if (field == null) { if (name == "SC_MONEY_UPDATE") result.AddRange(group.GroupBy(n => catalog.Decode(n).I("type")).Select(g => g.Last())); else result.AddRange(group); continue; }
            var messages = group.Select(catalog.Decode).ToArray();
            foreach (var reasonGroup in messages.GroupBy(m => m.I("reason")))
                foreach (var chunk in reasonGroup.SelectMany(m => m.Rows(field)).Chunk(PageSize))
                {
                    var m = Of((field, chunk)); if (catalog.Has(catalog.Type(group.Key), "reason")) m["reason"] = reasonGroup.Key;
                    result.Add(catalog.Reply(name, m));
                }
        }
        return result;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        var vehicles = Vehicles(name, request); if (vehicles != null) return vehicles;
        var newbie = NewbieMenus(name, request); if (newbie != null) return newbie;
        var achievements = AchievementMenus(name, request); if (achievements != null) return achievements;
        var store = StoreMenus(name, request); if (store != null) return store;
        var worldSkills = WorldSkillTrees(name, request); if (worldSkills != null) return worldSkills;
        var guides = GraphicGuides(name, request); if (guides != null) return guides;
        var traits = Traits(name, request); if (traits != null) return traits;
        var skins = WeaponSkins(name, request); if (skins != null) return skins;
        var progression = Progression(name, request); if (progression != null) return progression;
        var activities = Activities(name, request); if (activities != null) return activities;
        var shops = Shops(name, request); if (shops != null) return shops;
        switch (name)
        {
            case "CS_REQ_CHARACTER_LIST": return [R("SC_RES_CHARACTER_LIST", ("result", 0), ("list", Characters()), ("unlocked_skin_ids", Unlocks("character_skin")))];
            case "CS_REQ_CHARACTER_LEVEL_UP": return CharacterLevelUp(request);
            case "CS_CHARACTER_LEVEL_BREAK": return CharacterBreak(request);
            case "CS_MOTIVE_LEVEUP": return MotiveLevelUp(request);
            case "CS_MOTIVE_REFINEUP": return MotiveRefine(request);
            case "CS_MOTIVE_BREAK": return MotiveBreak(request);
            case "CS_MOTIVE_DECOMPOSE": return MotiveDecompose(request);
            case "CS_EQUIPMENT_WEAR": case "CS_EQUIPMENT_UNWEAR": case "CS_MOTIVE_EQUIP": case "CS_MOTIVE_UNEQUIP": return Wear(name, request);
            case "CS_ITEM_BAG_GET_LIST": return [R("SC_ITEM_BAG_GET_LIST", ("result", 0), ("items", Bag()))];
            case "CS_EQUIPMENT_DATA": return Page("SC_EQUIPMENT_DATA", "data", Equipment(), request.I("page"));
            case "CS_MOTIVE_QUERY":
                var pages = Page("SC_MOTIVE_QUERY", "motive_elems", Motives(), request.I("page"));
                var data = catalog.Decode(pages[0]); data["unlocked_skin_ids"] = Unlocks("motive_skin").Cast<object>().ToArray();
                return [catalog.Reply("SC_MOTIVE_QUERY", data)];
            case "CS_EQUIPMENT_LOCK":
                var changed = db.Execute("UPDATE qy_equipment SET locked=$p0 WHERE role=$p1 AND uid=$p2", request.Flag("lock_state") ? 1 : 0, role, request.I("uid"));
                return [R("SC_EQUIPMENT_LOCK", ("result", changed == 1 ? 0 : Invalid), ("uid", request.I("uid")), ("lock_state", request.Flag("lock_state")))];
            case "CS_MOTIVE_LOCK":
                var motive = Motives().FirstOrDefault(m => m.I("motive_uniq_id") == request.I("motive_uniq_id"));
                if (motive != null) { motive["lock_state"] = request.Flag("lock_state") ? 1 : 0; db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", motive), role, request.I("motive_uniq_id")); }
                return [R("SC_MOTIVE_LOCK", ("result", motive == null ? Invalid : 0), ("motive_uniq_id", request.I("motive_uniq_id")), ("lock_state", request.Flag("lock_state")))];
            case "CS_COMPOSE_GET_RECIPES":
                return [R("SC_COMPOSE_GET_RECIPES", ("result", 0), ("recipe_ids", Definitions.Recipes.Values.Where(r => r.Flag("IsDefaultUnlock")).Select(r => r.I("ID")).Concat(db.Query("SELECT recipe FROM qy_recipe WHERE role=$p0", role).Select(r => r.I("recipe"))).Distinct().Order().ToArray()))];
            case "CS_ITEM_USE_COUNT": return Use(request);
            case "CS_COMPOSE_EXECUTE": return Compose(request);
            case "CS_PLAYER_LEVEL_REWARD_DATA_REQ": return [R("SC_PLAYER_LEVEL_REWARD_DATA_RSP", ("result", 0), ("nodes", Definitions.TeamLevels.Values.OrderBy(r => r.I("ID")).Select(r => Of(("level", r.I("ID")), ("is_milestone", Definitions.WorldLevels.Values.Any(w => w.I("require_team_level") == r.I("ID"))), ("state", catalog.Enum("EnmPlayerLevelRewardState", db.Query("SELECT state FROM qy_reward_receipt WHERE role=$p0 AND source=$p1", role, "level:" + r.I("ID")).FirstOrDefault()?.Text("state") == "granted" ? "ENM_PLAYER_LEVEL_REWARD_STATE_CLAIMED" : r.I("ID") <= LevelData().I("team_level") ? "ENM_PLAYER_LEVEL_REWARD_STATE_CLAIMABLE" : "ENM_PLAYER_LEVEL_REWARD_STATE_NOT_REACHED")))).ToArray()))];
            case "CS_PLAYER_LEVEL_REWARD_CLAIM_REQ":
                List<long> claimed = []; List<Envelope> changes = [];
                foreach (var row in Definitions.TeamLevels.Values.Where(r => r.I("ID") <= LevelData().I("team_level")).OrderBy(r => r.I("ID")))
                {
                    var reward = Reward("level:" + row.I("ID"), row.I("level_reward_drop"));
                    if (reward.Granted) claimed.Add(row.I("ID")); changes.AddRange(reward.Notifications);
                }
                return [R("SC_PLAYER_LEVEL_REWARD_CLAIM_RSP", ("result", 0), ("claimed_levels", claimed.ToArray())), .. Batch(changes)];
            default: return Collectibles(name, request);
        }
    }
    private List<Envelope> Page(string name, string field, Message[] rows, long requested)
    {
        var page = Math.Max(1, requested); var max = Math.Max(1, (rows.Length + PageSize - 1) / PageSize);
        if (page > max) return [R(name, ("result", Invalid), ("page_cur", page), ("page_max", max))];
        return [R(name, ("result", 0), ("page_cur", page), ("page_max", max), (field, rows.Skip(checked((int)(page - 1) * PageSize)).Take(PageSize).ToArray()))];
    }
    private List<Envelope> Use(Message request)
    {
        var item = request.I("item_id"); var amount = request.I("item_num");
        Envelope Reply(int result) => R("SC_ITEM_USE_COUNT", ("result", result), ("item_id", item), ("success", result == 0 ? amount : 0), ("total", amount));
        if (!content.Items.TryGetValue(item, out var definition) || amount is <= 0 or > 1000 || request.I("expire_time") != 0 || Stack(item) < amount) return [Reply(Invalid)];
        var effect = definition.I("UseType");
        if (effect != Effect("AddDrop") && effect != Effect("UnlockComposeRecipe") && effect != Effect("SelectAward") && effect != Effect("AddStamina")) return [Reply(Unsupported)];
        var selected = request.Numbers("params");
        if (effect != Effect("SelectAward") && selected.Length != 0) return [Reply(Invalid)];
        Dictionary<long, long> choices = [];
        if (effect == Effect("SelectAward"))
        {
            // s_PlayerDetailData_BagData.UseSelectAwardItem: Param[1] is the
            // selection count; remaining values are item/count pairs.
            var values = definition.Numbers("Param");
            if (values.Length is < 3 or > 257 || values.Length % 2 != 1 || values[0] is < 1 or > 128 || selected.Length != values[0] || selected.Distinct().Count() != selected.Length) return [Reply(Invalid)];
            for (var n = 1; n < values.Length; n += 2)
                if (values[n] <= 0 || values[n + 1] <= 0 || !choices.TryAdd(values[n], values[n + 1])) return [Reply(Unsupported)];
            if (selected.Any(id => !choices.ContainsKey(id))) return [Reply(Invalid)];
        }
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                if (effect == Effect("SelectAward"))
                {
                    foreach (var id in selected) changes.AddRange(Grant(id, checked(choices[id] * amount), "item-use:" + item, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_USE")));
                }
                else if (effect == Effect("AddStamina")) AddStamina(checked(definition.Numbers("Param").Single() * amount), changes);
                else if (effect == Effect("AddDrop")) foreach (var row in FixedDrop(definition.Numbers("Param").Single())) changes.AddRange(Grant(row.Item, checked(row.Count * amount), "item-use:" + item, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_USE")));
                else
                {
                    var recipe = definition.Numbers("Param").Single(); if (!Definitions.Recipes.ContainsKey(recipe) || amount != 1) throw new ArgumentException("Invalid recipe unlock.");
                    if (db.Execute("INSERT OR IGNORE INTO qy_recipe VALUES($p0,$p1)", role, recipe) != 1) throw new ArgumentException("Recipe already unlocked.");
                    changes.Add(R("SC_COMPOSE_RECIPE_UNLOCK_NTF", ("recipe_id", recipe)));
                }
                var remaining = Stack(item) - amount;
                db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=$p2", remaining, role, item);
                Audit("item-use:" + item, item, -amount, remaining);
                changes.Add(R("SC_ITEM_BAG_CHANGE_NTF", ("reason", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_USE")), ("items", new[] { Of(("item_id", item), ("item_num", remaining)) })));
            });
            return [Reply(0), .. Batch(changes)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
