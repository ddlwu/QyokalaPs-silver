using System.Text.Json;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private string ParallelResumeKey => "parallel_resume_" + Role;
    private bool CanResumeParallel(long source, long target)
    {
        var raw = db.Setting(ParallelResumeKey); if (raw.Length == 0) return false;
        if (raw.Length > 8192) throw new ProtocolException("Parallel resume permission exceeds bound");
        var saved = Message.Json(raw); var quests = saved.Rows("quests");
        if (!saved.Keys.ToHashSet().SetEquals(["world", "parallel", "quests"]) || quests.Length is < 1 or > 32 ||
            !content.Travel.LoadableMaps.Contains(saved.I("world")) || !content.Travel.LoadableMaps.Contains(saved.I("parallel")) ||
            content.Maps[saved.I("world")].I("WorldType") != E("EnmMapType", "ENM_MAP_WORLD") || content.Maps[saved.I("parallel")].I("WorldType") != E("EnmMapType", "ENM_MAP_PARALLEL_WORLD") ||
            quests.Any(q => !q.Keys.ToHashSet().SetEquals(["type", "task"]) || !content.Tasks.ContainsKey((q.I("type"), q.I("task")))))
            throw new ProtocolException("Parallel resume permission has invalid identities");
        if (source != saved.I("world") || target != saved.I("parallel")) return false;
        var active = Quests.UnfinishedWorkInMap(target).Select(q => (q.I("type"), q.I("task"))).ToHashSet();
        return quests.Any(q => active.Contains((q.I("type"), q.I("task"))));
    }
    private void RecordParallelResume(long source, long target)
    {
        var quests = Quests.UnfinishedWorkInMap(source);
        if (quests.Length is < 1 or > 32) return;
        db.SetSetting(ParallelResumeKey, JsonSerializer.SerializeToUtf8Bytes(Of(("world", target), ("parallel", source), ("quests", quests))));
    }
}
