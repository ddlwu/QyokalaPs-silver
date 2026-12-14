using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    // Server-owned transient IDs, not official content identifiers or game offsets.
    private static long nextTemporaryInstance = 4_000_000_000;
    private readonly Dictionary<long, Message> temporaryCharacters = [];
    private Message? activeTemporaryTeam;

    private List<Envelope>? TeamTransition(string name, Message request)
    {
        if (name == "CS_CHARACTER_SWITCH_MEMBER" && activeTemporaryTeam != null)
        {
            var slot = request.I("member_slot");
            if (phase != "entered" || !activeTemporaryTeam.Child("team_data").Rows("member_data").Any(member => member.I("member_slot_id") == slot)) return [R("SC_CHARACTER_SWITCH_MEMBER", ("result", Invalid))];
            var reply = R("SC_CHARACTER_SWITCH_MEMBER", ("result", 0), ("member_slot", slot));
            activeTemporaryTeam["using_member_slot"] = slot;
            return [reply];
        }
        if (name == "CS_TMP_CHARACTER_LIST_REQ") return [R("SC_TMP_CHARACTER_LIST_RSP", ("result", 0), ("list", temporaryCharacters.Values.Select(row => row.Copy()).ToArray()))];
        if (name == "CS_CHARACTER_CUR_TEAM_REQ") return [R("SC_CHARACTER_CUR_TEAM_RSP", ("result", 0), ("cur_team", CurrentTeam()))];
        if (name is not ("CS_SET_TMP_TEAM_REQ" or "CS_CHARACTER_TMP_TEAM_QUERY")) return null;
        var error = catalog.Code("ENM_TEXT_CHARACTER_TEAM_CANNOT_SWITCH_NOW");
        var teamType = request.I("team_type");
        if (name == "CS_CHARACTER_TMP_TEAM_QUERY")
        {
            var sources = request.Rows("team_src");
            if (activeTemporaryTeam != null && sources.Length is > 0 and <= 128 && teamType == activeTemporaryTeam.I("team_type") && sources.All(row => SameTeamSource(row, activeTemporaryTeam.Child("team_src"))))
                return [R("SC_CHARACTER_TMP_TEAM_QUERY", ("result", 0), ("team_type", teamType), ("tmp_team_data", new[] { Of(("team_src", activeTemporaryTeam.Child("team_src").Copy()), ("team_data", activeTemporaryTeam.Child("team_data").Copy())) }))];
            return [R("SC_CHARACTER_TMP_TEAM_QUERY", ("result", error), ("team_type", teamType))];
        }
        var source = request.Child("team_src");
        var none = E("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE");
        if (teamType == none && source.U("src") == 0 && source.U("src_ext") == 0)
        {
            var (data, slot) = Team();
            var normal = Of(("team_type", none), ("team_src", new Message()), ("using_member_slot", slot), ("team_data", data));
            var replies = new List<Envelope> { R("SC_SET_TMP_TEAM_RSP", ("result", 0), ("team_type", none), ("team_src", new Message()), ("cur_team", normal)) };
            if (temporaryCharacters.Count != 0) replies.Add(R("SC_TMP_CHARACTER_DEL_NTF", ("list", temporaryCharacters.Keys.ToArray())));
            activeTemporaryTeam = null; temporaryCharacters.Clear(); normalTeam = normal.Copy();
            return replies;
        }
        if (phase != "entered" || teamType != E("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_WORLD")) return RejectTemporaryTeam(request, error, "Team type or session phase is not supported");
        var definition = content.TemporaryCharacters.WorldSources.SingleOrDefault(row => row.U("src") == source.U("src") && row.U("src_ext") == source.U("src_ext"));
        if (definition == null || content.Maps[map].I("WorldID") != definition.I("world_id")) return RejectTemporaryTeam(request, error, "No matching verified source for this map");
        var quest = Quests.Data(definition.I("task_type"), definition.I("task_id"));
        var step = quest?.Data.Child("current_step").I("step_id") ?? 0;
        // The client queues the outgoing source after the removal step advances.
        // Only its immediate authored successor is accepted, before a new source wins.
        var queuedTransition = definition.Numbers("transition_steps").Contains(step) &&
            (activeTemporaryTeam == null || SameTeamSource(source, activeTemporaryTeam.Child("team_src")));
        if (quest == null || quest.Value.Finished || !definition.Numbers("valid_steps").Contains(step) && !queuedTransition) return RejectTemporaryTeam(request, error, "The source is outside its active story interval");
        if (activeTemporaryTeam != null && activeTemporaryTeam.I("team_type") == teamType && SameTeamSource(source, activeTemporaryTeam.Child("team_src")))
            return [R("SC_SET_TMP_TEAM_RSP", ("result", 0), ("team_type", teamType), ("team_src", source.Copy()), ("cur_team", activeTemporaryTeam.Copy()))];

        var team = content.TemporaryCharacters.Teams[definition.I("team_id")];
        var members = new List<Message>(); var characters = new List<Message>(); var attributes = new List<Message>(); var liquids = new List<Message>();
        var constants = content.Tables.Rows("p_characterconstconfig").ToDictionary(row => row.Text("Key"), row => row.I("Value"));
        foreach (var templateId in team.Numbers("TmpCharacters"))
        {
            var template = content.TemporaryCharacters.Characters[templateId]; var characterId = template.I("CharacterID");
            if (characterId == constants["MaleMainCharacterID"] || characterId == constants["FemaleMainCharacterID"])
                characterId = template.I("GenderAdaptiveType") switch { 1 => content.Male, 2 => constants["FemaleMainCharacterID"], _ => characterId };
            if (!content.TemporaryCharacters.Profiles.TryGetValue((templateId, characterId), out var profile)) return RejectTemporaryTeam(request, error, "Verified training attributes are unavailable");
            var instance = Interlocked.Increment(ref nextTemporaryInstance);
            if (instance <= 0 || db.Query("SELECT instance FROM qy_character WHERE instance=$p0", instance).Length != 0) throw new ProtocolException("Temporary instance ID collision");
            var copy = profile.Select(row => row.Copy()).ToArray();
            members.Add(Of(("member_slot_id", members.Count + 1), ("inst_id", instance), ("character_id", characterId)));
            characters.Add(Of(("inst_id", instance), ("tmp_character_id", templateId), ("source", E("EnmTmpCharacterSource", "ENM_TMP_CHARA_SOURCE_TMP_TEAM")), ("attrib_data", copy)));
            attributes.Add(Of(("inst_id", instance), ("attrib_data", copy)));
            liquids.Add(Of(("chara_uid", instance), ("value", 0)));
        }
        var selected = team.I("SelectMainCharacter") == 1 ? members.FindIndex(member => member.I("character_id") == content.Male) + 1 : 1;
        if (selected <= 0) return RejectTemporaryTeam(request, error, "Requested main character is absent from the verified team");
        var current = Of(("team_type", teamType), ("team_src", source.Copy()), ("using_member_slot", selected),
            ("team_data", Of(("team_id", team.I("ID")), ("member_data", members))), ("attrib_data", attributes), ("character_temporary_liquid", liquids));
        var output = new List<Envelope> { R("SC_TMP_CHARACTER_ADD_NTF", ("list", characters)), R("SC_SET_TMP_TEAM_RSP", ("result", 0), ("team_type", teamType), ("team_src", source.Copy()), ("cur_team", current)) };
        if (temporaryCharacters.Count != 0) output.Add(R("SC_TMP_CHARACTER_DEL_NTF", ("list", temporaryCharacters.Keys.ToArray())));
        temporaryCharacters.Clear(); foreach (var character in characters) temporaryCharacters.Add(character.I("inst_id"), character);
        activeTemporaryTeam = current;
        Diagnose("TEMP_TEAM_ACTIVATED", Of(("team_type", teamType), ("team_src", source.Copy()), ("team_id", team.I("ID")), ("members", members), ("using_member_slot", selected)));
        return output;
    }
    private static bool SameTeamSource(Message first, Message second) => first.U("src") == second.U("src") && first.U("src_ext") == second.U("src_ext");
    private List<Envelope> RejectTemporaryTeam(Message request, int error, string reason)
    {
        Diagnose("TEMP_TEAM_UNAVAILABLE", Of(("team_type", request.I("team_type")), ("team_src", request.Child("team_src").Copy()), ("reason", reason)));
        return [R("SC_SET_TMP_TEAM_RSP", ("result", error), ("team_type", request.I("team_type")), ("team_src", request.Child("team_src").Copy()))];
    }
}
