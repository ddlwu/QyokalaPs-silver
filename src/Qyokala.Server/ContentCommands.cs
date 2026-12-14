using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server;

public static class ContentCommands
{
    public static Message Audit(Content content)
    {
        var economy = content.Economy;
        var rewards = content.Tasks.Values.Select(t => t.I("reward_id")).Where(id => id > 0).Distinct().Order().ToArray();
        var missingRewards = rewards.Where(id => !economy.SystemDrops.ContainsKey(id) && !economy.MonoDrops.ContainsKey(id)).ToArray();
        var rewardCoverage = rewards.Select(id =>
        {
            var issues = new HashSet<string>();
            try { foreach (var item in economy.FixedDrop(id)) if (!Economy.Supports(content, item.Item, out var reason)) issues.Add($"item {item.Item}: {reason}"); }
            catch (ArgumentException e) { issues.Add(e.Message); }
            return Of(("reward_id", id), ("grant_handlers_available", issues.Count == 0), ("issues", issues.Order().Cast<object>().ToArray()));
        }).ToArray();
        var unsupported = content.Items.Keys.Order().Select(id => (Id: id, Supported: Economy.Supports(content, id, out _))).Where(p => !p.Supported).Select(p =>
        {
            Economy.Supports(content, p.Id, out var reason); return Of(("item_id", p.Id), ("use_type", content.Items[p.Id].I("UseType")), ("reason", reason));
        }).ToArray();
        var serverTypes = content.Actions.Values.GroupBy(a => a.I("server_target_type")).OrderBy(g => g.Key).Select(g => Of(("type", g.Key), ("actions", g.Count()),
            ("implemented", content.QuestActions.Handles(g.Key)), ("runtime_verified", g.Key is 0 or 4 or 46 || content.QuestActions.Rules.GetValueOrDefault(g.Key)?.Flag("runtime_verified") == true),
            ("implementation", g.Key switch { 0 => "validated client action report", 4 => "matching map arrival", 46 => "authorized map travel and confirmed arrival", _ => content.QuestActions.Rules.GetValueOrDefault(g.Key)?.Text("operation") ?? "unknown server-side behavior; gated" }))).ToArray();
        return Of(("client_sha256", Catalog.ClientSha256), ("implementation_language", "C#"), ("gameplay_verification", "Definition coverage is not in-game verification."),
            ("counts", Of(("item_definitions", content.Items.Count), ("currency_types", economy.Money.Count), ("currency_item_aliases", economy.CurrencyItems.Count), ("main_equipment", economy.MainEquipment.Count), ("sub_equipment", economy.SubEquipment.Count),
                ("motives", economy.Motives.Count), ("ordinary_gems", economy.Gems.Count), ("quest_definitions", content.Tasks.Count), ("quest_steps", content.Steps.Count), ("quest_actions", content.Actions.Count), ("quest_reward_references", rewards.Length),
                ("server_action_types_implemented", serverTypes.Count(r => r.Flag("implemented"))), ("server_action_types_pending", serverTypes.Count(r => !r.Flag("implemented"))), ("derived_server_action_types_awaiting_gameplay", serverTypes.Count(r => r.Flag("implemented") && !r.Flag("runtime_verified"))),
                ("missing_quest_reward_references", missingRewards.Length), ("quest_reward_handlers_available", rewardCoverage.Count(r => r.Flag("grant_handlers_available"))), ("grantable_item_definitions", content.Items.Count - unsupported.Length), ("gated_item_definitions", unsupported.Length), ("owned_character_attribute_profiles", content.OwnedAttributes.Characters.Count), ("crafting_recipes", economy.Recipes.Count))),
            ("missing_quest_reward_ids", missingRewards), ("reward_coverage", rewardCoverage), ("gated_items", unsupported), ("server_action_types", serverTypes),
            ("quests", content.Tasks.OrderBy(p => p.Key.Type).ThenBy(p => p.Key.Id).Select(pair =>
            {
                var task = pair.Value; var kind = pair.Key.Type;
                var actions = task.Numbers("steps").SelectMany(step => content.Step(kind, step)?.Numbers("actions") ?? []).Select(id => content.Action(kind, id)).Where(a => a != null).Cast<Message>().ToArray();
                var gated = actions.Where(a => !content.QuestActions.Handles(a.I("server_target_type"))).Select(a => a.I("server_target_type")).Distinct().Order().ToArray();
                var reward = task.I("reward_id"); var hasReward = reward == 0 || economy.SystemDrops.ContainsKey(reward) || economy.MonoDrops.ContainsKey(reward);
                return Of(("task_type", kind), ("task_id", pair.Key.Id), ("steps", task.Numbers("steps").Length), ("reward_id", reward), ("reward_definition_present", hasReward), ("gated_server_action_types", gated), ("requires_gameplay_verification", true));
            }).ToArray()));
    }
    public static void Run(string[] args)
    {
        if (args.FirstOrDefault() != "audit") throw new ArgumentException("Usage: content audit [--data directory] [--output report.json]");
        var directory = Path.Combine(AppContext.BaseDirectory, "data"); string? output = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (i + 1 >= args.Length) throw new ArgumentException("Missing content audit option value.");
            switch (args[i]) { case "--data": directory = Path.GetFullPath(args[++i]); break; case "--output": output = Path.GetFullPath(args[++i]); break; default: throw new ArgumentException("Unknown content audit option: " + args[i]); }
        }
        var report = Audit(new Content(directory));
        if (output != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            // A reviewable content report never replaces an existing file implicitly.
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, report, new JsonSerializerOptions { WriteIndented = true });
        }
        Console.WriteLine(JsonSerializer.Serialize(report.Child("counts"), new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Unknown server action types remain gated. Derived handlers are labelled separately from runtime-verified behavior. This report does not claim complete gameplay parity.");
        if (output != null) Console.WriteLine("Report: " + output);
    }
}
