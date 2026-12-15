using System.Text.Json;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class WorldClock(Catalog catalog, ProfileStore db, Content content, long role, Func<long?> currentMap, Func<DateTimeOffset>? clock = null, Action<string, Message>? diagnostic = null)
{
    private const long MinutesPerDay = 1440; // Native time and request units are minutes.
    private string Key => "world_clock_" + role;
    private long Now => (clock?.Invoke() ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
    private Message State(long now)
    {
        var bytes = db.Setting(Key);
        if (bytes.Length == 0)
        {
            var initial = content.InitialCharacter.Child("world_time");
            var first = Of(("minutes", initial.I("minutes")), ("weather", initial.I("weather")), ("anchor", now), ("observed", now), ("locked", false));
            db.SetSetting(Key, JsonSerializer.SerializeToUtf8Bytes(first)); return first;
        }
        var state = Message.Json(bytes);
        if (!state.Keys.ToHashSet().SetEquals(["minutes", "weather", "anchor", "observed", "locked"]) || state["locked"] is not bool || state.I("minutes") is < 0 or >= MinutesPerDay || !content.WorldMechanics.WeatherTypes.Contains(state.I("weather")) || state.I("anchor") is < 0 or > 253402300799999 || state.I("observed") < state.I("anchor") || state.I("observed") > 253402300799999)
            throw new ProtocolException("Stored world clock is invalid");
        if (now > state.I("observed")) { state["observed"] = now; db.SetSetting(Key, JsonSerializer.SerializeToUtf8Bytes(state)); }
        return state;
    }
    private long Minutes(Message state, long now)
    {
        if (state.Flag("locked")) return state.I("minutes");
        var elapsed = Math.Max(now, state.I("observed")) - state.I("anchor");
        var passed = (long)Math.Floor(elapsed / 60000d * content.WorldMechanics.GameTimeRate);
        return (state.I("minutes") + passed) % MinutesPerDay;
    }
    private bool TrackedTask(long map)
        => db.Query("SELECT 1 FROM offline_quest_track t JOIN offline_quest q ON q.role=t.role AND q.type=t.type AND q.task=t.task WHERE t.role=$p0 AND t.map IN ($p1,$p2) AND q.activated=1 AND q.finished=0 LIMIT 1", role, map, content.Maps[map].I("WorldID")).Length != 0;
    public Message MapInfo()
    {
        var now = Now; var state = State(now);
        return Of(("current_gametime", Minutes(state, now)), ("current_weather", state.I("weather")));
    }
    public List<Envelope> ApplyQuest(long? minutes = null, long? weather = null)
    {
        if (minutes == null && weather == null || minutes is < 0 or >= MinutesPerDay || weather != null && !content.WorldMechanics.WeatherTypes.Contains(weather.Value))
            throw new ArgumentException("Authored quest clock parameters are invalid.");
        var now = Now;
        var state = State(now);
        var effectiveNow = Math.Max(now, state.I("observed"));
        var target = minutes ?? Minutes(state, now);
        var selectedWeather = weather ?? state.I("weather");
        var updated = Of(("minutes", target), ("weather", selectedWeather), ("anchor", effectiveNow), ("observed", effectiveNow), ("locked", state.Flag("locked")));
        db.SetSetting(Key, JsonSerializer.SerializeToUtf8Bytes(updated));
        return [catalog.Reply("SC_GAMETIME_SLIP_NTF", Of(("slip_to_time", target), ("cur_weather", selectedWeather)))];
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_GAMETIME_ALIGN_REQ" or "CS_GAMETIME_SETUP_REQ")) return null;
        var now = Now;
        if (name == "CS_GAMETIME_ALIGN_REQ")
        {
            var state = State(now);
            return [catalog.Reply("SC_GAMETIME_ALIGN_RSP", Of(("cur_time", Minutes(state, now)), ("cur_weather", state.I("weather"))))];
        }
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); var reason = catalog.Enum("EnmGameTimeLockReason", "ENM_GAME_TIME_LOCK_REASON_TRACKED_TASK");
        var hasLock = request.ContainsKey("lock"); var hasUnlock = request.ContainsKey("unlock"); var target = request.I("slip_to_time"); var weather = request.I("weather"); var map = currentMap();
        var result = invalid;
        Message response = Of(("result", result));
        if (map == null || !content.Maps.ContainsKey(map.Value) || target is < 0 or >= MinutesPerDay * 2 || weather != 0 && !content.WorldMechanics.WeatherTypes.Contains(weather) || hasLock && hasUnlock || hasLock && request.I("lock") != reason || hasUnlock && request.I("unlock") != reason)
            return [catalog.Reply("SC_GAMETIME_SETUP_RES", response)];
        if (hasLock && !TrackedTask(map.Value)) return [catalog.Reply("SC_GAMETIME_SETUP_RES", Of(("result", catalog.Code("ENM_TEXT_TASK_TRACK_NOT_TRACKED"))))];
        db.Atomic(() =>
        {
            var state = State(now);
            if (hasUnlock && !state.Flag("locked")) { result = catalog.Code("ENM_TEXT_TASK_TRACK_TOD_NOT_LOCKED"); return; }
            if (!hasLock && !hasUnlock && state.Flag("locked")) { result = catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER"); return; }
            // Weather zero selects a valid server weather. Local policy retains the current valid weather.
            if (weather == 0) weather = state.I("weather");
            var effectiveNow = Math.Max(now, state.I("observed"));
            var updated = Of(("minutes", target % MinutesPerDay), ("weather", weather), ("anchor", effectiveNow), ("observed", effectiveNow), ("locked", hasLock || !hasUnlock && state.Flag("locked")));
            db.SetSetting(Key, JsonSerializer.SerializeToUtf8Bytes(updated)); result = 0;
            response = Of(("result", 0), ("slip_to_time", target), ("weather", weather));
            if (hasLock) response["lock"] = reason;
            if (hasUnlock) response["unlock"] = reason;
        });
        response["result"] = result;
        diagnostic?.Invoke(result == 0 ? "WORLD_CLOCK_UPDATED" : "WORLD_CLOCK_REJECTED", Of(("result", result), ("requested_minutes", target), ("weather", weather), ("locked", hasLock), ("unlocked", hasUnlock)));
        return [catalog.Reply("SC_GAMETIME_SETUP_RES", response)];
    }
}
