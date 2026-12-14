using System.Text.Json;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private string VehicleEquippedKey => "vehicle_equipped_" + role;
    private Message Vehicle(long uid)
    {
        var row = db.Query("SELECT uid,template FROM qy_vehicle WHERE role=$p0 AND uid=$p1", role, uid).SingleOrDefault() ?? throw new ProtocolException("Vehicle instance is not owned");
        if (!content.WorldMechanics.Vehicles.ContainsKey(row.I("template"))) throw new ProtocolException("Vehicle instance template is unavailable");
        var skins = Unlocks("vehicle_skin").Where(id => content.WorldMechanics.VehicleSkins.GetValueOrDefault(id)?.I("VehicleType") == row.I("template")).ToArray();
        return Of(("uid", uid), ("id", row.I("template")), ("skin_ids", skins));
    }
    private Message VehicleEquipped()
    {
        var bytes = db.Setting(VehicleEquippedKey); if (bytes.Length == 0) return new();
        var equipped = Message.Json(bytes);
        if (!equipped.Keys.ToHashSet().SetEquals(["uid", "id", "skin_id"])) throw new ProtocolException("Stored equipped vehicle shape is invalid");
        var owned = Vehicle(equipped.I("uid"));
        if (equipped.I("id") != owned.I("id") || !owned.Numbers("skin_ids").Contains(equipped.I("skin_id"))) throw new ProtocolException("Equipped vehicle skin is not owned");
        return equipped;
    }
    private bool GrantVehicleSkin(long item, Message definition, long count, string source, int reason, List<Envelope> changes)
    {
        if (definition.I("UseType") != Effect("AddVehicleSkin")) return false;
        Quantity(count, 1); var skin = definition.Numbers("Param").Single(); var template = content.WorldMechanics.VehicleSkins[skin].I("VehicleType");
        var fresh = !HasUnlock("vehicle_skin", skin);
        db.Execute("DELETE FROM offline_inventory WHERE role=$p0 AND item=$p1", role, item);
        if (!fresh) { Audit(source, item, 0, 1); return true; }
        var added = db.Execute("INSERT OR IGNORE INTO qy_vehicle(role,template) VALUES($p0,$p1)", role, template) == 1;
        var uid = db.Query("SELECT uid FROM qy_vehicle WHERE role=$p0 AND template=$p1", role, template).Single().I("uid");
        db.Execute("INSERT INTO qy_unlock VALUES($p0,'vehicle_skin',$p1)", role, skin); Audit(source, item, 1, 1);
        if (added) changes.Add(R("SC_VEHICLE_ADD_NOTIFY", ("new_one", Vehicle(uid)), ("reason", reason)));
        else changes.Add(R("SC_VEHICLE_SKIN_ADD_NOTIFY", ("uid", uid), ("new_skin_id", skin), ("reason", reason)));
        return true;
    }
    private List<Envelope>? Vehicles(string name, Message request)
    {
        if (name == "CS_VEHICLE_DATA_REQ")
        {
            var owned = db.Query("SELECT uid FROM qy_vehicle WHERE role=$p0 ORDER BY uid", role).Select(r => Vehicle(r.I("uid"))).ToArray();
            var ids = owned.Select(r => r.I("id")).ToHashSet();
            var unowned = content.WorldMechanics.Vehicles.Keys.Where(id => !ids.Contains(id)).Order().Select(id => Of(("uid", 0), ("id", id), ("skin_ids", Array.Empty<long>()))).ToArray();
            return [R("SC_VEHICLE_DATA_RSP", ("result", 0), ("equipped", VehicleEquipped()), ("vehicle_data", Of(("owned", owned), ("unowned", unowned))))];
        }
        if (name == "CS_VEHICLE_HORSE_PARAM_REQ")
            return [R("SC_VEHICLE_HORSE_PARAM_RSP", ("result", 0), ("butler", Of(("riding_cost_reduce_ratio", 0))))];
        if (name != "CS_VEHICLE_CHANGE_REQ") return null;
        var uid = request.I("uid"); var skin = request.I("skin_id");
        if (uid == 0 && skin == 0)
        {
            db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", VehicleEquippedKey);
            return [R("SC_VEHICLE_CHANGE_RSP", ("result", 0), ("uid", 0), ("skin_id", 0))];
        }
        var vehicle = db.Query("SELECT template FROM qy_vehicle WHERE role=$p0 AND uid=$p1", role, uid).SingleOrDefault();
        if (vehicle == null || !HasUnlock("vehicle_skin", skin) || !content.WorldMechanics.VehicleSkins.TryGetValue(skin, out var row) || row.I("VehicleType") != vehicle.I("template"))
            return [R("SC_VEHICLE_CHANGE_RSP", ("result", Invalid), ("uid", uid), ("skin_id", skin))];
        var equipped = Of(("uid", uid), ("id", vehicle.I("template")), ("skin_id", skin)); db.SetSetting(VehicleEquippedKey, JsonSerializer.SerializeToUtf8Bytes(equipped));
        return [R("SC_VEHICLE_CHANGE_RSP", ("result", 0), ("uid", uid), ("skin_id", skin))];
    }
}
