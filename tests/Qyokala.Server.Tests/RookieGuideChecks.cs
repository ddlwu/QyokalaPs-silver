using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class RookieGuideChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "rookie-guides.sqlite3");
        const long role = GameApplication.Role, guide = 1002;
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 100, 32014);
            Message Call(string name, Message request)
            {
                var command = catalog.Ids[name]; return catalog.Decode(app.Process(new(new() { [1] = 1, [2] = (ulong)command }, catalog.Encode(catalog.Type(command), request)))![0]);
            }
            Call("CS_ACCOUNT_LOGIN", new());
            var handler = new RookieGuides(catalog, db, content, role);
            var graphicGuideRequest = Of(("guide_id", new long[] { 1, 2 }));
            var graphicGuideCommand = catalog.Ids["CS_REQ_READ_GUIDE"];
            var decodedGraphicGuide = catalog.Decode(catalog.Type(graphicGuideCommand), catalog.Encode(catalog.Type(graphicGuideCommand), graphicGuideRequest));
            check(decodedGraphicGuide.Numbers("guide_id").SequenceEqual(new long[] { 1, 2 }) && handler.Handle("CS_REQ_READ_GUIDE", decodedGraphicGuide) == null,
                "Unrelated graphic-guide packets keep their repeated guide IDs and bypass the scalar rookie-guide handler");
            check(handler.Handle("UNRELATED_REQUEST", Of(("guide_id", new Message()))) == null,
                "Rookie guides do not inspect fields before claiming their own command");
            var start = content.Collectibles.Guides[guide].I("GuideID_PC");
            check(Call("CS_ROOKIE_GUIDE_STEP_START_REQ", Of(("guide_id", guide), ("step_id", start))).Child("guide_info").I("step_id") == start, "Guide start acknowledges the exact actual PC step");
            var completed = Call("CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ", Of(("guide_id", guide)));
            check(completed.I("result") == 0 && completed.Child("guide_info").I("step_id") == 0 && completed.Child("guide_info").Flag("is_guide_complete"), "Native omitted-step completion returns zero so its pending-report queue can acknowledge it");
            var lateStart = Call("CS_ROOKIE_GUIDE_STEP_START_REQ", Of(("guide_id", guide), ("step_id", start)));
            check(lateStart.Child("guide_info").I("step_id") == start && lateStart.Child("guide_info").Flag("is_guide_complete"), "Late repeated start is acknowledged without reopening a completed guide");
            var persisted = Call("CS_ROOKIE_GUIDE_INFOS_REQ", new()).Rows("guide_infos").Single();
            check(persisted.I("step_id") == 0 && persisted.Flag("is_guide_complete") && !persisted.Flag("is_step_start"), "Guide query retains canonical completed state instead of a late packet's step");
            var otherStep = content.Collectibles.GuideSteps[1001].First(s => !content.Collectibles.GuideSteps[guide].Contains(s));
            check(Call("CS_ROOKIE_GUIDE_STEP_START_REQ", Of(("guide_id", guide), ("step_id", otherStep))).I("result") != 0, "A different guide's step is rejected");
            check(Call("CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ", Of(("guide_id", uint.MaxValue))).I("result") != 0, "Unknown guide completion is rejected");
            var validIndices = Enumerable.Range(1, 3).Where(i => content.Collectibles.Guides[guide].I("EventType" + i) > 0).Select(i => (long)i).ToArray();
            var response = Call("CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ", Of(("guide_id", guide), ("index_completed", validIndices)));
            check(response.I("result") == 0 && response.Child("event_complete_info").Numbers("index_completed").SequenceEqual(validIndices), "Guide event report acknowledges its exact snapshot");
            check(Call("CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ", Of(("guide_id", guide), ("index_completed", new long[] { 0, 4 }))).I("result") != 0, "Guide event index is bounded by configured conditions");
            check(Call("CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ", Of(("guide_id", guide), ("index_completed", new long[] { validIndices[0], validIndices[0] }))).I("result") != 0, "Duplicate guide condition indices are rejected");
            var empty = Call("CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ", Of(("guide_id", guide), ("index_completed", Array.Empty<long>())));
            check(empty.Child("event_complete_info").Numbers("index_completed").Length == 0 && db.Query("SELECT COUNT(*) AS n FROM qy_guide_event WHERE role=$p0 AND guide=$p1", role, guide)[0].I("n") == validIndices.Length, "Old empty event snapshot is acknowledged without erasing committed conditions");
            check(db.Query("PRAGMA foreign_key_check").Length == 0, "Guide persistence foreign keys remain valid");
        }
        using (var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var handler = new RookieGuides(catalog, reopened, content, role);
            var snapshot = catalog.Decode(handler.Handle("CS_ROOKIE_GUIDE_INFOS_REQ", new())![0]);
            check(snapshot.Rows("guide_infos").Single().Flag("is_guide_complete") && snapshot.Rows("event_complete_infos").Length == 1, "Guide completion and event conditions survive save reopening");
        }
    }
}
