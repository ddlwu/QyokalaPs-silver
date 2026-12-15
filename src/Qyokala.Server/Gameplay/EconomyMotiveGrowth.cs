using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private sealed class MotiveRequestException(int result) : ArgumentException { public int Result { get; } = result; }
    private List<Envelope> MotiveLevelUp(Message request)
    {
        var id = request.I("motive_uniq_id"); var items = request.Rows("items"); var feeds = request.Numbers("motive_uniq_ids");
        var rules = content.MotiveProgression;
        int Code(string suffix) => catalog.Code("ENM_TEXT_MOTIVE_" + suffix);
        Envelope Reply(int result) => R("SC_MOTIVE_LEVEUP", ("result", result), ("motive_uniq_id", id));
        if (items.Length > rules.ExpItems.Count || feeds.Length > rules.Constants["CostCountMax"] || items.Length + feeds.Length is 0 || items.Length + feeds.Length > rules.Constants["CostCountMax"] || items.Any(i => !rules.ExpItems.ContainsKey(i.I("item_id")) || i.I("count") is <= 0 or > 1_000_000)) return [Reply(Code("LEVELUP_ITEM_INVALID"))];
        if (items.Select(i => i.I("item_id")).Distinct().Count() != items.Length || feeds.Distinct().Count() != feeds.Length) return [Reply(Code("REPEAT"))];
        if (feeds.Contains(id)) return [Reply(Code("LEVELUP_USE_SELF"))];
        var selected = db.Query("SELECT template,owner,data FROM qy_motive WHERE role=$p0 AND uid=$p1", role, id).SingleOrDefault();
        if (selected == null) return [Reply(Code("UID_INVALID"))];
        var data = catalog.Decode("msg.CmdMotiveData", selected.Bytes("data")); var oldLevel = data.I("level");
        if (!Definitions.Motives.TryGetValue(selected.I("template"), out var definition) || !rules.ValidState(selected.I("template"), definition.I("Rare"), data) || selected.I("owner") != 0 && Attributes(selected.I("owner")) == null) return [Reply(Code("CONF_INVALID"))];
        if (oldLevel >= rules.Caps[data.I("break_level")]) return [Reply(Code("LEVEL_REACHED_MAX"))];
        List<Envelope> changes = []; MotiveLevelPlan? plan = null; (long Item, long Count)[] recycled = [];
        try
        {
            db.Atomic(() =>
            {
                var exp = items.Aggregate(0L, (sum, row) => checked(sum + rules.ExpItems[row.I("item_id")] * row.I("count")));
                List<Message> feedRows = [];
                foreach (var feed in feeds)
                {
                    var row = db.Query("SELECT uid,template,owner,data FROM qy_motive WHERE role=$p0 AND uid=$p1", role, feed).SingleOrDefault();
                    if (row == null) throw new MotiveRequestException(Code("UID_INVALID"));
                    if (row.I("owner") != 0) throw new MotiveRequestException(Code("EQUIPED"));
                    var source = catalog.Decode("msg.CmdMotiveData", row.Bytes("data"));
                    if (source.I("lock_state") != 0) throw new MotiveRequestException(Code("LOCKED"));
                    if (!Definitions.Motives.TryGetValue(row.I("template"), out var sourceDefinition)) throw new MotiveRequestException(Code("CONF_INVALID"));
                    if (sourceDefinition.I("MotiveType") == rules.SouvenirType) throw new MotiveRequestException(Code("SOUVENIR_CANNOT_COST"));
                    if (!rules.ValidState(row.I("template"), sourceDefinition.I("Rare"), source)) throw new MotiveRequestException(Code("CONF_INVALID"));
                    exp = checked(exp + rules.RecycleExperience(sourceDefinition.I("Rare"), source.I("level"))); feedRows.Add(row);
                }
                plan = rules.Plan(definition.I("Rare"), oldLevel, data.I("exp"), data.I("break_level"), exp);
                recycled = rules.RecycleItems(plan.Excess);
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_LEVEL_UP"); var sourceName = "motive-level:" + id;
                foreach (var item in items) Spend(item.I("item_id"), item.I("count"), sourceName, reason, changes);
                if (plan.Money > 0) Spend(rules.CurrencyItem, plan.Money, sourceName, reason, changes);
                foreach (var row in feedRows)
                {
                    if (db.Execute("DELETE FROM qy_motive WHERE role=$p0 AND uid=$p1 AND owner=0", role, row.I("uid")) != 1) throw new ProtocolException("Motive material changed during upgrade");
                    var quantity = db.Query("SELECT COUNT(*) AS n FROM qy_motive WHERE role=$p0 AND template=$p1", role, row.I("template")).Single().I("n");
                    Audit(sourceName, row.I("template"), -1, quantity);
                }
                if (feeds.Length != 0) changes.Add(R("SC_MOTIVE_REMOVE_NTF", ("reason", reason), ("motive_uniq_ids", feeds)));
                data["level"] = plan.Level; data["exp"] = plan.Exp; data["motive_uniq_id"] = id; data["motive_id"] = selected.I("template");
                if (db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", data), role, id) != 1) throw new ProtocolException("Motive upgrade target disappeared");
                changes.Add(R("SC_MOTIVE_ADD_NTF", ("reason", reason), ("motive_elems", new[] { data })));
                foreach (var item in recycled) changes.AddRange(Grant(item.Item, item.Count, sourceName + ":recycle", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_LEVEL_UP_RECYCLE")));
                if (selected.I("owner") != 0) changes.AddRange(CharacterChanges(selected.I("owner")));
            });
            return [R("SC_MOTIVE_LEVEUP", ("result", 0), ("motive_uniq_id", id), ("old_level", oldLevel), ("new_level", plan!.Level), ("exp", plan.Exp), ("recycle_items", recycled.Select(i => Of(("item_id", i.Item), ("count", i.Count))).ToArray())), .. Batch(changes)];
        }
        catch (MotiveRequestException e) { return [Reply(e.Result)]; }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
        catch (ProtocolException) { return [Reply(Code("CONF_INVALID"))]; }
    }
}
