using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class ResponseFlowChecks
{
    private sealed class RollbackProbe : Exception;
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var forbidden = catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
        foreach (var pair in catalog.Responses.Pairs.Values)
        {
            var reply = catalog.Responses.Reject(pair.Request, new(), forbidden)!;
            var decoded = catalog.Decode(reply);
            check(reply.Command == catalog.Ids[pair.Response] && pair.StatusFields.All(f => decoded.I(f) == forbidden) && decoded.Keys.All(pair.StatusFields.Contains),
                "Native unavailable response is schema-valid, nonzero, and has no fabricated progress: " + pair.Request);
        }
        check(catalog.Responses.Pairs["CS_REQ_ABYSS_INFO"].Response == "SC_RES_ABYSS_INFO" && catalog.Ids["SC_RES_ABYSS_INFO"] == 22101,
            "Recovered Abyss handler receives its exact native 22101 response instead of the nonexistent SC_REQ name");
        check(catalog.Responses.Reject("CS_LOCATION_SYNC", new(), forbidden) == null && catalog.Responses.Reject("UNKNOWN_REQUEST", new(), forbidden) == null,
            "Notifications and unknown contracts are not assigned invented response commands");
        var noSuccess = false; try { catalog.Responses.Reject("CS_REQ_ABYSS_INFO", new(), 0); } catch (ArgumentException) { noSuccess = true; }
        check(noSuccess, "An unavailable fallback cannot report successful completion");
        var entry = catalog.Responses.Reject("CS_REQ_ABYSS_ENTER", Of(("abyss_id", 12345), ("layer", 9), ("room", 8)), forbidden)!;
        check(catalog.Decode(entry).Keys.All(k => k is "result" or "ret"), "Abyss failure does not invent an active challenge snapshot or an unrecognized response field");
        using var db = new ProfileStore(Path.Combine(temp, "response-flows.sqlite3"), Path.Combine(data, "schema.sql"));
        List<(string Kind, Message Data)> diagnostics = [];
        var app = new GameApplication(catalog, db, content, 44, 32014, (kind, fields) => diagnostics.Add((kind, fields)));
        List<Envelope>? Call(string name, Message request)
        {
            var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)));
        }
        Call("CS_ACCOUNT_LOGIN", new());
        var login = catalog.Decode(Call("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))![0]); var map = login.I("map_id");
        Call("CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", map)));
        Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", map)));
        var before = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
        var wallet = JsonSerializer.Serialize(new Economy(catalog, db, content, GameApplication.Role).Wallet());
        foreach (var name in new[] { "CS_REQ_ABYSS_ENTER", "CS_REQ_ABYSS_ENTER_ALREADY", "CS_REQ_ABYSS_FINISH", "CS_REQ_ABYSS_PROGRESS_UPDATE", "CS_REQ_ABYSS_STAR_AWARD", "CS_HOUSE_INFO_REQ", "CS_HOUSE_SHOP_INFO_REQ", "CS_HOUSE_BUTLER_INFO_REQ", "CS_HOUSE_INTERIOR_DATA_REQ", "CS_BATTLE_PASS_DATA", "CS_NEWSPAPER_PUBLISH_REQ", "CS_VEHICLE_CHANGE_REQ", "CS_WANTED_ADVENTURE_REQ" })
        {
            var result = Call(name, new())!; var pair = catalog.Responses.Pairs[name];
            var legacyRead = content.Contracts.Child("reads").ContainsKey(name) || content.Contracts.Child("pairs").ContainsKey(name);
            check(result.Count == 1 && result[0].Command == catalog.Ids[pair.Response] && pair.StatusFields.All(f => catalog.Decode(result[0]).I(f) == (legacyRead ? 0 : forbidden)),
                (legacyRead ? "Existing initialization contract remains compatible: " : "Unavailable chained activity retires its native query with an explicit error: ") + name);
            check(catalog.Decode(Call("CS_CHARACTER_CUR_TEAM_REQ", new())![0]).I("result") == 0,
                "Normal gameplay queries remain usable after rejecting: " + name);
        }
        check(before == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")) && wallet == JsonSerializer.Serialize(new Economy(catalog, db, content, GameApplication.Role).Wallet()),
            "Unavailable activity chains preserve quest progress and balances");
        check(diagnostics.Any(d => d.Kind == "APPLICATION_UNSUPPORTED" && d.Data.Text("request_command") == "CS_REQ_ABYSS_ENTER" && d.Data.Text("response_command") == "SC_RES_ABYSS_ENTER"),
            "Diagnostics identify both sides of an unsupported native request");
        check(app.Quests.Handle("UNRELATED_REQUEST", Of(("task_id", new long[] { 1, 2 }), ("task_type", new Message()))) == null,
            "Quest dispatch checks command ownership before touching fields from unrelated feature packets");
        var emptyQueries = catalog.Commands.Values.Where(c => c.Name.StartsWith("CS_", StringComparison.Ordinal) && c.Type != null && catalog.Messages[c.Type].Field.Count == 0).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
        List<string> unresolved = []; List<string> errors = [];
        foreach (var query in emptyQueries)
        {
            try
            {
                db.Atomic(() =>
                {
                    var probe = new GameApplication(catalog, db, content, 45, 32014);
                    List<Envelope>? Send(string name, Message request)
                    {
                        var id = catalog.Ids[name]; return probe.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)));
                    }
                    Send("CS_ACCOUNT_LOGIN", new());
                    var role = catalog.Decode(Send("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))![0]);
                    Send("CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", role.I("map_id"))));
                    Send("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", role.I("map_id"))));
                    var replies = Send(query.Name, new());
                    if (replies is not { Count: > 0 })
                    {
                        unresolved.Add(query.Name);
                        check(!catalog.Responses.Pairs.ContainsKey(query.Name), "A valid empty request with a known status response cannot silently disappear: " + query.Name);
                    }
                    else
                        check(replies.All(r => catalog.Commands[r.Command].Name.StartsWith("SC_", StringComparison.Ordinal) && catalog.Decode(r) != null), "Valid empty menu initialization produces decodable native replies: " + query.Name);
                    throw new RollbackProbe();
                });
            }
            catch (RollbackProbe) { }
            catch (Exception e) { errors.Add(query.Name + ": " + e.GetType().Name + ": " + e.Message); }
        }
        check(errors.Count == 0, "Native empty-query dispatcher sweep has no exceptions: " + string.Join("; ", errors));
        Console.WriteLine($"Flow audit: {catalog.Responses.Pairs.Count} native status contracts; {emptyQueries.Length} valid empty-query chains; unresolved/no-status empty queries: {string.Join(", ", unresolved)}.");
        check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Chained request probes keep the disposable save healthy");
    }
}
