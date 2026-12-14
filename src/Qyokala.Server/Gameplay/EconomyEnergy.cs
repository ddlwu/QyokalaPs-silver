using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private long EnergyConstant(string name)
    {
        var raw = content.Systems.Tables.Rows("p_serverglobalconfig").Single(r => r.Text("Key") == name).Text("Value");
        if (!decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value != decimal.Truncate(value) || value is <= 0 or > 1_000_000)
            throw new ProtocolException("Energy constant is outside verified bounds");
        return (long)value;
    }
    private long EnergyTime => (clock?.Invoke() ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
    private Message Energy()
    {
        var now = EnergyTime;
        // Existing profiles did not persist stamina. Initialize at zero rather than
        // inventing an official starter reward; natural recovery or item grants apply.
        db.Execute("INSERT OR IGNORE INTO qy_energy(role,stamina,anchor) VALUES($p0,0,$p1)", role, now);
        var row = db.Query("SELECT stamina,anchor,satiety FROM qy_energy WHERE role=$p0", role).Single();
        var stamina = row.I("stamina"); var anchor = row.I("anchor");
        var capacity = EnergyConstant("StaminaRegenMax"); var maximum = EnergyConstant("MaxStamina"); var interval = EnergyConstant("StaminaRegenInterval");
        if (stamina > maximum || row.I("satiety") > EnergyConstant("SatietyLimit") || anchor > now + 86400) throw new ProtocolException("Stored energy state exceeds bounds");
        var recovered = Math.Min(Math.Max(0, capacity - stamina), Math.Max(0, now - anchor) / interval);
        if (recovered > 0)
        {
            stamina += recovered; anchor = stamina >= capacity ? now : checked(anchor + recovered * interval);
            db.Execute("UPDATE qy_energy SET stamina=$p0,anchor=$p1 WHERE role=$p2", stamina, anchor, role);
        }
        var full = stamina >= capacity ? 0 : checked(anchor + (capacity - stamina) * interval);
        return Of(("stamina", stamina), ("anchor", anchor), ("satiety", row.I("satiety")), ("full", full));
    }
    public Message EnergyConfig() => Of(("satiety_limit", EnergyConstant("SatietyLimit")), ("stamina_regen_max", EnergyConstant("StaminaRegenMax")), ("max_stamina", EnergyConstant("MaxStamina")), ("stamina_regen_interval", EnergyConstant("StaminaRegenInterval")));
    public Message[] PlayerAttributes()
    {
        var state = Energy();
        return [Of(("attr_type", catalog.Enum("PlayerAttrType", "ENM_PLAYER_ATTR_SATIETY")), ("value_int32", state.I("satiety"))),
            Of(("attr_type", catalog.Enum("PlayerAttrType", "ENM_PLAYER_ATTR_STAMINA_CUR")), ("value_int32", state.I("stamina"))),
            Of(("attr_type", catalog.Enum("PlayerAttrType", "ENM_PLAYER_ATTR_STAMINA_FULLTIME")), ("value_int64", state.I("full")))];
    }
    private void AddStamina(long amount, List<Envelope> changes)
    {
        if (amount <= 0) throw new ArgumentException("Stamina amount must be positive.");
        var state = Energy(); var maximum = EnergyConstant("MaxStamina");
        if (amount > maximum - state.I("stamina")) throw new ArgumentException("Stamina exceeds its authored capacity.");
        var anchor = state.I("stamina") + amount >= EnergyConstant("StaminaRegenMax") ? EnergyTime : state.I("anchor");
        db.Execute("UPDATE qy_energy SET stamina=stamina+$p0,anchor=$p1 WHERE role=$p2", amount, anchor, role);
        changes.Add(R("SC_PLAYER_ATTR_UPDATE_NTF", ("update_attrs", PlayerAttributes())));
    }
    public (string Text, List<Envelope> Notifications) MaximumStamina()
    {
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            var needed = EnergyConstant("MaxStamina") - Energy().I("stamina");
            if (needed > 0) AddStamina(needed, changes);
        });
        return ($"Local admin: stamina {Energy().I("stamina")}/{EnergyConstant("MaxStamina")}; natural recovery stops at {EnergyConstant("StaminaRegenMax")}.", changes);
    }
}
