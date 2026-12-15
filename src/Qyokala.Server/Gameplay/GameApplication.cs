using System.Text;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    public const long Role = 1337; // Local profile allocation, not a game content ID.
    public const uint WorldId = 1; // The local server identity advertised at account login.
    private readonly Catalog catalog;
    private readonly ProfileStore db;
    private readonly Content content;
    private ulong connection;
    private readonly int port;
    private readonly State state;
    private readonly Gacha gacha;
    private readonly CityActivities cityActivities;
    private readonly AbyssAgenda abyssAgenda;
    private readonly WorldClock worldClock;
    private readonly Startup startup;
    private readonly Social social;
    private readonly Economy economy;
    private readonly RookieGuides rookieGuides;
    private readonly Action<string, Message>? diagnostic;
    public Quests Quests { get; }
    public WorldPosition Position { get; }
    private string phase = "connected";
    private long map;
    private Message? normalTeam;
    private bool settleMapArrival;
    public void RebindTransport(ulong connectionId)
    {
        if (connectionId == 0) throw new ProtocolException("Transport connection ID is invalid");
        connection = connectionId;
    }
    public GameApplication(Catalog catalog, ProfileStore db, Content content, ulong connection, int port, Action<string, Message>? diagnostic = null)
    {
        this.catalog = catalog; this.db = db; this.content = content; this.connection = connection; this.port = port;
        this.diagnostic = diagnostic;
        state = new(db); economy = new(catalog, db, content, Role); Quests = new(catalog, db, content, Role, economy); Position = new(db, content, Role); startup = new(catalog, db, content, Role); social = new(catalog, state, Quests, economy, Role);
        gacha = new(catalog, db, content, economy, Role, diagnostic: Diagnose);
        cityActivities = new(catalog, db, content, economy, Role, diagnostic: Diagnose); abyssAgenda = new(catalog, content);
        worldClock = new(catalog, db, content, Role, () => phase == "entered" ? map : null, diagnostic: Diagnose);
        Quests.Diagnostic = Diagnose;
        Quests.Clock = worldClock;
        Quests.Cases.Diagnostic = Diagnose;
        rookieGuides = new(catalog, db, content, Role);
        map = content.Profile.I("initial_map_id");
        lock (db.Sync) db.Atomic(() =>
        {
            var created = db.Execute("INSERT OR IGNORE INTO qy_player VALUES($p0,$p1,$p2,$p3)", Role, Encoding.UTF8.GetBytes("Qyokala"), Encoding.UTF8.GetBytes("Offline"), map) == 1;
            economy.Initialize();
            db.Execute("INSERT OR IGNORE INTO qy_character(role,character,level) VALUES($p0,$p1,1)", Role, content.Male);
            var member = db.Query("SELECT instance,character FROM qy_character WHERE role=$p0 ORDER BY instance LIMIT 1", Role)[0];
            var team = Of(("team_id", 1), ("name", Encoding.UTF8.GetBytes("Qyokala")), ("member_data", new[] { Of(("member_slot_id", 1), ("inst_id", member.I("instance")), ("character_id", member.I("character"))) }));
            db.Execute("INSERT OR IGNORE INTO qy_team VALUES($p0,$p1,1)", Role, catalog.Encode("msg.TeamData", team));
            var existingTeam = catalog.Decode("msg.TeamData", db.Query("SELECT data FROM qy_team WHERE role=$p0", Role).Single().Bytes("data"));
            db.Execute("INSERT OR IGNORE INTO qy_saved_team VALUES($p0,$p1,$p2)", Role, existingTeam.I("team_id"), catalog.Encode("msg.TeamData", existingTeam));
            if (created) { var q = content.Profile.Child("initial_quest"); Quests.Begin(q.I("task_type"), q.I("task_id")); }
        });
    }
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private int E(string type, string name) => catalog.Enum(type, name);
    private int Invalid => catalog.Code("ENM_TEXT_PARAM_NOT_VALID");
    private void Diagnose(string kind, Message fields)
    {
        fields["role_id"] = Role; fields["map_id"] = map; fields["conn_id"] = connection;
        diagnostic?.Invoke(kind, fields);
    }
    public List<Envelope>? Process(Envelope envelope)
    {
        if (!envelope.Header.TryGetValue(1, out var version) || version != 1) throw new ProtocolException("Unsupported application version");
        if (!catalog.Commands.TryGetValue(envelope.Command, out var command) || command.Type == null) return null;
        var name = command.Name; var request = catalog.Decode(envelope);
        lock (db.Sync)
        {
            if (phase == "connected" && name != "CS_ACCOUNT_LOGIN") throw new ProtocolException("Account login required");
            List<Envelope>? replies = null;
            var menuProgressRevision = economy.MenuProgressRevision();
            db.Atomic(() =>
            {
                var overflowBefore = economy.GachaOverflowQuantity();
                settleMapArrival = false;
                Quests.CurrentMap = phase == "entered" ? map : null;
                replies = Quests.FunctionRequest(name) ?? Exposure(name, request) ?? Quests.Affinity.Handle(name, request) ?? Quests.Letters.Handle(name, request) ?? Quests.Cases.Handle(name, request) ?? Quests.Handle(name, request) ?? rookieGuides.Handle(name, request) ?? economy.Handle(name, request) ?? worldClock.Handle(name, request) ?? cityActivities.Handle(name, request) ?? abyssAgenda.Handle(name, request) ?? social.Handle(name, request) ?? gacha.Handle(name, request) ?? Battle(name, request) ?? TeamTransition(name, request) ?? RegularTeams(name, request) ?? Savepoints(name, request) ?? FastTravel(name, request) ?? PatrolMonsters(name, request) ?? Features(name, request) ?? World(name, request);
                if (name == "CS_LOCATION_SYNC") { if (phase == "entered") RecordLocation(request); replies = []; }
                if (replies == null) return;
                if (phase == "entered" && name != "CS_LOCATION_SYNC") replies.AddRange(economy.DeliverGachaOverflow());
                var overflowAfter = economy.GachaOverflowQuantity();
                if (overflowAfter > overflowBefore) replies.Add(social.Notice("Full-stack gacha duplicate rewards were saved in the local overflow reserve. Use /gacha overflow to inspect them; they are delivered when inventory room opens."));
                if (phase == "entered") replies.AddRange(Quests.Pump(map));
                List<Envelope> output = [];
                foreach (var original in replies)
                {
                    var reply = Normalize(original); var replyName = catalog.Commands[reply.Command].Name; var message = catalog.Decode(reply);
                    output.Add(reply);
                    if (replyName == "SC_ACCOUNT_LOGIN" && message.I("result") == 0) state.SeedBot(Role);
                    if (replyName == "SC_CHARACTER_TEAMS" && message.I("result") == 0 && message.Child("cur_team").I("team_type") == E("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE")) normalTeam = message.Child("cur_team").Copy();
                    if (replyName == "SC_FIN_ENTER_MAP" && message.I("result") == 0)
                    {
                        Position.CurrentMap = message.I("map_id"); var b = message.Child("role_info").Child("base_info");
                        social.Profile = Of(("uid", b.I("role_id")), ("name", b.Bytes("role_name")), ("name_code", b.I("name_code")), ("level", b.Child("level_data").I("team_level")), ("world_level", b.Child("level_data").I("world_level_max")), ("gender", b.I("gender")));
                        if (settleMapArrival) output.AddRange(Quests.SettleMap(message.I("map_id")));
                    }
                }
                output.AddRange(economy.MenuProgressUpdates(menuProgressRevision));
                replies = output;
            }); return replies;
        }
    }
    public bool UdpLocation(Envelope envelope)
    {
        if (!envelope.Header.TryGetValue(1, out var version) || version != 1 || envelope.Command != catalog.Ids["CS_LOCATION_SYNC"]) throw new ProtocolException("Unsupported UDP application envelope");
        lock (db.Sync)
        {
            if (phase != "entered") throw new ProtocolException("World entry required for location");
            var persisted = false;
            db.Atomic(() => persisted = RecordLocation(catalog.Decode(envelope)));
            return persisted;
        }
    }
    private long SelectedMap()
    {
        _ = ParallelContext();
        var raw = db.Setting("quest_initial_map_" + Role); var saved = db.Query("SELECT map FROM qy_player WHERE id=$p0", Role).FirstOrDefault() ?? throw new ProtocolException("Stored world profile unavailable");
        var pending = PendingTravelDestination(saved.I("map"));
        if (pending != null) return pending.Value;
        var selected = saved.I("map");
        if (raw.Length != 0 && (raw.Length > 20 || !raw.All(b => b is >= (byte)'0' and <= (byte)'9') || !long.TryParse(Encoding.ASCII.GetString(raw), out selected))) throw new ProtocolException("Persisted quest map is invalid");
        if (!content.Travel.LoadableMaps.Contains(selected)) throw new ProtocolException("Map assets have not been verified"); return selected;
    }
    private (Message Data, long Slot) Team()
    {
        var row = db.Query("SELECT data,active_slot FROM qy_team WHERE role=$p0", Role).FirstOrDefault() ?? throw new ProtocolException("Stored team unavailable"); var bytes = row.Bytes("data");
        if (bytes.Length > 65536) throw new ProtocolException("Stored team exceeds bound"); var team = catalog.Decode("msg.TeamData", bytes); ValidateTeam(team);
        var slot = row.I("active_slot"); if (!team.Rows("member_data").Any(m => m.I("member_slot_id") == slot)) throw new ProtocolException("Stored active slot unavailable"); return (team, slot);
    }
    private void ValidateTeam(Message team)
    {
        var members = team.Rows("member_data");
        if (members.Length is < 1 or > 4 || team.I("team_id") is < 1 or > 32 || team.Bytes("name").Length > 128 || members.Select(m => m.I("inst_id")).Distinct().Count() != members.Length || members.Select(m => m.I("member_slot_id")).Distinct().Count() != members.Length) throw new ProtocolException("Team exceeds local limits");
        var owned = db.Query("SELECT instance,character FROM qy_character WHERE role=$p0", Role).ToDictionary(r => r.I("instance"), r => r.I("character"));
        if (members.Any(m => m.I("member_slot_id") is < 1 or > 4 || !owned.TryGetValue(m.I("inst_id"), out var c) || c != m.I("character_id"))) throw new ProtocolException("Team has an unowned character");
        economy.ValidateGems(team);
    }
    private Message CurrentTeam()
    {
        if (activeTemporaryTeam != null) return activeTemporaryTeam.Copy();
        var (data, slot) = Team(); return Of(("team_type", E("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE")), ("using_member_slot", slot), ("team_data", data), ("team_src", new Message()));
    }
    private static readonly Dictionary<string, string> EmptyReads = new()
    {
        ["CS_REQ_REDPOINT_LIST"] = "SC_RES_REDPOINT_LIST", ["CS_UNLOCK_DATA_GET"] = "SC_UNLOCK_DATA_GET", ["CS_LIMIT_GROUP_REQ"] = "SC_LIMIT_GROUP_RES", ["CS_TALENT_QUERY"] = "SC_TALENT_QUERY", ["CS_CONSTELLATION_QUERY_REQ"] = "SC_CONSTELLATION_QUERY_RSP"
    };
    private List<Envelope>? World(string name, Message request)
    {
        switch (name)
        {
            case "CS_ACCOUNT_LOGIN":
                phase = "account"; return [R("SC_ACCOUNT_LOGIN", ("result", 0), ("connect_identify_id", connection), ("world_id", WorldId), ("timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds()), ("userid", Encoding.ASCII.GetBytes("local")), ("brief_role", Of(("role_id", Role))))];
            case "CS_ROLE_LOGIN":
                if (request.I("role_id") != Role) return [R("SC_ROLE_LOGIN", ("result", catalog.Code("ENM_TEXT_RPC_GET_ROLE_DATA_ERROR")))];
                if (phase == "account") foreach (var recovery in Quests.RecoverInterruptedBattles()) Diagnose("QUEST_INTERRUPTED_BATTLE_RECOVERED", recovery);
                map = SelectedMap(); RepairLegacyStoryPosition(); (entryTeleport, entrySavepoint) = StoredEntryPoint(map); phase = "role"; return [R("SC_ROLE_LOGIN", ("result", 0), ("game_svr_url", Encoding.ASCII.GetBytes("127.0.0.1")), ("port", port), ("map_id", map), ("current_savepoint", 0), ("login_id", connection), ("is_inited_name", true))];
            case "CS_REQ_ROLE_LOGOUT": return Logout(request);
            case "CS_ENTER_MAP": case "CS_FIN_ENTER_MAP":
                return MapTravel(name, request);
            case "CS_OUTSIDE_ATTRIB_QUERY":
                var owned = db.Query("SELECT instance,character,level FROM qy_character WHERE role=$p0", Role).ToDictionary(r => r.I("instance")); var ids = request.Numbers("inst_id"); if (ids.Length == 0) ids = owned.Keys.ToArray();
                if (ids.Length > 128 || ids.Distinct().Count() != ids.Length || ids.Any(id => !owned.ContainsKey(id) && !temporaryCharacters.ContainsKey(id))) return [R("SC_OUTSIDE_ATTRIB_QUERY", ("result", Invalid))];
                List<Message> attributes = [];
                foreach (var id in ids)
                {
                    if (temporaryCharacters.TryGetValue(id, out var temporary)) { attributes.Add(Of(("inst_id", id), ("attrib_data", temporary.Rows("attrib_data")))); continue; }
                    var a = economy.Attributes(id); if (a == null) return [R("SC_OUTSIDE_ATTRIB_QUERY", ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")))]; attributes.Add(Of(("inst_id", id), ("attrib_data", a)));
                }
                return [R("SC_OUTSIDE_ATTRIB_QUERY", ("result", 0), ("data", attributes.ToArray()))];
            case "CS_CHARACTER_TEAMS": return [R("SC_CHARACTER_TEAMS", ("result", 0), ("teams", new[] { Team().Data }), ("cur_team", CurrentTeam()))];
            case "CS_CHARACTER_UPDATE_TEAM":
                var team = request.Child("team_data"); try { ValidateTeam(team); } catch (ProtocolException) { return [R("SC_CHARACTER_UPDATE_TEAM", ("result", Invalid))]; }
                var slot = team.Rows("member_data")[0].I("member_slot_id"); db.Execute("UPDATE qy_team SET data=$p0,active_slot=$p1 WHERE role=$p2", catalog.Encode("msg.TeamData", team), slot, Role);
                return [R("SC_CHARACTER_UPDATE_TEAM", ("result", 0), ("team_data", team), ("using_member_slot", slot)), R("SC_CHARACTER_TEAMS", ("result", 0), ("teams", new[] { team }), ("cur_team", CurrentTeam()))];
            case "CS_PAK_KEY_QUERY": return [R("SC_PAK_KEY_NTF", ("result", 0), ("is_finished", true))];
            case "CS_IDLE_STATE_REPORT_REQ": return [R("SC_IDLE_STATE_REPORT_RSP", ("result", 0), ("is_idle", request.Flag("is_idle")))];
        }
        var startupReplies = startup.Handle(name, request); if (startupReplies != null) return startupReplies;
        if (EmptyReads.TryGetValue(name, out var emptyResponse)) return [R(emptyResponse, ("result", 0))];
        var unavailable = catalog.Responses.Reject(name, request, catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"));
        if (unavailable != null)
        {
            var contract = catalog.Responses.Pairs[name];
            Diagnose("APPLICATION_UNSUPPORTED", Of(("request_command", name), ("response_command", contract.Response), ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")), ("reason", "Feature handler is unavailable; native request receives an explicit error instead of waiting indefinitely"), ("contract_evidence", contract.Evidence)));
            return [unavailable];
        }
        return null;
    }
    private Envelope Normalize(Envelope reply)
    {
        var name = catalog.Commands[reply.Command].Name;
        if (name is not ("SC_ROLE_LOGIN" or "SC_MAP_READY_NTF" or "SC_ENTER_MAP" or "SC_FIN_ENTER_MAP")) return reply;
        var m = catalog.Decode(reply); if (m.I("result") != 0) return reply; var type = catalog.Type(reply.Command); var target = map; m["map_id"] = target;
        foreach (var field in new[] { "world_map_id", "current_savepoint", "savepoint_id", "teleport_id" }) if (catalog.Has(type, field)) m[field] = field switch { "world_map_id" => MainWorldMap(target), "current_savepoint" => entrySavepoint > 0 ? entrySavepoint : CurrentSavepoint(), "savepoint_id" => entrySavepoint, "teleport_id" => entryTeleport, _ => 0L };
        if (catalog.Has(type, "unlocked_savepoints")) m["unlocked_savepoints"] = UnlockedSavepoints().Cast<object>().ToArray();
        if (catalog.Has(type, "unlocked_teleport_id_list")) m["unlocked_teleport_id_list"] = UnlockedTeleports().Cast<object>().ToArray();
        if (catalog.Has(type, "born_pos_type"))
        {
            m["born_pos_type"] = E("EnmBornPosType", "ENM_BORN_DEFAULT_POS"); var position = Quests.ActiveSpawn(target) ?? ParallelReturnPosition(target) ?? (SuppressReturnPosition(target) ? null : Position.Position(target));
            if (entryTeleport > 0) m["born_pos_type"] = E("EnmBornPosType", "ENM_BORN_TELEPORT");
            else if (entrySavepoint > 0) m["born_pos_type"] = E("EnmBornPosType", "ENM_BORN_SAVE_POINT");
            else if (position != null)
            {
                m["born_pos_type"] = E("EnmBornPosType", "ENM_BORN_POSITION"); m["last_logout_location"] = position.Child("position");
                if (catalog.Has(type, "rotation") && position.ContainsKey("rotation")) m["rotation"] = position.Child("rotation");
            }
        }
        if (catalog.Has(type, "task_data")) m["task_data"] = Quests.TaskData();
        return new(reply.Header, catalog.Encode(type, m, true));
    }
}
