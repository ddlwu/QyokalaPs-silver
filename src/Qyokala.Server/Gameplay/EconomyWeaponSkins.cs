using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private long[] AvailableMotiveSkins() => content.Systems.MotiveSkins.Values.Where(s => Definitions.Motives.ContainsKey(s.I("MotiveID"))).Select(s => s.I("ID")).Order().ToArray();
    private void GrantMotiveSkins(List<Envelope> changes)
    {
        var added = AvailableMotiveSkins().Where(id => db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'motive_skin',$p1)", role, id) == 1).ToArray();
        if (added.Length != 0) changes.Add(R("SC_MOTIVE_SKIN_UNLOCK_NTF", ("unlocked_skin_ids", added)));
    }
    private List<Envelope>? WeaponSkins(string name, Message request)
    {
        if (name != "CS_MOTIVE_CHANGE_SKIN_REQ") return null;
        var uid = request.I("motive_uniq_id"); var selected = request.I("skin_id");
        Envelope Reply(int result) => R("SC_MOTIVE_CHANGE_SKIN_RSP", ("result", result), ("motive_uniq_id", uid), ("skin_id", selected));
        var row = db.Query("SELECT template,data FROM qy_motive WHERE role=$p0 AND uid=$p1", role, uid).FirstOrDefault();
        if (row == null) return [Reply(Invalid)];
        var data = catalog.Decode("msg.CmdMotiveData", row.Bytes("data"));
        if (selected != 0)
        {
            if (!content.Systems.MotiveSkins.TryGetValue(selected, out var skin) || skin.I("MotiveID") != row.I("template")) return [Reply(Invalid)];
            var definition = Definitions.Motives[row.I("template")];
            var breakSkin = selected == definition.I("BreakSkinID");
            var threshold = long.Parse(Definitions.Tables.Rows("p_motiveconstconfig").Single(r => r.Text("Key") == "SkinRewardBreakLevel").Text("Value"), CultureInfo.InvariantCulture);
            if (breakSkin ? data.I("break_level") < threshold : !HasUnlock("motive_skin", selected)) return [Reply(Invalid)];
        }
        data["skin_id"] = selected;
        db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", data), role, uid);
        return [Reply(0)];
    }
}
