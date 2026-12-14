using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class EnergyChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "energy.sqlite3"); var schema = Path.Combine(data, "schema.sql");
        var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero); const long role = GameApplication.Role;
        var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        using (var db = new ProfileStore(path, schema))
        {
            _ = new GameApplication(catalog, db, content, 85, 30014); var economy = new Economy(catalog, db, content, role, () => now);
            long Stamina() => economy.PlayerAttributes().Single(r => r.I("attr_type") == catalog.Enum("PlayerAttrType", "ENM_PLAYER_ATTR_STAMINA_CUR")).I("value_int32");
            long FullTime() => economy.PlayerAttributes().Single(r => r.I("attr_type") == catalog.Enum("PlayerAttrType", "ENM_PLAYER_ATTR_STAMINA_FULLTIME")).I("value_int64");
            var config = economy.EnergyConfig();
            check(config.I("stamina_regen_max") == 240 && config.I("max_stamina") == 9999 && config.I("stamina_regen_interval") == 360 && config.I("satiety_limit") == 200, "Energy globals match recovered build constants exactly");
            check(Stamina() == 0 && FullTime() == now.ToUnixTimeSeconds() + 240 * 360, "An uninitialized profile receives the explicit local zero-stamina policy and correct recovery deadline");
            now = now.AddSeconds(359); check(Stamina() == 0, "Stamina cannot recover before its full interval");
            now = now.AddSeconds(1); check(Stamina() == 1, "One interval recovers exactly one stamina");
            var grant = economy.Grant(770003, 59, "fixture:stamina", gm);
            check(Stamina() == 60 && economy.Stack(770003) == 0 && grant.Single().Command == catalog.Ids["SC_PLAYER_ATTR_UPDATE_NTF"], "Automatic stamina grants update native attributes without bag aliases");
            economy.Grant(21308001, 2, "fixture:stamina-item", gm);
            now = now.AddSeconds(359); var beforeUseFull = FullTime();
            var used = economy.Handle("CS_ITEM_USE_COUNT", Of(("item_id", 21308001), ("item_num", 2)))!;
            check(catalog.Decode(used[0]).I("result") == 0 && Stamina() == 180 && economy.Stack(21308001) == 0, "Stamina consumable applies its declared 60 per item and consumes the exact count");
            check(FullTime() == beforeUseFull - 120 * 360, "Stamina consumable preserves the partial natural-recovery interval");
            now = now.AddSeconds(1); check(Stamina() == 181, "The partially elapsed recovery interval completes after the stamina grant");
            now = now.AddSeconds(360 * 120); check(Stamina() == 240 && FullTime() == 0, "Natural recovery saturates at its authored regeneration capacity");
            economy.Grant(770003, 100, "fixture:over-natural-cap", gm);
            now = now.AddDays(1); check(Stamina() == 340 && FullTime() == 0, "Item stamina above the natural cap is retained without extra regeneration");
            check(economy.MaximumStamina().Notifications.Count == 1 && Stamina() == 9999 && economy.MaximumStamina().Notifications.Count == 0, "Admin stamina maximum follows the authored total cap and is idempotent");
            economy.Grant(21308001, 1, "fixture:over-cap-consumable", gm);
            var audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n");
            used = economy.Handle("CS_ITEM_USE_COUNT", Of(("item_id", 21308001), ("item_num", 1)))!;
            check(catalog.Decode(used[0]).I("result") != 0 && Stamina() == 9999 && economy.Stack(21308001) == 1 && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n") == audit, "Over-cap consumable use preserves the item, energy and audit trail");
            var rejected = false; try { economy.Grant(770003, 1, "fixture:energy-overflow", gm); } catch (ArgumentException) { rejected = true; }
            check(rejected && Stamina() == 9999, "Direct stamina grants cannot overflow the configured cap");
        }
        using (var db = new ProfileStore(path, schema))
        {
            var economy = new Economy(catalog, db, content, role, () => now);
            check(economy.PlayerAttributes().Single(r => r.I("attr_type") == 3).I("value_int32") == 9999 && economy.Stack(21308001) == 1, "Energy and unconsumed item survive database reopen");
        }
    }
}
