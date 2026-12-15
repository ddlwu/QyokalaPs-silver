using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Affinity
{
    private HashSet<long> Unlocked(long character, long level, string field) => Definitions.Levels.Where(p => p.Key.Character == character && p.Key.Level <= level).SelectMany(p => p.Value.Numbers(field)).ToHashSet();
    private void ValidateReads(Message data, long character)
    {
        var red = data.Child("red_point_info"); var stage = Definitions.Levels[(character, data.I("level"))].I("Stage");
        if (red.I("read_stage") < 0 || red.I("read_stage") > stage || data.I("assistant_pos") != 0 || data.I("cover_photo_id") != 0 ||
            data.Numbers("unlocked_memoir_photos").Length != 0 || data.Numbers("completed_date_task_ids").Length != 0 ||
            new[] { "completed_couple_action_ids", "read_memoir_photos", "read_memoir_events" }.Any(f => red.Numbers(f).Length != 0))
            throw new ProtocolException("Stored affinity progression contains unsupported or locked state");
        foreach (var (field, authored) in new[] { ("read_intel_ids", "UnlockIntel"), ("read_voice_ids", "UnlockVoices") })
        {
            var ids = red.Numbers(field);
            if (ids.Length > 4096 || ids.Distinct().Count() != ids.Length || !ids.All(Unlocked(character, data.I("level"), authored).Contains))
                throw new ProtocolException("Stored affinity read identity is not unlocked");
        }
    }
    private List<Envelope> MarkRead(string name, Message request)
    {
        var uid = request.I("char_uid"); var character = Character(uid).I("character"); var data = Read(uid); var red = data.Child("red_point_info");
        var result = Of(("result", 0), ("char_uid", uid));
        if (name == "CS_REQ_AFFINITY_READ_STAGE")
        {
            var stage = request.I("read_stage");
            if (stage < 0 || stage > Definitions.Levels[(character, data.I("level"))].I("Stage")) throw new ArgumentException("Affinity stage is not unlocked.");
            red["read_stage"] = Math.Max(stage, red.I("read_stage")); result["read_stage"] = red.I("read_stage");
        }
        else
        {
            var intel = name == "CS_REQ_AFFINITY_READ_INTEL"; var field = intel ? "read_intel_ids" : "read_voice_ids";
            var ids = request.Numbers(intel ? "intel_ids" : "voice_ids"); var allowed = Unlocked(character, data.I("level"), intel ? "UnlockIntel" : "UnlockVoices");
            if (ids.Length > 256 || ids.Distinct().Count() != ids.Length || !ids.All(allowed.Contains)) throw new ArgumentException("Affinity read identities are duplicated, locked or exceed bounds.");
            red[field] = red.Numbers(field).Concat(ids).Distinct().Order().Cast<object>().ToArray(); result[field] = red[field];
        }
        data["red_point_info"] = red; ValidateReads(data, character); Save(data);
        return [R(name.Replace("CS_REQ_", "SC_RES_", StringComparison.Ordinal), result)];
    }
}
