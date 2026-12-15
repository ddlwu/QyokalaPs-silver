using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private int MotiveCode(string name) => catalog.Code("ENM_TEXT_MOTIVE_" + name);
    private Message OwnedMotive(long id, bool material = false)
    {
        var row = db.Query("SELECT uid,template,owner,data FROM qy_motive WHERE role=$p0 AND uid=$p1", role, id).SingleOrDefault();
        if (row == null) throw new MotiveRequestException(MotiveCode("UID_INVALID"));
        var state = catalog.Decode("msg.CmdMotiveData", row.Bytes("data"));
        if (!Definitions.Motives.TryGetValue(row.I("template"), out var definition) || !content.MotiveProgression.ValidState(row.I("template"), definition.I("Rare"), state)) throw new MotiveRequestException(MotiveCode("CONF_INVALID"));
        if (material)
        {
            if (row.I("owner") != 0) throw new MotiveRequestException(MotiveCode("EQUIPED"));
            if (state.I("lock_state") != 0) throw new MotiveRequestException(MotiveCode("LOCKED"));
            if (definition.I("MotiveType") == content.MotiveProgression.SouvenirType) throw new MotiveRequestException(MotiveCode("SOUVENIR_CANNOT_COST"));
        }
        row["state"] = state; row["definition"] = definition;
        return row;
    }
    private void StoreMotive(Message row, int reason, List<Envelope> changes)
    {
        var state = row.Child("state"); state["motive_uniq_id"] = row.I("uid"); state["motive_id"] = row.I("template");
        if (db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", state), role, row.I("uid")) != 1) throw new ProtocolException("Motive changed during progression");
        changes.Add(R("SC_MOTIVE_ADD_NTF", ("reason", reason), ("motive_elems", new[] { state })));
        if (row.I("owner") != 0) changes.AddRange(CharacterChanges(row.I("owner")));
    }
    private void ConsumeMotives(Message[] rows, string source, int reason, List<Envelope> changes)
    {
        foreach (var row in rows)
        {
            if (db.Execute("DELETE FROM qy_motive WHERE role=$p0 AND uid=$p1 AND owner=0", role, row.I("uid")) != 1) throw new ProtocolException("Motive material changed during progression");
            Audit(source, row.I("template"), -1, db.Query("SELECT COUNT(*) AS n FROM qy_motive WHERE role=$p0 AND template=$p1", role, row.I("template")).Single().I("n"));
        }
        if (rows.Length != 0) changes.Add(R("SC_MOTIVE_REMOVE_NTF", ("reason", reason), ("motive_uniq_ids", rows.Select(r => r.I("uid")).ToArray())));
    }
    private List<Envelope> MotiveRefine(Message request)
    {
        var id = request.I("motive_uniq_id"); var ids = request.Numbers("refine_motive_uniq_ids");
        Envelope Reply(int result) => R("SC_MOTIVE_REFINEUP", ("result", result), ("motive_uniq_id", id));
        if (ids.Length is < 1 or > 50) return [Reply(Invalid)];
        if (ids.Distinct().Count() != ids.Length) return [Reply(MotiveCode("REPEAT"))];
        if (ids.Contains(id)) return [Reply(MotiveCode("LEVELUP_USE_SELF"))];
        List<Envelope> changes = []; long old = 0, next = 0;
        try
        {
            db.Atomic(() =>
            {
                var target = OwnedMotive(id); var state = target.Child("state"); old = state.I("refine");
                var cap = content.MotiveProgression.RefineCaps[target.I("template")];
                if (old >= cap) throw new MotiveRequestException(MotiveCode("REFINE_MAX"));
                var materials = ids.Select(uid => OwnedMotive(uid, true)).ToArray();
                if (materials.Any(m => m.I("template") != target.I("template"))) throw new MotiveRequestException(MotiveCode("LEVELUP_ITEM_INVALID"));
                next = old; List<Message> consumed = [];
                foreach (var material in materials)
                {
                    if (next >= cap) break;
                    next = Math.Min(cap, checked(next + material.Child("state").I("refine"))); consumed.Add(material);
                }
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_REFINE_UP");
                ConsumeMotives(consumed.ToArray(), "motive-refine:" + id, reason, changes);
                state["refine"] = next; StoreMotive(target, reason, changes);
            });
            return [R("SC_MOTIVE_REFINEUP", ("result", 0), ("motive_uniq_id", id), ("old_refine", old), ("current_refine", next)), .. Batch(changes)];
        }
        catch (MotiveRequestException e) { return [Reply(e.Result)]; }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
        catch (ProtocolException) { return [Reply(MotiveCode("CONF_INVALID"))]; }
    }
    private List<Envelope> MotiveBreak(Message request)
    {
        var id = request.I("motive_uniq_id"); var rules = content.MotiveProgression;
        Envelope Reply(int result) => R("SC_MOTIVE_BREAK", ("result", result), ("motive_uniq_id", id));
        List<Envelope> changes = []; long old = 0;
        try
        {
            db.Atomic(() =>
            {
                var target = OwnedMotive(id); var state = target.Child("state"); var definition = target.Child("definition"); old = state.I("break_level");
                var template = definition.I("BreakTemplateID");
                if (old >= rules.BreakCaps[template]) throw new MotiveRequestException(MotiveCode("BREAK_REACHED_MAX"));
                if (state.I("level") != rules.Caps[old]) throw new MotiveRequestException(MotiveCode("NEED_LEVEL_UP"));
                // The matching client checks the row keyed by the current break tier.
                if (!rules.BreakWorldLevels.TryGetValue(old, out var world) || LevelData().I("world_level_max") < world) throw new MotiveRequestException(MotiveCode("BREAK_NEED_WORLD_LEVEL"));
                if (!rules.BreakCosts.TryGetValue((template, old), out var cost) || rules.Profile(target.I("template"), state.I("level"), old + 1, state.I("refine")) == null) throw new MotiveRequestException(MotiveCode("CONF_INVALID"));
                var ids = cost.Numbers("CostItemID"); var counts = cost.Numbers("CostItemCount");
                var totals = ids.Select((item, n) => (Item: item, Count: counts[n])).GroupBy(i => i.Item).Select(g => (Item: g.Key, Count: g.Sum(i => i.Count))).ToArray();
                var currency = Definitions.Money[rules.Constants["BreakUpCurrencyID"]].I("ItemID");
                if (totals.Any(i => OwnedQuantity(i.Item) < i.Count)) throw new MotiveRequestException(MotiveCode("BREAK_ITEM_NOT_ENOUGH"));
                if (OwnedQuantity(currency) < cost.I("CostCurrency")) throw new MotiveRequestException(MotiveCode("BREAK_MONEY_NOT_ENOUGH"));
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_MOTIVE_BREAK");
                foreach (var item in totals) Spend(item.Item, item.Count, "motive-break:" + id, reason, changes);
                if (cost.I("CostCurrency") > 0) Spend(currency, cost.I("CostCurrency"), "motive-break:" + id, reason, changes);
                state["break_level"] = old + 1;
                if (old + 1 >= rules.Constants["SkinRewardBreakLevel"] && definition.I("BreakSkinID") > 0)
                {
                    var skin = definition.I("BreakSkinID");
                    if (!content.Systems.MotiveSkins.TryGetValue(skin, out var skinRow) || skinRow.I("MotiveID") != target.I("template")) throw new ProtocolException("Authored Motive breakthrough skin is unavailable");
                    state["skin_id"] = skin;
                }
                StoreMotive(target, reason, changes);
            });
            return [R("SC_MOTIVE_BREAK", ("result", 0), ("motive_uniq_id", id), ("old_break_level", old), ("new_break_level", old + 1)), .. Batch(changes)];
        }
        catch (MotiveRequestException e) { return [Reply(e.Result)]; }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
        catch (ProtocolException) { return [Reply(MotiveCode("CONF_INVALID"))]; }
    }
    private List<Envelope> MotiveDecompose(Message request)
    {
        var ids = request.Numbers("motive_uniq_ids");
        Envelope Reply(int result) => R("SC_MOTIVE_DECOMPOSE", ("result", result));
        if (ids.Length is < 1 or > 50) return [Reply(Invalid)];
        if (ids.Distinct().Count() != ids.Length) return [Reply(MotiveCode("REPEAT"))];
        List<Envelope> changes = []; (long Item, long Count)[] recycled = [];
        try
        {
            db.Atomic(() =>
            {
                var materials = ids.Select(uid => OwnedMotive(uid)).ToArray(); long exp = 0;
                foreach (var material in materials)
                {
                    var state = material.Child("state"); var rare = material.Child("definition").I("Rare");
                    if (material.Child("definition").I("MotiveType") == content.MotiveProgression.SouvenirType) throw new MotiveRequestException(MotiveCode("DECOMPOSE_SOUVENIR"));
                    if (material.I("owner") != 0) throw new MotiveRequestException(MotiveCode("EQUIPED"));
                    if (state.I("lock_state") != 0) throw new MotiveRequestException(MotiveCode("LOCKED"));
                    if (rare >= 5) throw new MotiveRequestException(MotiveCode("DECOMPOSE_SSR"));
                    // Conservative native-error guard until developed-card settlement is observed.
                    if (state.I("level") != 1 || state.I("exp") != 0 || state.I("break_level") != 0 || state.I("refine") != 1) throw new MotiveRequestException(MotiveCode("DECOMPOSE_DEVELOPED"));
                    exp = checked(exp + content.MotiveProgression.RecycleExperience(rare, 1));
                }
                recycled = content.MotiveProgression.DecomposeItems(exp);
                var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_DECOMPOSE_MOTIVES");
                ConsumeMotives(materials, "motive-decompose", reason, changes);
                foreach (var item in recycled) changes.AddRange(Grant(item.Item, item.Count, "motive-decompose:recycle", reason));
            });
            return [R("SC_MOTIVE_DECOMPOSE", ("result", 0), ("recycle_items", recycled.Select(i => Of(("item_id", i.Item), ("count", i.Count))).ToArray())), .. Batch(changes)];
        }
        catch (MotiveRequestException e) { return [Reply(e.Result)]; }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
        catch (ProtocolException) { return [Reply(MotiveCode("CONF_INVALID"))]; }
    }
}
