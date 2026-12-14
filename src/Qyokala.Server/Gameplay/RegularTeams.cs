using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private Message? SavedTeam(long id)
    {
        var bytes = db.Query("SELECT data FROM qy_saved_team WHERE role=$p0 AND id=$p1", Role, id).FirstOrDefault()?.Bytes("data");
        if (bytes == null) return null;
        if (bytes.Length > 65536) throw new ProtocolException("Stored team exceeds bounds");
        var team = catalog.Decode("msg.TeamData", bytes); ValidateTeam(team);
        if (team.I("team_id") != id) throw new ProtocolException("Stored team identity differs");
        return team;
    }
    private Message[] SavedTeams() => db.Query("SELECT id FROM qy_saved_team WHERE role=$p0 ORDER BY id", Role).Select(r => SavedTeam(r.I("id"))!).ToArray();
    private Message[] TeamAttributes(Message team) => team.Rows("member_data").Select(member => Of(("inst_id", member.I("inst_id")), ("attrib_data", economy.Attributes(member.I("inst_id")) ?? throw new ProtocolException("Selected team attributes unavailable")))).ToArray();
    private Envelope TeamsReply() => R("SC_CHARACTER_TEAMS", ("result", 0), ("teams", SavedTeams()), ("cur_team", CurrentTeam()));
    private void SaveTeam(Message team, long? activeSlot)
    {
        var bytes = catalog.Encode("msg.TeamData", team);
        db.Execute("INSERT INTO qy_saved_team VALUES($p0,$p1,$p2) ON CONFLICT(role,id) DO UPDATE SET data=excluded.data", Role, team.I("team_id"), bytes);
        if (activeSlot != null) db.Execute("UPDATE qy_team SET data=$p0,active_slot=$p1 WHERE role=$p2", bytes, activeSlot.Value, Role);
    }
    private List<Envelope>? RegularTeams(string name, Message request)
    {
        if (name == "CS_CHARACTER_TEAMS") return [TeamsReply()];
        if (name == "CS_CHARACTER_SWITCH_MEMBER")
        {
            var slot = request.I("member_slot"); var current = Team();
            var valid = phase == "entered" && activeTemporaryTeam == null && current.Data.Rows("member_data").Any(m => m.I("member_slot_id") == slot);
            if (valid) db.Execute("UPDATE qy_team SET active_slot=$p0 WHERE role=$p1", slot, Role);
            return [R("SC_CHARACTER_SWITCH_MEMBER", ("result", valid ? 0 : Invalid), ("member_slot", slot))];
        }
        if (name == "CS_CHARACTER_SWITCH_TEAM")
        {
            var id = request.I("team_id"); var team = SavedTeam(id);
            if (phase != "entered" || activeTemporaryTeam != null || team == null) return [R("SC_CHARACTER_SWITCH_TEAM", ("result", Invalid), ("team_id", id))];
            var current = Team(); var slot = current.Data.I("team_id") == id ? current.Slot : team.Rows("member_data")[0].I("member_slot_id");
            var attributes = TeamAttributes(team); SaveTeam(team, slot);
            return [R("SC_CHARACTER_SWITCH_TEAM", ("result", 0), ("team_id", id), ("using_member_slot", slot), ("attrib_data", attributes)), TeamsReply()];
        }
        if (name is not ("CS_CHARACTER_UPDATE_TEAM" or "CS_CHARACTER_UPDATE_TEAM_NAME" or "CS_SWITCH_MAIN_CHARACTER")) return null;
        var response = name == "CS_SWITCH_MAIN_CHARACTER" ? "SC_SWITCH_MAIN_CHARACTER" : "SC_CHARACTER_UPDATE_TEAM";
        if (name == "CS_SWITCH_MAIN_CHARACTER" && (phase != "entered" || activeTemporaryTeam != null)) return [R(response, ("result", Invalid))];
        var updated = name == "CS_CHARACTER_UPDATE_TEAM_NAME" ? SavedTeam(request.I("team_id")) : request.Child("team_data").Copy();
        if (updated == null) return [R(response, ("result", Invalid))];
        var previous = SavedTeam(updated.I("team_id"));
        if (name == "CS_CHARACTER_UPDATE_TEAM_NAME")
        {
            var title = request.Bytes("name");
            try { _ = new UTF8Encoding(false, true).GetString(title); } catch (DecoderFallbackException) { return [R(response, ("result", Invalid))]; }
            if (title.Length is < 1 or > 128 || title.Contains((byte)0)) return [R(response, ("result", Invalid))];
            updated["name"] = title;
        }
        else updated["name"] = previous?.Bytes("name") ?? Encoding.UTF8.GetBytes("Team " + updated.I("team_id"));
        try { ValidateTeam(updated); } catch (ProtocolException) { return [R(response, ("result", Invalid))]; }
        var active = Team(); long? selected = updated.I("team_id") == active.Data.I("team_id") ? active.Slot : null;
        if (selected != null && !updated.Rows("member_data").Any(m => m.I("member_slot_id") == selected)) selected = updated.Rows("member_data")[0].I("member_slot_id");
        if (name == "CS_SWITCH_MAIN_CHARACTER")
        {
            selected = request.I("using_member_slot");
            if (updated.I("team_id") != active.Data.I("team_id") || !updated.Rows("member_data").Any(m => m.I("member_slot_id") == selected && m.I("character_id") == content.Male))
                return [R(response, ("result", Invalid))];
        }
        var attributesForActive = selected != null && activeTemporaryTeam == null ? TeamAttributes(updated) : [];
        SaveTeam(updated, selected);
        return [R(response, ("result", 0), ("team_data", updated), ("using_member_slot", selected ?? 0), ("attrib_data", attributesForActive)), TeamsReply()];
    }
}
