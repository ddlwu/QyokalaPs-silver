using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class Startup(Catalog catalog, ProfileStore db, Content content, long role)
{
    public Message Settings()
    {
        var version = db.Query("SELECT version FROM qy_setting_version WHERE role=$p0", role).FirstOrDefault()?.I("version") ?? 0;
        var modules = db.Query("SELECT module,version FROM qy_setting_module WHERE role=$p0 ORDER BY module", role).Select(m => Of(
            ("module_type", m.I("module")), ("sub_version", m.I("version")), ("settings", db.Query("SELECT key,value FROM qy_setting_entry WHERE role=$p0 AND module=$p1 ORDER BY key", role, m.I("module"))))).ToArray();
        return Of(("version", version), ("modules", modules), ("custom_settings", db.Query("SELECT key,value,version FROM qy_custom_setting WHERE role=$p0 ORDER BY key", role)));
    }
    private static void Validate(Message fields)
    {
        var modules = fields.Rows("modules"); var custom = fields.Rows("custom_settings");
        if (modules.Length > 32 || custom.Length > 256 || modules.Select(m => m.I("module_type")).Distinct().Count() != modules.Length || custom.Select(c => c.I("key")).Distinct().Count() != custom.Length) throw new ProtocolException("Settings count or duplicate key exceeds local limits");
        var total = 0;
        foreach (var m in modules)
        {
            var entries = m.Rows("settings"); if (entries.Length > 256 || entries.Select(e => e.I("key")).Distinct().Count() != entries.Length) throw new ProtocolException("Module settings exceed local limits");
            foreach (var e in entries) { var size = e.Bytes("value").Length; if (size > 4096) throw new ProtocolException("Setting value exceeds bound"); total += size; }
        }
        foreach (var e in custom) { var size = e.Bytes("value").Length; if (size > 4096) throw new ProtocolException("Custom setting exceeds bound"); total += size; }
        if (total > 1024 * 1024) throw new ProtocolException("Settings exceed aggregate storage bound");
    }
    private void Save(Message request)
    {
        var changes = Of(("version", request.I("version")), ("modules", request.Rows("changes")), ("custom_settings", request.Rows("custom_settings"))); Validate(changes);
        db.Atomic(() =>
        {
            db.Execute("INSERT INTO qy_setting_version VALUES($p0,$p1) ON CONFLICT(role) DO UPDATE SET version=excluded.version", role, request.I("version"));
            foreach (var m in changes.Rows("modules"))
            {
                var kind = m.I("module_type"); db.Execute("INSERT INTO qy_setting_module VALUES($p0,$p1,$p2) ON CONFLICT(role,module) DO UPDATE SET version=excluded.version", role, kind, m.I("sub_version"));
                foreach (var e in m.Rows("settings")) db.Execute("INSERT INTO qy_setting_entry VALUES($p0,$p1,$p2,$p3) ON CONFLICT(role,module,key) DO UPDATE SET value=excluded.value", role, kind, e.I("key"), e.Bytes("value"));
            }
            foreach (var e in changes.Rows("custom_settings")) db.Execute("INSERT INTO qy_custom_setting VALUES($p0,$p1,$p2,$p3) ON CONFLICT(role,key) DO UPDATE SET value=excluded.value,version=excluded.version", role, e.I("key"), e.Bytes("value"), e.I("version"));
            Validate(Settings());
        });
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (content.Contracts.Child("reads").TryGetValue(name, out var contract))
        {
            var row = (object[])contract; var fields = ((Message)row[1]).Copy();
            if (name == "CS_GAMETIME_ALIGN_REQ") fields = Of(("cur_time", content.InitialCharacter.Child("world_time").I("minutes")), ("cur_weather", content.InitialCharacter.Child("world_time").I("weather")));
            return [catalog.Reply((string)row[0], fields)];
        }
        switch (name)
        {
            case "CS_MAIL_GET_LIST": return [catalog.Reply("SC_MAIL_GET_LIST", Of(("from_mail_id", request.I("from_mail_id")), ("count", 0)))];
            case "CS_REQ_SETTING": var fields = Settings(); Validate(fields); fields["result"] = 0; return [catalog.Reply("SC_RES_SETTING", fields)];
            case "CS_REQ_SET_SETTING":
                try { Save(request); return [catalog.Reply("SC_RES_SET_SETTING", Of(("result", 0)))]; }
                catch (ProtocolException) { return [catalog.Reply("SC_RES_SET_SETTING", Of(("result", catalog.Code("ENM_TEXT_PARAM_NOT_VALID"))))]; }
            default: return null;
        }
    }
}
