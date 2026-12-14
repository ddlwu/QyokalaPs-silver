using System.Security.Cryptography;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class ProfileCopyChecks
{
    public static void Run(string source, Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var before = SHA256.HashData(File.ReadAllBytes(source));
        var copy = Path.Combine(temp, "profile-upgrade.sqlite3"); File.Copy(source, copy, false);
        using (var db = new ProfileStore(copy, Path.Combine(data, "schema.sql")))
        {
            var oldMap = db.Query("SELECT map FROM qy_player WHERE id=$p0", GameApplication.Role).Single().I("map");
            var quests = db.Query("SELECT type,task,step,finished FROM offline_quest WHERE role=$p0 ORDER BY type,task", GameApplication.Role);
            var app = new GameApplication(catalog, db, content, 91, 32014);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Call("CS_ACCOUNT_LOGIN", new());
            var login = catalog.Decode(Call("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))[0]);
            check(login.I("result") == 0 && login.I("map_id") == oldMap, "Save-copy upgrade retains the user's committed map");
            Call("CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            var firstFinish = Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            check(catalog.Decode(firstFinish.Single(r => r.Command == catalog.Ids["SC_FIN_ENTER_MAP"])).I("result") == 0, "Upgraded saved city accepts normal map completion");
            var economy = new Economy(catalog, db, content, GameApplication.Role); var wallet = economy.Wallet();
            Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            check(wallet.Length == economy.Wallet().Length && wallet.All(w => economy.Balance(w.I("type")) == w.I("amount")), "Repeated city finish does not duplicate recovered quest rewards");
            check(quests.All(q => db.Query("SELECT step,finished FROM offline_quest WHERE role=$p0 AND type=$p1 AND task=$p2", GameApplication.Role, q.I("type"), q.I("task")).Any(after => after.I("step") == q.I("step") && after.I("finished") == q.I("finished"))), "Economy upgrade preserves the user's saved quest steps");
            check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Length == 0, "Upgraded save-copy SQLite integrity");
            check(economy.Characters().All(c => economy.Attributes(c.I("inst_id")) != null), "All owned characters in the saved profile have recovered attributes");
        }
        check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "Compatibility check leaves the original backup unchanged");
    }
}
