using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public enum BulkGrantCategory { All, Characters, Weapons, Currency, Costumes }

public sealed partial class Economy
{
    // Local administrator targets, not official drop amounts or progression rewards.
    public const long BulkCurrencyTarget = 1_000_000;
    private const long BulkMaterialTarget = 999;

    public (string Text, List<Envelope> Notifications) GiveAll(BulkGrantCategory category = BulkGrantCategory.All, long currencyTarget = BulkCurrencyTarget)
    {
        if (!Enum.IsDefined(category)) throw new ArgumentException("Unknown bulk grant category.");
        if (currencyTarget is < 1 or > BulkCurrencyTarget) throw new ArgumentException($"Currency target must be between 1 and {BulkCurrencyTarget}.");
        var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        var candidates = content.Items.OrderBy(p => p.Key).Where(p => Included(p.Key, p.Value)).ToArray();
        var eligible = candidates.Where(p => Supports(p.Key, out _)).ToArray();
        var updated = 0; var gated = candidates.Length - eligible.Length;
        List<Envelope> notifications = []; string summary = "";
        db.Atomic(() =>
        {
            var equipment = db.Query("SELECT DISTINCT template FROM qy_equipment WHERE role=$p0", role).Select(r => r.I("template")).ToHashSet();
            var motives = db.Query("SELECT DISTINCT template FROM qy_motive WHERE role=$p0", role).Select(r => r.I("template")).ToHashSet();
            var characters = db.Query("SELECT character FROM qy_character WHERE role=$p0", role).Select(r => r.I("character")).ToHashSet();
            List<Envelope> changes = [];
            foreach (var (id, definition) in eligible)
            {
                var use = definition.I("UseType"); var parameter = definition.Numbers("Param").FirstOrDefault(); long amount;
                if (Definitions.CurrencyItems.TryGetValue(id, out var type))
                {
                    var balance = Balance(type); var limit = CurrencyLimit(type);
                    if (balance > limit) throw new ProtocolException("Stored currency exceeds its verified holding limit");
                    amount = Math.Max(0, Math.Min(currencyTarget, limit) - balance);
                }
                else if (use == Effect("AddEquipment")) amount = equipment.Add(parameter) ? 1 : 0;
                else if (use == Effect("AddMotive")) amount = motives.Add(parameter) ? 1 : 0;
                else if (content.Collectibles.CosmeticEffects.TryGetValue(use, out var cosmetic)) amount = HasUnlock(cosmetic, parameter) ? 0 : 1;
                else if (use == Effect("AddCharacterSkin")) amount = HasUnlock("character_skin", parameter) ? 0 : 1;
                else if (use == Effect("AddVehicleSkin")) amount = HasUnlock("vehicle_skin", parameter) ? 0 : 1;
                else if (use == Effect("OpenBookUI") && content.Collectibles.BookItems.Contains(id)) amount = Stack(id) == 0 ? 1 : 0;
                else if (use == Effect("ConvertFurniture")) amount = FurnitureCount(parameter) == 0 ? 1 : 0;
                else if (use == Effect("AddSilverCreature")) amount = OwnedQuantity(id) == 0 ? 1 : 0;
                else if (definition.Flag("AutoUse") && use == Effect("AddCharacter")) amount = characters.Add(parameter) ? 1 : 0;
                else if (definition.Flag("AutoUse") && use == Effect("UnlockComposeRecipe")) amount = db.Query("SELECT 1 FROM qy_recipe WHERE role=$p0 AND recipe=$p1", role, parameter).Length == 0 ? 1 : 0;
                else if (definition.Flag("AutoUse") && use is not 0) { gated++; continue; }
                else amount = Math.Max(0, Math.Min(BulkMaterialTarget, definition.I("HoldLimit")) - Stack(id));
                if (amount == 0) continue;
                changes.AddRange(Grant(id, amount, "gm:give-all", reason)); updated++;
            }
            if (category is BulkGrantCategory.All or BulkGrantCategory.Costumes) GrantMotiveSkins(changes);
            notifications = Batch(changes);
            if (notifications.Any(n => n.Body.Length > Wire.MaxBytes)) throw new ProtocolException("Bulk notification exceeds the transport bound");

            List<string> coverage = [];
            void Ownership(string name, string effect, Func<long, bool> owns)
            {
                var targets = eligible.Where(p => p.Value.I("UseType") == Effect(effect)).Select(p => p.Value.Numbers("Param").Single()).Distinct().ToArray();
                if (targets.Length != 0) coverage.Add($"{name} {targets.Count(owns)}/{targets.Length}");
            }
            Ownership("characters", "AddCharacter", characters.Contains);
            Ownership("equipment", "AddEquipment", equipment.Contains);
            Ownership("motives", "AddMotive", motives.Contains);
            Ownership("costumes", "AddCharacterSkin", id => HasUnlock("character_skin", id));
            if (category is BulkGrantCategory.All or BulkGrantCategory.Costumes)
            {
                var skins = AvailableMotiveSkins();
                coverage.Add($"motive skins {skins.Count(id => HasUnlock("motive_skin", id))}/{skins.Length}");
            }
            var currencies = eligible.Where(p => Definitions.CurrencyItems.ContainsKey(p.Key)).Select(p => Definitions.CurrencyItems[p.Key]).Distinct().ToArray();
            if (currencies.Length != 0) coverage.Add($"currencies {currencies.Count(type => Balance(type) >= Math.Min(currencyTarget, CurrencyLimit(type)))}/{currencies.Length}");
            var label = category == BulkGrantCategory.All ? "/give all" : "/give all " + category.ToString().ToLowerInvariant();
            summary = $"{label}: {string.Join("; ", coverage)}. {updated} item IDs updated; {gated} automatic or unavailable effects gated.";
            if (category is BulkGrantCategory.All or BulkGrantCategory.Currency) summary += $" Currency target {currencyTarget} per type, capped by holding limits.";
            if (category == BulkGrantCategory.All) summary += $" Materials up to {BulkMaterialTarget} per stack.";
        });
        return (summary, notifications);

        bool Included(long id, Message definition)
        {
            var use = definition.I("UseType");
            return category switch
            {
                BulkGrantCategory.All => true,
                BulkGrantCategory.Characters => use == Effect("AddCharacter") && definition.Flag("AutoUse"),
                BulkGrantCategory.Weapons => use == Effect("AddEquipment") || use == Effect("AddMotive"),
                BulkGrantCategory.Currency => Definitions.CurrencyItems.ContainsKey(id),
                BulkGrantCategory.Costumes => use == Effect("AddCharacterSkin") || use == Effect("AddVehicleSkin"),
                _ => false
            };
        }
    }
}
