using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Google.Protobuf.Reflection;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Qyokala.Server;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using Qyokala.Server.Transport;
using static Qyokala.Server.Protocol.Message;
using F = Google.Protobuf.Reflection.FieldDescriptorProto;

var temp = Path.Combine(Path.GetTempPath(), "qyokala-csharp-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
var passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); passed++; }
void Reject(Action action, string name)
{
    try { action(); } catch (Exception e) when (e is ProtocolException or ArgumentException or OverflowException) { Check(true, name); return; }
    throw new Exception("FAIL: accepted " + name);
}
var data = Path.Combine(AppContext.BaseDirectory, "data"); var catalog = new Catalog(Path.Combine(data, "protocol")); var content = new Content(data);
var fixture = Message.Json(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/migration.json")));
byte[] Hex(Message row, string key) => Convert.FromHexString(row.Text(key));
string Canonical(string type, Message message)
{
    var result = new SortedDictionary<string, object>(StringComparer.Ordinal);
    foreach (var f in catalog.Messages[type.TrimStart('.')].Field)
    {
        if (!message.TryGetValue(f.Name, out var v) || f.Name is "timestamp" or "send_time" or "last_msg_time") continue;
        object Normalize(object value) => f.Type == F.Types.Type.Message ? Canonical(f.TypeName, (Message)value) : f.Type == F.Types.Type.Bytes ? Convert.ToHexString((byte[])value) : value;
        if (f.Label == F.Types.Label.Repeated) { var list = message.List(f.Name); if (list.Length != 0) result[f.Name] = list.Select(Normalize).ToArray(); }
        else
        {
            var isDefault = f.Type switch { F.Types.Type.Message => false, F.Types.Type.Bytes => ((byte[])v).Length == 0, F.Types.Type.String => ((string)v).Length == 0, F.Types.Type.Bool => !Convert.ToBoolean(v), _ => Convert.ToDouble(v) == 0 };
            if (!isDefault || f.HasOneofIndex) result[f.Name] = Normalize(v);
        }
    }
    return JsonSerializer.Serialize(result);
}
try
{
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] == "--economy-only") continue;
        if (args[i] is not ("--battle-fixtures" or "--profile-fixture") || ++i >= args.Length) throw new ArgumentException("Tests accept --economy-only, --battle-fixtures <local-file>, and --profile-fixture <SQLite-backup>");
    }
    EconomyChecks.Run(catalog, content, data, temp, Check);
    MotiveGrowthChecks.Run(catalog, content, data, temp, Check);
    MotiveOperationChecks.Run(catalog, content, data, temp, Check);
    BulkGrantChecks.Run(catalog, content, data, temp, Check);
    SystemsChecks.Run(catalog, content, data, temp, Check);
    GachaChecks.Run(catalog, content, data, temp, Check);
    GachaOverflowChecks.Run(catalog, content, data, temp, Check);
    EnergyChecks.Run(catalog, content, data, temp, Check);
    CollectibleChecks.Run(catalog, content, data, temp, Check);
    QuestServerActionChecks.Run(catalog, content, data, temp, Check);
    QuestContinuationChecks.Run(catalog, content, data, temp, Check);
    AffinityChecks.Run(catalog, content, data, temp, Check);
    RookieGuideChecks.Run(catalog, content, data, temp, Check);
    GraphicGuideChecks.Run(catalog, content, data, temp, Check);
    MenuChecks.Run(catalog, content, data, temp, Check);
    EventMenuChecks.Run(catalog, content, data, temp, Check);
    WorldMechanicsChecks.Run(catalog, content, data, temp, Check);
    ParallelExitChecks.Run(catalog, content, data, temp, Check);
    ExposureChecks.Run(catalog, content, data, temp, Check);
    StorageConcurrencyChecks.Run(data, temp, Check);
    CaseChecks.Run(catalog, content, data, temp, Check);
    CaseStageChecks.Run(catalog, content, data, temp, Check);
    CaseRewardChecks.Run(catalog, content, data, temp, Check);
    WorldSkillChecks.Run(catalog, content, data, temp, Check);
    FastTravelChecks.Run(catalog, content, data, temp, Check);
    LifecycleChecks.Run(catalog, content, data, temp, Check);
    ResponseFlowChecks.Run(catalog, content, data, temp, Check);
    var profileArgument = Array.IndexOf(args, "--profile-fixture");
    if (profileArgument >= 0)
    {
        if (profileArgument + 1 >= args.Length) throw new ArgumentException("Missing profile fixture path");
        ProfileCopyChecks.Run(Path.GetFullPath(args[profileArgument + 1]), catalog, content, data, temp, Check);
    }
    if (args.Contains("--economy-only", StringComparer.Ordinal)) { Console.WriteLine($"PASS: {passed} economy assertions."); return; }
    var c = fixture.Child("crypto"); var keys = SessionCrypto.Derive(Hex(c, "client_hello"), Hex(c, "server_hello"), Hex(c, "shared"));
    foreach (var (name, actual) in new[] { ("client_rx_tcp", keys.ClientRxTcp), ("client_tx_tcp", keys.ClientTxTcp), ("client_rx_udp", keys.ClientRxUdp), ("client_tx_udp", keys.ClientTxUdp) }) Check(actual.SequenceEqual(Hex(c, name)), "KDF " + name);
    using (var cipher = new CipherState(keys.ClientRxTcp)) Check(cipher.Seal(5, "qyokala-test"u8.ToArray()).SequenceEqual(Hex(c, "sealed")), "AES-GCM reference bytes");
    using (var send = new CipherState(keys.ClientRxTcp)) using (var receive = new CipherState(keys.ClientRxTcp))
    {
        var sealedFrame = send.Seal(5, [1, 2, 3]); var bad = sealedFrame[5..]; bad[^1] ^= 1;
        Reject(() => receive.Open(5, bad), "GCM tag"); Check(receive.Open(5, sealedFrame[5..]).SequenceEqual(new byte[] { 1, 2, 3 }), "Failed tag does not consume sequence");
        Reject(() => receive.Open(5, sealedFrame[5..]), "TCP replay");
    }
    Reject(() => Envelope.Parse([10, 0, 10, 0]), "Duplicate envelope"); Reject(() => Wire.Read([8, 128]), "Truncated varint"); Reject(() => Wire.Read([0]), "Field zero");
    Reject(() => ServerOptions.ParsePorts("1-65"), "Port count"); Reject(() => ServerOptions.ParsePorts("65536"), "Port range");
    var database = Path.Combine(temp, "parity.sqlite3");
    using (var db = new ProfileStore(database, Path.Combine(data, "schema.sql")))
    {
        var app = new GameApplication(catalog, db, content, fixture.U("connection"), (int)fixture.I("port"));
        var bulkGranted = false; string? bulkBotReply = null;
        foreach (var exchange in fixture.Rows("exchanges"))
        {
            var request = Envelope.Parse(Hex(exchange, "request")); var replies = app.Process(request) ?? throw new Exception("Missing migrated handler: " + exchange.Text("name"));
            var expected = exchange.List("replies").Cast<string>().Select(s => Envelope.Parse(Convert.FromHexString(s))).ToArray();
            if (exchange.Text("name") == "CS_CHAT_SEND_MSG" && catalog.Decode(request).Text("content") == "/give all")
            {
                // Historical reference stored currencies and equipment as ordinary stacks.
                // EconomyChecks covers the corrected native messages and persistence.
                Check(replies[0].Command == expected[0].Command && catalog.Decode(replies[0]).I("result") == 0, "Bulk command retains successful chat acknowledgement");
                Check(replies.Any(r => r.Command == catalog.Ids["SC_MONEY_UPDATE"]) && replies.Any(r => r.Command == catalog.Ids["SC_EQUIPMENT_ADD_NTF"]) && replies.Any(r => r.Command == catalog.Ids["SC_MOTIVE_ADD_NTF"]), "Bulk command emits native wallet and instance updates");
                bulkBotReply = catalog.Decode(replies.Last()).Child("msg").Text("content"); bulkGranted = true;
                Check(bulkBotReply.Contains("automatic or unavailable effects gated", StringComparison.Ordinal), "Bulk command reports incomplete automatic effects honestly");
                continue;
            }
            if (bulkGranted && exchange.Text("name") == "CS_ITEM_BAG_GET_LIST")
            {
                var bag = catalog.Decode(replies.Single());
                Check(bag.I("result") == 0 && bag.Rows("items").Any(r => r.I("item_id") == 21501018) && bag.Rows("items").All(r => !content.Economy.CurrencyItems.ContainsKey(r.I("item_id")) && content.Items[r.I("item_id")].I("UseType") is not (7 or 13)), "Post-grant bag contains gems and excludes currencies/instances");
                continue;
            }
            if (exchange.Text("name") == "CS_REQ_AFFINITY_INFO")
            {
                var info = catalog.Decode(replies.Single());
                var ownedAffinity = db.Query("SELECT instance,character FROM qy_character WHERE role=$p0", GameApplication.Role).Where(r => content.Affinity.Characters.Contains(r.I("character"))).Select(r => r.I("instance")).Order().ToArray();
                Check(replies[0].Command == catalog.Ids["SC_RES_AFFINITY_INFO"] && info.I("result") == 0 && info.I("total_remaining_day_gift_cnt") == content.Affinity.TotalDailyLimit, "Historical empty affinity response now contains its authored ordinary gift allowance");
                Check(info.Rows("affinity_list").Select(r => r.I("char_uid")).Order().SequenceEqual(ownedAffinity) && info.Rows("affinity_list").All(r => r.I("level") == 1 && r.I("remaining_day_gift_cnt") == content.Affinity.CharacterDailyLimit), "Historical affinity initialization now exposes exactly the real owned acquaintance instances");
                continue;
            }
            Check(replies.Count == expected.Length, exchange.Text("name") + " response count");
            for (var i = 0; i < replies.Count; i++)
            {
                Check(replies[i].Command == expected[i].Command, exchange.Text("name") + " response ID");
                if (exchange.Text("name") == "CS_GET_BATTLE_DATA_REQ")
                {
                    // The historical fixture deliberately returned unsupported (100).
                    // The independently captured native row now replaces that gate.
                    var prior = catalog.Decode(expected[i]); var actualBattle = catalog.Decode(replies[i]);
                    Check(prior.I("result") == catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"), "Historical battle fixture records the former unsupported result");
                    Check(actualBattle.I("result") == 0 && actualBattle.Rows("data").Length == 1 && actualBattle.Rows("data")[0].I("attr_id") == 15, "Former unsupported reference exchange now returns the recovered boss row");
                    var payload = BattleDataCodec.Decrypt((ulong)GameApplication.Role, GameApplication.WorldId, 15, actualBattle.Rows("data")[0].Bytes("data"));
                    Check(BattleDataCodec.DecodeRow(payload).All(pair => content.BattleAttributes[15].I(pair.Key) == Convert.ToInt64(pair.Value)), "Corrected reference battle exchange matches independently captured native content");
                    continue;
                }
                var expectedMessage = catalog.Decode(expected[i]);
                var actualMessage = catalog.Decode(replies[i]);
                if (catalog.Commands[replies[i].Command].Name is "SC_ENTER_MAP" or "SC_FIN_ENTER_MAP" && actualMessage.I("result") == 0)
                {
                    var mapInfo = catalog.Commands[replies[i].Command].Name == "SC_ENTER_MAP" ? actualMessage.Child("map_info") : actualMessage.Child("role_info").Child("map_info");
                    Check(mapInfo.I("current_gametime") is >= 0 and < 1440 && content.WorldMechanics.WeatherTypes.Contains(mapInfo.I("current_weather")), "Historical empty RoleMapInfo now carries bounded native world time and a valid weather");
                    mapInfo.Clear();
                }
                if (catalog.Commands[replies[i].Command].Name is "SC_MAP_READY_NTF" or "SC_FIN_ENTER_MAP" && actualMessage.I("result") == 0)
                {
                    var world = content.Maps[expectedMessage.I("map_id")].I("WorldID");
                    var defaults = content.Travel.Teleports.Values.Where(p => p.I("TemplateID") == content.Travel.DefaultTeleportTemplate && content.Maps[p.I("MapID")].I("WorldID") == world).Select(p => p.I("ID")).Order().ToArray();
                    Check(expectedMessage.Numbers("unlocked_teleport_id_list").Length == 0 && actualMessage.Numbers("unlocked_teleport_id_list").SequenceEqual(defaults), "Historical map snapshot now includes the independently identified native default teleport points for its world");
                    expectedMessage["unlocked_teleport_id_list"] = defaults.Cast<object>().ToArray();
                }
                if (exchange.Text("name") == "CS_REQ_GUIDE_INFO")
                {
                    Check(expectedMessage.Rows("guide_list").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Rows("guide_list").Select(g => g.I("guide_id")).ToHashSet().SetEquals(content.GraphicGuides.Guides.Keys), "Historical empty guide query now returns all recovered graphic-guide identities");
                    continue;
                }
                if (exchange.Text("name") == "CS_ACHIEVEMENT_QUERY")
                {
                    Check(expectedMessage.Child("data").Rows("achievement_list").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Child("data").Rows("achievement_list").Length == content.Menus.Achievements.Count, "Historical empty achievement query now returns authored objectives and persisted progress");
                    continue;
                }
                if (exchange.Text("name") == "CS_ACTIVITY_LIST_REQ")
                {
                    var offered = actualMessage.Child("activity_list").Rows("activity_infos");
                    Check(expectedMessage.Child("activity_list").Rows("activity_infos").Length == 0 && actualMessage.I("result") == 0 && offered.Length == 15 && offered.All(a => content.Events.Activities.ContainsKey(a.I("activity_id"))) && offered.All(a => a.I("activity_id") != 1021), "Historical empty City Events list now supplies authored sign-in and permanent-task entries under an explicit local availability policy");
                    continue;
                }
                if (exchange.Text("name") == "CS_VEHICLE_DATA_REQ")
                {
                    var vehicles = actualMessage.Child("vehicle_data");
                    Check(actualMessage.I("result") == 0 && vehicles.Rows("owned").Concat(vehicles.Rows("unowned")).Select(v => v.I("id")).ToHashSet().SetEquals(content.WorldMechanics.Vehicles.Keys) && vehicles.Rows("owned").All(v => v.I("uid") > 0 && v.Numbers("skin_ids").All(s => content.WorldMechanics.VehicleSkins.ContainsKey(s))), "Historical empty vehicle snapshot now supplies the authored catalog and actual owned instances");
                    continue;
                }
                if (exchange.Text("name") == "CS_GAMETIME_ALIGN_REQ")
                {
                    Check(actualMessage.I("cur_time") is >= 0 and < 1440 && content.WorldMechanics.WeatherTypes.Contains(actualMessage.I("cur_weather")), "Historical fixed-time query now returns a bounded persistent native world clock");
                    continue;
                }
                if (exchange.Text("name") == "CS_WORLD_SKILL_TREE_DATA_REQ")
                {
                    Check(expectedMessage.Rows("trees").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Rows("trees").SelectMany(t => t.Rows("nodes")).Count() == content.Menus.WorldSkillNodes.Count, "Historical empty world-skill query now returns the authored untrained tree snapshot");
                    continue;
                }
                if (exchange.Text("name") == "CS_PATROL_MONSTER_REQ")
                {
                    Check(expectedMessage.I("result") == 0 && catalog.Decode(replies[i]).I("result") == catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"), "Former empty patrol success now reports the missing spawn/cooldown rules explicitly");
                    continue;
                }
                if (exchange.Text("name") == "CS_SHOP_GOODS" && !content.Systems.Shops.ContainsKey(catalog.Decode(request).I("shop_id")))
                {
                    Check(actualMessage.I("result") == catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), "Historical unknown-shop query now rejects its absent shop ID instead of acknowledging an empty shop");
                    continue;
                }
                if (exchange.Text("name") == "CS_UNLOCK_DATA_GET")
                {
                    var declared = content.Systems.Tables.Rows("p_unlockfeaturetable").Select(f => f.I("ID")).ToHashSet();
                    Check(expectedMessage.Rows("unlock_feature_list").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Rows("unlock_feature_list").Any(f => f.I("feature_id") == 1001) && actualMessage.Rows("unlock_feature_list").All(f => declared.Contains(f.I("feature_id"))), "Historical empty feature query now returns build-authored gates including the level-one feature");
                    continue;
                }
                if (exchange.Text("name") == "CS_TALENT_QUERY")
                {
                    Check(expectedMessage.Rows("infos").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Rows("infos").Length == db.Query("SELECT instance FROM qy_character").Length && actualMessage.Rows("infos").All(c => c.Rows("nodes").Length == 0), "Historical talent query now returns each owned character's zero-upgrade state");
                    continue;
                }
                if (exchange.Text("name") == "CS_CONSTELLATION_QUERY_REQ")
                {
                    Check(expectedMessage.Rows("constellation_elems").Length == 0 && actualMessage.I("result") == 0 && actualMessage.Rows("constellation_elems").Length == db.Query("SELECT instance FROM qy_character").Length && actualMessage.Rows("constellation_elems").All(c => c.Numbers("points").Length == 6 && c.Numbers("points").All(p => p == 0)), "Historical constellation query now returns six inactive authored point flags per owned character");
                    continue;
                }
                if (exchange.Text("name") == "CS_FIN_ENTER_MAP")
                {
                    var levels = expectedMessage.Child("role_info").Child("base_info").Child("level_data"); levels["world_level_max"] = 1; levels["world_level_cur"] = 1;
                    if (actualMessage.I("result") == 0 && actualMessage.ContainsKey("role_info"))
                    {
                        var config = actualMessage.Child("role_info").Child("global_conf");
                        var energy = actualMessage.Child("role_info").Child("base_info").Rows("player_attr");
                        Check(config.I("max_stamina") == 9999 && config.I("stamina_regen_max") == 240 && config.I("stamina_regen_interval") == 360 && energy.Length == 3 && energy.Single(r => r.I("attr_type") == 3).I("value_int32") == 0, "Historical login now includes verified energy globals and explicit local initial state: " + JsonSerializer.Serialize(new { config, energy }));
                        actualMessage.Child("role_info").Child("base_info").Remove("player_attr"); actualMessage.Child("role_info")["global_conf"] = new Message();
                    }
                }
                if (exchange.Text("name") == "CS_EQUIPMENT_DATA") { expectedMessage["page_cur"] = 1; expectedMessage["page_max"] = 1; }
                if (exchange.Text("name") == "CS_COMPOSE_GET_RECIPES") expectedMessage["recipe_ids"] = content.Economy.Recipes.Values.Where(r => r.Flag("IsDefaultUnlock")).Select(r => r.I("ID")).Order().Cast<object>().ToArray();
                if (exchange.Text("name") == "CS_PROFILE_FULL_DATA_REQ")
                    foreach (var (kind, rows) in content.Collectibles.Cosmetics)
                        expectedMessage["unlocked_" + kind + "_list"] = rows.Values.Where(r => r.Flag("DefaultUnlock")).Select(r => r.I("ID")).Order().Cast<object>().ToArray();
                void CorrectProfileWorld(Message node)
                {
                    if (node.I("uid") == GameApplication.Role && node.ContainsKey("level")) node["world_level"] = 1;
                    foreach (var value in node.Values.ToArray())
                        if (value is Message child) CorrectProfileWorld(child);
                        else if (value is IEnumerable<object> list) foreach (var nested in list.OfType<Message>()) CorrectProfileWorld(nested);
                }
                CorrectProfileWorld(expectedMessage);
                if (bulkBotReply != null && exchange.Text("name") == "CS_CHAT_GET_MSG_LIST")
                    foreach (var message in expectedMessage.Rows("msgs").Where(m => m.Text("content").StartsWith("/give all:", StringComparison.Ordinal))) message["content"] = bulkBotReply;
                var actual = Canonical(catalog.Type(replies[i].Command), actualMessage); var wanted = Canonical(catalog.Type(expected[i].Command), expectedMessage);
                if (actual != wanted) throw new Exception($"FAIL: {exchange.Text("name")} response {i}\nactual: {actual[..Math.Min(actual.Length, 2000)]}\nexpected: {wanted[..Math.Min(wanted.Length, 2000)]}"); passed++;
            }
        }
        Check(db.Query("SELECT COUNT(*) AS n FROM offline_inventory")[0].I("n") > 500 && db.Query("SELECT COUNT(*) AS n FROM qy_equipment")[0].I("n") == 1455 && db.Query("SELECT COUNT(*) AS n FROM qy_motive")[0].I("n") == 72, "Give all persists stack and instance inventories separately");
        var before = db.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step");
        _ = new GameApplication(catalog, db, content, 2, 30014); Check(db.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step") == before, "Reconnect keeps quest progress");
        Check(db.Query("PRAGMA foreign_key_check").Length == 0, "Foreign key integrity"); Check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "SQLite integrity");
        db.Backup(Path.Combine(temp, "backup.sqlite3"));
        db.Execute("PRAGMA user_version=0"); // The Python save format did not set user_version.
    }
    using (var reopened = new ProfileStore(database, Path.Combine(data, "schema.sql")))
    { Check(reopened.Query("SELECT COUNT(*) AS n FROM qy_equipment")[0].I("n") == 1455, "Reopen preserves instance inventory"); Check(reopened.Query("SELECT instance FROM qy_character WHERE character=$p0", content.Male).Length == 1, "Reopen keeps the original male character"); Check(reopened.Query("PRAGMA user_version")[0].I("user_version") == ProfileStore.SchemaVersion, "Version-zero save schema migrated"); }
    var futureDatabase = Path.Combine(temp, "future-schema.sqlite3");
    using (var future = new ProfileStore(futureDatabase, Path.Combine(data, "schema.sql"))) future.Execute("PRAGMA user_version=" + (ProfileStore.SchemaVersion + 1));
    Reject(() => { using var unsupported = new ProfileStore(futureDatabase, Path.Combine(data, "schema.sql")); }, "Newer schema version is rejected before migration");

    using (var boundsDb = new ProfileStore(Path.Combine(temp, "bounds.sqlite3"), Path.Combine(data, "schema.sql")))
    {
        var app = new GameApplication(catalog, boundsDb, content, 1, 30014);
        List<Envelope> Call(string name, Message request)
        {
            var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
        }
        Call("CS_ACCOUNT_LOGIN", new());
        var module = Of(("module_type", 1), ("sub_version", 1), ("settings", Enumerable.Range(1, 256).Select(i => Of(("key", i), ("value", new byte[4096]))).ToArray()));
        Check(catalog.Decode(Call("CS_REQ_SET_SETTING", Of(("version", 1), ("changes", new[] { module })))[0]).I("result") == 0, "Settings exact aggregate bound");
        var over = Call("CS_REQ_SET_SETTING", Of(("version", 2), ("custom_settings", new[] { Of(("key", 1), ("value", new byte[1]), ("version", 1)) })));
        Check(catalog.Decode(over[0]).I("result") != 0, "Merged settings aggregate rejected");
        Check(boundsDb.Query("SELECT COUNT(*) AS n FROM qy_custom_setting")[0].I("n") == 0 && boundsDb.Query("SELECT version FROM qy_setting_version")[0].I("version") == 1, "Aggregate rejection rolls back version/data");
        var badTeam = Of(("team_id", 1), ("member_data", new[] { Of(("inst_id", 99999), ("character_id", content.Male), ("member_slot_id", 1)) }));
        Check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", badTeam)))[0]).I("result") != 0, "Unowned team rejected");
        boundsDb.Execute("UPDATE qy_character SET level=2"); Check(catalog.Decode(Call("CS_OUTSIDE_ATTRIB_QUERY", new())[0]).I("result") == 0, "Recovered level-two attributes are now available");
        boundsDb.Execute("UPDATE qy_character SET level=81"); Check(catalog.Decode(Call("CS_OUTSIDE_ATTRIB_QUERY", new())[0]).I("result") != 0, "Undeclared level attributes remain gated");
        var worldId = content.Worlds.Keys.First(); var task = Of(("task_type", 1), ("task_id", 10001));
        Check(catalog.Decode(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", worldId), ("task", task)))[0]).I("result") == 0, "Quest tracking uses world table ID");
        Check(catalog.Decode(Call("CS_TASK_TRACK_DATA_REQ", new())[0]).Rows("tracked").Length == 1, "Quest tracking persisted");
        Check(catalog.Decode(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", content.Profile.I("initial_map_id")), ("task", task)))[0]).I("result") != 0, "Map package ID is not world tracking ID");
        var variable = content.Variables.First(p => content.Tasks.ContainsKey((p.Key.Type, p.Value.I("TaskID"))));
        app.Quests.Begin(variable.Key.Type, variable.Value.I("TaskID"));
        var update = Of(("task_type", variable.Key.Type), ("task_id", variable.Value.I("TaskID")), ("var_id", variable.Key.Id), ("value", 42), ("persist", true));
        Check(catalog.Decode(Call("CS_TASK_LOCAL_VAR_UPDATE_REQ", update)[0]).I("result") == 0, "Declared quest variable accepted");
        Check(boundsDb.Query("SELECT value FROM offline_quest_variable WHERE var=$p0", variable.Key.Id)[0].I("value") == 42, "Quest variable persisted");
        update["var_id"] = uint.MaxValue; Check(catalog.Decode(Call("CS_TASK_LOCAL_VAR_UPDATE_REQ", update)[0]).I("result") != 0, "Undeclared quest variable rejected");
        Reject(() => app.UdpLocation(new(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, [])), "UDP before world entry");
    }

    var battleFormat = Message.Json(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/battle_format.json")));
    foreach (var vector in battleFormat.Rows("context_vectors"))
        Check(BattleDataCodec.Context(Convert.ToUInt64(vector.Text("role_hex"), 16), (uint)vector.I("world"), (uint)vector.I("attribute")).SequenceEqual(Hex(vector, "context_hex")), "Battle context matches native emulation vector");
    var bossRow = battleFormat.Child("row");
    Check(BattleDataCodec.EncodeRow(bossRow).SequenceEqual(Hex(battleFormat, "protobuf_hex")), "Battle row encoding matches native-verified protobuf fields");
    Check(BattleDataCodec.DecodeRow(Hex(battleFormat, "protobuf_hex")).All(pair => bossRow.I(pair.Key) == Convert.ToInt64(pair.Value)), "Battle row decoder covers all native fields");
    Check(content.BattleAttributes[15].All(pair => bossRow.I(pair.Key) == Convert.ToInt64(pair.Value)), "Boss content matches independent official row capture");
    var streamVector = battleFormat.Child("native_mode_2");
    Check(BattleDataCodec.Decrypt(Convert.ToUInt64(streamVector.Text("role_hex"), 16), (uint)streamVector.I("world"), (uint)streamVector.I("attribute"), Hex(streamVector, "ciphertext_hex")).SequenceEqual(Hex(streamVector, "plaintext_hex")), "Battle stream decryption matches native instruction result");
    Check(BattleDataCodec.Encrypt(Convert.ToUInt64(streamVector.Text("role_hex"), 16), (uint)streamVector.I("world"), (uint)streamVector.I("attribute"), Hex(streamVector, "plaintext_hex")).SequenceEqual(Hex(streamVector, "ciphertext_hex")), "Battle stream encryption matches native-verified bytes");
    Reject(() => BattleDataCodec.Context(0, 1, 15), "Zero battle role context");
    Reject(() => BattleDataCodec.Context(1337, 0, 15), "Zero battle world context");
    Reject(() => BattleDataCodec.Encrypt(1337, 1, 15, []), "Empty battle plaintext");
    Reject(() => BattleDataCodec.Decrypt(1337, 1, 15, new byte[17]), "Misaligned battle AES ciphertext");
    var malformedRow = bossRow.Copy(); malformedRow["MAXHP"] = -1L; Reject(() => BattleDataCodec.EncodeRow(malformedRow), "Negative unsigned native battle attribute");
    malformedRow = bossRow.Copy(); malformedRow["DEF_Pursue_Damage_Sub"] = (long)int.MinValue - 1; Reject(() => BattleDataCodec.EncodeRow(malformedRow), "Native signed battle attribute overflow");
    var battleArgument = Array.IndexOf(args, "--battle-fixtures");
    if (battleArgument >= 0)
    {
        var fixturePath = Path.GetFullPath(args[battleArgument + 1]); if (new FileInfo(fixturePath).Length > 1024 * 1024) throw new ProtocolException("Local battle fixtures exceed bound");
        var official = Message.Json(File.ReadAllBytes(fixturePath));
        foreach (var vector in official.Rows("rows"))
        {
            var role = Convert.ToUInt64(vector.Text("role_hex"), 16); var world = (uint)vector.I("world"); var attribute = (uint)vector.I("attribute");
            var plain = Hex(vector, "plaintext_hex"); var encrypted = Hex(vector, "ciphertext_hex");
            Check(BattleDataCodec.Decrypt(role, world, attribute, encrypted).SequenceEqual(plain), "C# decryption matches genuine local official ciphertext");
            Check(BattleDataCodec.Encrypt(role, world, attribute, plain).SequenceEqual(encrypted), "C# encryption reproduces genuine local official ciphertext");
            Check(BattleDataCodec.DecodeRow(plain).All(pair => vector.Child("row").I(pair.Key) == Convert.ToInt64(pair.Value)), "Genuine battle payload matches all independently captured native fields");
        }
    }

    using (var battleDb = new ProfileStore(Path.Combine(temp, "battle.sqlite3"), Path.Combine(data, "schema.sql")))
    {
        List<(string Kind, Message Fields)> events = [];
        var app = new GameApplication(catalog, battleDb, content, 17, 30014, (kind, fields) => events.Add((kind, fields.Copy())));
        Envelope Request(string name, Message request) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), request));
        Message Call(string name, Message request) => catalog.Decode((app.Process(Request(name, request)) ?? throw new Exception("Missing battle handler"))[0]);
        Call("CS_ACCOUNT_LOGIN", new());
        var enter = Of(("battle_type", catalog.Enum("EBattleType", "ENM_BATTLE_TYPE_BOSS")), ("battle_field_id", 1000001), ("battle_play_id", 1UL));
        Check(Call("CS_ENTER_BATTLE", enter).I("ret") != 0, "Battle before map entry rejected with an explicit reply");
        Call("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)));
        var mapId = content.Profile.I("initial_map_id");
        Call("CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", mapId)));
        Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", mapId)));
        var questBefore = battleDb.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step");
        var registered = Call("CS_ENTER_BATTLE", enter); var retried = Call("CS_ENTER_BATTLE", enter);
        Check(registered.I("ret") == 0 && registered.U("battle_uid") != 0 && registered.I("random_seed") > 0, "Known encounter receives a session UID and seed");
        Check(retried.U("battle_uid") == registered.U("battle_uid") && retried.I("random_seed") == registered.I("random_seed"), "Battle retry preserves identity and seed");
        var unknown = enter.Copy(); unknown["battle_field_id"] = uint.MaxValue;
        Check(Call("CS_ENTER_BATTLE", unknown).I("ret") != 0, "Unknown battlefield rejected");
        unknown = enter.Copy(); unknown["battle_type"] = catalog.Enum("EBattleType", "ENM_BATTLE_TYPE_MAX");
        Check(Call("CS_ENTER_BATTLE", unknown).I("ret") != 0, "Battle enum sentinel rejected");
        unknown = enter.Copy(); unknown["blackboard_group"] = 1L;
        Check(Call("CS_ENTER_BATTLE", unknown).I("ret") != 0, "Unavailable blackboard content remains gated");
        var play = Of(("type", 1), ("id", 1000001L), ("attr_ids", new long[] { 15 }), ("monsters", new long[] { 7010101 }));
        var dataRequest = Of(("battle_key", 1L), ("play_data", play));
        var provided = Call("CS_GET_BATTLE_DATA_REQ", dataRequest);
        Check(provided.I("result") == 0 && provided.Rows("data").Length == 1 && provided.Rows("data")[0].I("attr_id") == 15, "Boss request receives the recovered encrypted official attribute row");
        var bossPayload = BattleDataCodec.Decrypt((ulong)GameApplication.Role, GameApplication.WorldId, 15, provided.Rows("data")[0].Bytes("data"));
        Check(BattleDataCodec.DecodeRow(bossPayload).All(pair => content.BattleAttributes[15].I(pair.Key) == Convert.ToInt64(pair.Value)), "Boss response decrypts in the advertised local role/world context");
        Check(Call("CS_GET_BATTLE_DATA_REQ", dataRequest).Rows("data")[0].Bytes("data").SequenceEqual(provided.Rows("data")[0].Bytes("data")), "Battle-data retry produces stable payload bytes");
        var inventory = Call("CS_ALL_BATTLE_DATA_REQ", new()).Rows("entries");
        Check(inventory.Length == 1 && inventory[0].I("battle_key") == 1 && inventory[0].Numbers("attribute_ids").SequenceEqual([15L]), "Issued battle-data inventory tracks recovered rows");
        play["id"] = 2L;
        Check(Call("CS_GET_BATTLE_DATA_REQ", dataRequest).I("result") == catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), "Issued key cannot change its play identity");
        play["id"] = 1000001L; play["attr_ids"] = new object[] { 999999999L };
        var absent = Call("CS_GET_BATTLE_DATA_REQ", dataRequest);
        Check(absent.I("result") != 0 && absent.Rows("data").Length == 0, "Unrecovered official rows cannot be reported as successful data");
        var missing = events.Single(e => e.Kind == "BATTLE_DATA_UNAVAILABLE").Fields;
        Check(missing.Numbers("missing_attribute_ids").SequenceEqual([999999999L]) && missing.Numbers("monster_ids").SequenceEqual([7010101L]) && missing.U("conn_id") == 17 && missing.I("role_id") == GameApplication.Role, "Missing battle-data diagnostics identify the exact request and session");
        play["attr_ids"] = new object[] { 15L, 15L };
        Check(Call("CS_GET_BATTLE_DATA_REQ", dataRequest).I("result") == catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), "Duplicate battle attribute IDs rejected");
        var summary = GameplayDiagnostics.Request(catalog, Request("CS_GET_BATTLE_DATA_REQ", dataRequest))!;
        Check(summary.Child("play_data").I("attr_id_count") == 2 && summary.Child("play_data").Numbers("monsters").SequenceEqual([7010101L]), "Gameplay diagnostics retain numeric battle content");
        Check(GameplayDiagnostics.Request(catalog, Request("CS_ACCOUNT_LOGIN", new())) == null, "Gameplay diagnostics never dump account packets");
        Check(Call("CS_CLEAR_BATTLE_DATA_REQ", Of(("battle_keys", new long[] { 1, 1 }))).I("result") != 0 && Call("CS_ALL_BATTLE_DATA_REQ", new()).Rows("entries").Length == 1, "Invalid battle-data clear preserves issued state");
        Check(Call("CS_CLEAR_BATTLE_DATA_REQ", Of(("battle_keys", new long[] { 1 }))).I("remaining_count") == 0 && Call("CS_ALL_BATTLE_DATA_REQ", new()).Rows("entries").Length == 0, "Battle-data clear removes the selected issued group");
        play["attr_ids"] = new object[] { 15L };
        for (var key = 1; key <= 128; key++) { dataRequest["battle_key"] = (long)key; if (Call("CS_GET_BATTLE_DATA_REQ", dataRequest).I("result") != 0) throw new Exception("Valid battle-data group was rejected"); }
        dataRequest["battle_key"] = 129L;
        Check(Call("CS_GET_BATTLE_DATA_REQ", dataRequest).I("result") != 0 && Call("CS_ALL_BATTLE_DATA_REQ", new()).Rows("entries").Length == 128, "Issued battle-data group storage is bounded");
        Check(Call("CS_CLEAR_BATTLE_DATA_REQ", Of(("clear_all", true))).I("remaining_count") == 0 && Call("CS_ALL_BATTLE_DATA_REQ", new()).Rows("entries").Length == 0, "Clear-all releases every issued group");
        var leave = Of(("battle_uid", registered.U("battle_uid")), ("battle_type", enter.I("battle_type")), ("battle_field_id", enter.I("battle_field_id")), ("battle_play_id", 2UL), ("battle_result", catalog.Enum("EBattleResultType", "ENM_BATTLE_RESULT_TYPE_FORCE_FAIL")));
        Check(Call("CS_LEAVE_BATTLE", leave).I("ret") != 0, "Mismatched battle leave rejected");
        leave["battle_play_id"] = 1UL;
        Check(Call("CS_LEAVE_BATTLE", leave).I("ret") == 0 && Call("CS_LEAVE_BATTLE", leave).I("ret") != 0, "Matched encounter closes only once");
        Check(Call("CS_ENTER_BATTLE", enter).U("battle_uid") != registered.U("battle_uid"), "New encounter allocates a fresh session UID");
        Check(battleDb.Query("SELECT step FROM offline_quest WHERE role=1337 AND type=1 AND task=10001")[0].I("step") == questBefore, "Encounter registration never skips story objectives");
        Check(Call("CS_CHARACTER_CUR_TEAM_REQ", new()).I("result") == 0, "Current normal team works before character-teams query");
        Check(Call("CS_SET_TMP_TEAM_REQ", new()).I("result") == 0, "Returning to normal team works before character-teams query");
        var teamSource = Of(("src", 100010135UL), ("src_ext", 1UL));
        var teamRequest = Of(("team_type", catalog.Enum("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_WORLD")), ("team_src", teamSource));
        Check(Call("CS_SET_TMP_TEAM_REQ", teamRequest).I("result") != 0 && Call("CS_TMP_CHARACTER_LIST_REQ", new()).Rows("list").Length == 0, "Story team is gated before its authored quest interval");
        battleDb.Execute("UPDATE offline_quest SET step=1000177 WHERE role=1337 AND type=1 AND task=10001");
        var partnerRequest = Of(("team_type", teamRequest.I("team_type")), ("team_src", Of(("src", 100010146UL), ("src_ext", 1UL))));
        var partnerTeam = catalog.Decode(app.Process(Request("CS_SET_TMP_TEAM_REQ", partnerRequest))!.Single(reply => catalog.Commands[reply.Command].Name == "SC_SET_TMP_TEAM_RSP")).Child("cur_team");
        Check(partnerTeam.Child("team_data").I("team_id") == 12 && partnerTeam.Child("team_data").Rows("member_data").Single().I("character_id") == 1001, "Authored partner perspective uses the opposite-gender team before the boss transition");
        var partnerAttributes = Call("CS_TMP_CHARACTER_LIST_REQ", new()).Rows("list").Single().Rows("attrib_data");
        Check(partnerAttributes.Single(row => row.I("attrib_type") == 101).I("total_base") > 0 && partnerAttributes.Single(row => row.I("attrib_type") == 1001).I("total_base") > 0, "Partner training supplies positive recovered maximum and current health");
        Check(Call("CS_SET_TMP_TEAM_REQ", new()).I("result") == 0, "Partner perspective can restore the owned team");
        battleDb.Execute("UPDATE offline_quest SET step=1000176 WHERE role=1337 AND type=1 AND task=10001");
        var queuedPartner = catalog.Decode(app.Process(Request("CS_SET_TMP_TEAM_REQ", partnerRequest))!.Single(reply => catalog.Commands[reply.Command].Name == "SC_SET_TMP_TEAM_RSP"));
        Check(queuedPartner.I("result") == 0 && queuedPartner.Child("cur_team").Child("team_data").I("team_id") == 12, "Queued outgoing source survives the immediately following authored step");
        Call("CS_SET_TMP_TEAM_REQ", new());
        battleDb.Execute("UPDATE offline_quest SET step=1000186 WHERE role=1337 AND type=1 AND task=10001");
        Check(Call("CS_SET_TMP_TEAM_REQ", partnerRequest).I("result") != 0, "Partner perspective is rejected after its authored final step");
        var published = app.Process(Request("CS_SET_TMP_TEAM_REQ", teamRequest))!;
        Check(published.Count == 2 && catalog.Commands[published[0].Command].Name == "SC_TMP_CHARACTER_ADD_NTF" && catalog.Commands[published[1].Command].Name == "SC_SET_TMP_TEAM_RSP", "Temporary characters are published before their team references");
        var transitioned = catalog.Decode(published[1]); var temporaryTeam = transitioned.Child("cur_team"); var temporaryMembers = temporaryTeam.Child("team_data").Rows("member_data");
        Check(transitioned.I("result") == 0 && temporaryTeam.Child("team_data").I("team_id") == 13 && temporaryMembers.Length == 2, "Verified Airship team includes both authored members");
        battleDb.Execute("UPDATE offline_quest SET step=1000176 WHERE role=1337 AND type=1 AND task=10001");
        Check(Call("CS_SET_TMP_TEAM_REQ", partnerRequest).I("result") != 0 && Call("CS_CHARACTER_CUR_TEAM_REQ", new()).Child("cur_team").Child("team_data").I("team_id") == 13, "Late outgoing source cannot replace the newly active story team");
        battleDb.Execute("UPDATE offline_quest SET step=1000186 WHERE role=1337 AND type=1 AND task=10001");
        Check(temporaryMembers[0].I("character_id") == content.Male && temporaryMembers[1].I("character_id") == 1001 && temporaryTeam.I("using_member_slot") == 1, "Story team preserves male protagonist and opposite-gender family member");
        var temporaryList = Call("CS_TMP_CHARACTER_LIST_REQ", new()).Rows("list");
        Check(temporaryList.Length == 2 && temporaryList.Select(row => row.I("inst_id")).Distinct().Count() == 2 && temporaryList.All(row => row.Rows("attrib_data").Length == 12), "Temporary character list includes distinct IDs and complete recovered training profiles");
        var trainedHealth = temporaryList[0].Rows("attrib_data").Single(row => row.I("attrib_type") == 101);
        Check(trainedHealth.I("total_base") == 43524744 && trainedHealth.I("total_add") == 10584000, "Temporary health matches recovered client level, motive and equipment reference");
        var duplicateTeam = Call("CS_SET_TMP_TEAM_REQ", teamRequest).Child("cur_team");
        Check(duplicateTeam.Child("team_data").Rows("member_data").Select(row => row.I("inst_id")).SequenceEqual(temporaryMembers.Select(row => row.I("inst_id"))), "Repeated story-team switch preserves transient character IDs");
        Check(Call("CS_CHARACTER_TMP_TEAM_QUERY", Of(("team_type", teamRequest.I("team_type")), ("team_src", new[] { teamSource }))).Rows("tmp_team_data").Length == 1, "Active temporary-team query returns the matching source");
        Check(Call("CS_OUTSIDE_ATTRIB_QUERY", Of(("inst_id", temporaryMembers.Select(row => row.I("inst_id")).ToArray()))).Rows("data").Length == 2, "Temporary IDs are supported by outside-attribute queries");
        Check(Call("CS_CHARACTER_SWITCH_MEMBER", Of(("member_slot", 2))).I("member_slot") == 2 && Call("CS_CHARACTER_CUR_TEAM_REQ", new()).Child("cur_team").I("using_member_slot") == 2, "Temporary party member switch updates the active slot");
        Check(Call("CS_CHARACTER_SWITCH_MEMBER", Of(("member_slot", 5))).I("result") != 0 && Call("CS_CHARACTER_CUR_TEAM_REQ", new()).Child("cur_team").I("using_member_slot") == 2, "Invalid temporary slot preserves the active member");
        var restoredTeam = app.Process(Request("CS_SET_TMP_TEAM_REQ", new()))!;
        Check(restoredTeam.Count == 2 && catalog.Commands[restoredTeam[1].Command].Name == "SC_TMP_CHARACTER_DEL_NTF" && Call("CS_TMP_CHARACTER_LIST_REQ", new()).Rows("list").Length == 0, "Normal-team restoration retires transient characters");
        Check(Call("CS_CHARACTER_CUR_TEAM_REQ", new()).Child("cur_team").I("team_type") == 0 && battleDb.Query("SELECT instance FROM qy_character WHERE role=1337").Length == 1, "Temporary story team never replaces the owned-character database");
        battleDb.Execute("UPDATE offline_quest SET step=1000195 WHERE role=1337 AND type=1 AND task=10001");
        Check(Call("CS_SET_TMP_TEAM_REQ", teamRequest).I("result") != 0, "Expired story-team source is rejected");
        battleDb.Execute("UPDATE offline_quest SET step=1000186 WHERE role=1337 AND type=1 AND task=10001");
        foreach (var action in new long[] { 100017000, 100017700, 100017601, 100018000, 100018300 })
            battleDb.Execute("INSERT INTO offline_quest_action VALUES(1337,1,10001,$p0,1) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=1", action);
        var recovered = app.Quests.RecoverInterruptedBattles();
        Check(recovered.Length == 1 && recovered[0].I("previous_step") == 1000186 && recovered[0].I("restored_step") == 1000177, "Interrupted WaitBattle restores the authored earlier checkpoint");
        Check(battleDb.Query("SELECT action FROM offline_quest_action WHERE role=1337 AND type=1 AND task=10001 AND action IN (100017700,100017601,100018000,100018300)").Length == 0, "Battle recovery clears only replayed encounter action progress");
        Check(battleDb.Query("SELECT action FROM offline_quest_action WHERE role=1337 AND type=1 AND task=10001 AND action=100017000").Length == 1, "Battle recovery preserves earlier completed story actions");
        Check(app.Quests.RecoverInterruptedBattles().Length == 0 && app.Quests.Data(1, 10001)!.Value.Data.Child("current_step").I("step_id") == 1000177, "Battle recovery is idempotent after restoring the checkpoint");
        battleDb.Execute("UPDATE offline_quest SET step=1000176 WHERE role=1337 AND type=1 AND task=10001");
        battleDb.Execute("INSERT INTO offline_quest_action VALUES(1337,1,10001,100017601,1)");
        recovered = app.Quests.RecoverInterruptedBattles();
        Check(recovered.Length == 1 && recovered[0].I("previous_step") == 1000176 && recovered[0].I("restored_step") == 1000177, "Reconnect during the introductory scene replays the completed start-battle action");
        Check(battleDb.Query("SELECT action FROM offline_quest_action WHERE role=1337 AND type=1 AND task=10001 AND action=100017601").Length == 0, "Reconnect removes the stale start marker from the previous client session");
        battleDb.Execute("UPDATE offline_quest SET step=1000176 WHERE role=1337 AND type=1 AND task=10001");
        Check(app.Quests.RecoverInterruptedBattles().Length == 0, "A scene without a completed battle-start marker is not rolled back");
    }

    MapTravelChecks.Run(catalog, content, data, temp, Check);
    await ReconnectChecks.Run(catalog, content, data, temp, Check);

    byte[] UdpPacket(ulong seq, byte[] plain)
    {
        var packet = new byte[36 + plain.Length]; BinaryPrimitives.WriteUInt64BigEndian(packet, 42); BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(8), seq);
        using var aes = new AesGcm(keys.ClientTxUdp, 16); aes.Encrypt(packet.AsSpan(8, 12), plain, packet.AsSpan(20, plain.Length), packet.AsSpan(packet.Length - 16), packet.AsSpan(0, 8)); return packet;
    }
    using (var udp = new UdpChannel(42, keys.ClientTxUdp, keys.ClientRxUdp))
    {
        var request = new byte[17]; request[0] = 2; BinaryPrimitives.WriteUInt64BigEndian(request.AsSpan(1), 1234);
        var packet = UdpPacket(0, request); var result = udp.Process(packet, true); Check(result.Response is { Length: 53 }, "UDP heartbeat reply");
        var plain = new byte[17]; using var aes = new AesGcm(keys.ClientRxUdp, 16); var reply = result.Response!; aes.Decrypt(reply.AsSpan(8, 12), reply.AsSpan(20, 17), reply.AsSpan(37), plain, reply.AsSpan(0, 8));
        Check(plain[0] == 3 && BinaryPrimitives.ReadUInt64BigEndian(plain.AsSpan(1)) == 1234 && Math.Abs(BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(9)) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) < 3000, "UDP clock units/direction");
        Check(udp.Process(packet, true).Response!.SequenceEqual(reply), "UDP duplicate cached reply");
        var changed = UdpPacket(0, [2, .. new byte[16]]); Reject(() => udp.Process(changed, true), "UDP nonce reuse");
        udp.Process(UdpPacket(65, request), true); Reject(() => udp.Process(packet, true), "UDP replay window");
    }
    var hb = SessionCrypto.Heartbeat(); Check(hb.Length == 12 && BinaryPrimitives.ReadInt64BigEndian(hb) > 1_000_000_000_000, "TCP clock uses Unix ms");
    var bootstrap = JsonSerializer.Serialize(HttpBootstrap.Response("/query_client_url", 31080, 30014)); Check(bootstrap.Contains("\"ReqResult\":\"OK\"", StringComparison.Ordinal), "HTTP preserves contract case");
    var httpEvents = new System.Collections.Concurrent.ConcurrentQueue<(string Method, string Path, int Status)>();
    await using (var bootstrapServer = HttpBootstrap.Create(0, 30014, (method, path, status) => httpEvents.Enqueue((method, path, status)),
        () => Of(("records", new[] { Of(("sequence", 1), ("pool", 1001), ("item", 11051505), ("tier", "<script>"), ("created", 1)) }))))
    {
        await bootstrapServer.StartAsync();
        using var httpClient = new HttpClient { BaseAddress = new Uri(bootstrapServer.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
        using var urls = JsonDocument.Parse(await httpClient.GetStringAsync("/1.0/Release/query_client_url?local_probe=do-not-log-query"));
        Check(urls.RootElement.GetProperty("ReqResult").GetString() == "OK", "Native version-prefixed HTTP bootstrap contract");
        using var info = JsonDocument.Parse(await httpClient.GetStringAsync("/1.0/Release/server_info"));
        Check(info.RootElement.GetProperty("server_info")[0].GetProperty("addr").GetProperty("port").GetInt32() == 30014, "Native version-prefixed server info gate");
        using var missing = await httpClient.GetAsync("/1.0/Release/query_quality_device");
        Check(missing.StatusCode == HttpStatusCode.NotFound, "Unknown native optional route remains explicit");
        using var records = await httpClient.GetAsync("/1.0/Release/records.json");
        using var recordJson = JsonDocument.Parse(await records.Content.ReadAsStringAsync());
        Check(records.IsSuccessStatusCode && records.Headers.CacheControl?.NoStore == true && recordJson.RootElement.GetProperty("records")[0].GetProperty("item").GetInt64() == 11051505, "Gacha history JSON is served on the advertised version-prefixed path without caching");
        var page = await httpClient.GetStringAsync("/records");
        Check(page.Contains("&lt;script&gt;", StringComparison.Ordinal) && !page.Contains("<script>", StringComparison.Ordinal), "Gacha history HTML encodes stored strings before rendering");
        using var announcement = await httpClient.GetAsync("/1.0/Release/announcement");
        var notice = await announcement.Content.ReadAsStringAsync();
        Check(announcement.IsSuccessStatusCode && announcement.Content.Headers.ContentType?.MediaType == "text/html" && announcement.Headers.CacheControl?.NoStore == true && notice.Contains("Local server notices", StringComparison.Ordinal), "The advertised announcement URL serves an explicit local page instead of a 404 loading error");
        await bootstrapServer.StopAsync();
        Check(httpEvents.Count == 6 && httpEvents.First() == ("GET", "/1.0/Release/query_client_url", 200), "HTTP diagnostics omit query data and record response status");
    }

    using var networkDb = new ProfileStore(Path.Combine(temp, "network.sqlite3"), Path.Combine(data, "schema.sql")); using var eventLog = new EventLog(Path.Combine(temp, "gate.jsonl")); using var stop = new CancellationTokenSource(); using var capacity = new SemaphoreSlim(16);
    await using (var gate = new Gate(0, catalog, content, networkDb, eventLog, capacity, true, stop.Token))
    {
        gate.Start(); using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, gate.Port); var stream = client.GetStream();
        async Task<(byte Type, byte[] Body)> Receive()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)); var header = new byte[5]; await stream.ReadExactlyAsync(header, deadline.Token); var size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1)); Check(size is >= 0 and <= Wire.MaxBytes, "Network frame bound"); var body = new byte[size]; await stream.ReadExactlyAsync(body, deadline.Token); return (header[0], body);
        }
        var privateKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray(); var pub = new byte[32]; X25519.GeneratePublicKey(privateKey, 0, pub, 0); var ch = new byte[] { 0, 1 }.Concat(pub).ToArray();
        await stream.WriteAsync(Wire.Frame(1, ch)); var hello = await Receive(); Check(hello.Type == 2 && hello.Body.Length == 48, "Real socket ServerHello");
        var shared = new byte[32]; Check(X25519.CalculateAgreement(privateKey, 0, hello.Body, 16, shared, 0), "Socket X25519 agreement"); var k = SessionCrypto.Derive(ch, hello.Body, shared);
        using var tx = new CipherState(k.ClientTxTcp); using var rx = new CipherState(k.ClientRxTcp);
        await stream.WriteAsync(tx.Seal(3, [1, .. new byte[16]])); var finished = await Receive(); Check(finished.Type == 4 && rx.Open(4, finished.Body).Length == 20, "Real socket ServerFinished");
        async Task<Envelope> Exchange(string name, Message request)
        {
            var env = new Envelope(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), request)); await stream.WriteAsync(tx.Seal(5, env.Encode())); var response = await Receive(); return Envelope.Parse(rx.Open(response.Type, response.Body));
        }
        var login = await Exchange("CS_ACCOUNT_LOGIN", new()); Check(catalog.Decode(login).Child("brief_role").I("role_id") == 1337, "Socket account login");
        var roleReply = await Exchange("CS_ROLE_LOGIN", Of(("role_id", 1337))); var map = catalog.Decode(roleReply).I("map_id"); Check(map == content.Profile.I("initial_map_id"), "Socket new role story map");
        var mapReady = await Exchange("CS_ENTER_MAP", Of(("role_id", 1337), ("map_id", map))); Check(mapReady.Command == catalog.Ids["SC_MAP_READY_NTF"], "Socket map ready order"); var entered = await Receive(); Check(Envelope.Parse(rx.Open(entered.Type, entered.Body)).Command == catalog.Ids["SC_ENTER_MAP"], "Socket enter map");
        var world = await Exchange("CS_FIN_ENTER_MAP", Of(("role_id", 1337), ("map_id", map))); Check(world.Command == catalog.Ids["SC_FIN_ENTER_MAP"], "Socket world finish"); var notification = await Receive(); Check(Envelope.Parse(rx.Open(notification.Type, notification.Body)).Command == catalog.Ids["SC_NTF_TASK_PROGRESS_UPDATE"], "Socket arrival quest notification");
        await stream.WriteAsync(tx.Seal(6, [])); var clock = await Receive(); Check(clock.Type == 6 && rx.Open(6, clock.Body).Length == 12, "Socket heartbeat");
        using var clientUdp = new UdpClient(); clientUdp.Connect(IPAddress.Loopback, gate.Port); var connectionId = BinaryPrimitives.ReadUInt64BigEndian(hello.Body.AsSpan(6));
        var location = new Envelope(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, catalog.Encode(catalog.Type(catalog.Ids["CS_LOCATION_SYNC"]), Of(("map_id", map), ("location", Of(("x", 100), ("y", -200), ("z", 300))))));
        async Task SendLocation(Envelope envelope, ulong sequence)
        {
            var udpPlain = new byte[] { 1 }.Concat(envelope.Encode()).ToArray(); var udpPacket = new byte[36 + udpPlain.Length]; BinaryPrimitives.WriteUInt64BigEndian(udpPacket, connectionId); BinaryPrimitives.WriteUInt64LittleEndian(udpPacket.AsSpan(8), sequence);
            using (var aes = new AesGcm(k.ClientTxUdp, 16)) aes.Encrypt(udpPacket.AsSpan(8, 12), udpPlain, udpPacket.AsSpan(20, udpPlain.Length), udpPacket.AsSpan(udpPacket.Length - 16), udpPacket.AsSpan(0, 8));
            await clientUdp.SendAsync(udpPacket);
        }
        var invalidLocation = new Envelope(location.Header, catalog.Encode(catalog.Type(location.Command), Of(("map_id", ulong.MaxValue), ("location", Of(("x", 0), ("y", 0), ("z", 0))))));
        await SendLocation(invalidLocation, 0);
        await SendLocation(location, 1);
        var synced = false;
        for (var i = 0; i < 50 && !synced; i++) { await Task.Delay(20); lock (networkDb.Sync) synced = networkDb.Query("SELECT x FROM offline_position WHERE role=1337").FirstOrDefault()?.I("x") == 100; }
        Check(synced, "Real authenticated UDP position persisted after malformed application packet"); client.Close();
    }
    Console.WriteLine($"PASS: {passed} assertions; 117 historical exchanges replayed with explicit economy and battle corrections; encrypted TCP/UDP and SQLite tested.");
}
finally
{
    // Every test-owned SQLite/socket handle is disposed before removing this exact temporary root.
    try { Directory.Delete(temp, true); } catch (IOException) { Console.WriteLine("Test diagnostics kept: " + temp); }
}
