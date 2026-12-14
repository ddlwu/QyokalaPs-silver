using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private long TalentLevel(long instance, long node) => db.Query("SELECT level FROM qy_talent WHERE instance=$p0 AND node=$p1", instance, node).FirstOrDefault()?.I("level") ?? 0;
    private long[] ConstellationPoints(long instance) => db.Query("SELECT point FROM qy_constellation WHERE instance=$p0 ORDER BY point", instance).Select(r => r.I("point")).ToArray();
    private Message Constellation(Message character)
    {
        var rows = content.Systems.Constellations.Values.Where(r => r.I("CharacterID") == character.I("character_id")).ToArray();
        var maximum = rows.Length == 0 ? 0 : rows.Max(r => r.I("Point"));
        if (maximum > 32) throw new ProtocolException("Constellation count exceeds bound");
        var active = ConstellationPoints(character.I("inst_id")).ToHashSet();
        return Of(("unique_id", character.I("inst_id")), ("points", Enumerable.Range(1, (int)maximum).Select(n => active.Contains(n) ? 1L : 0L).ToArray()));
    }
    private Message[] TraitAttributes(Message character)
    {
        List<Message> attributes = [];
        void Add(string name, long value)
        {
            // OutsideAttributeData.lua registers these suffixes as additive/multiplier
            // components. Talent and constellation setters pass the authored raw units.
            var field = name.EndsWith("_Multi", StringComparison.Ordinal) ? "total_multi" : name.EndsWith("_Add", StringComparison.Ordinal) ? "total_add" : "total_base";
            var root = field == "total_base" ? name : name[..name.LastIndexOf('_')];
            var type = content.Systems.Enums.Child("Attr_Enum").I(root);
            if (type <= 0 || value is < int.MinValue or > int.MaxValue) throw new ProtocolException("Trait attribute has no matching build enum");
            attributes.Add(Of(("attrib_type", type), (field, value)));
        }
        var instance = character.I("inst_id"); var id = character.I("character_id");
        var talents = db.Query("SELECT node FROM qy_talent WHERE instance=$p0", instance).Select(r => r.I("node")).ToHashSet();
        foreach (var row in content.Systems.Tables.Rows("p_talentattributecontenttable").Where(r => r.I("CharacterID") == id && talents.Contains(r.I("NodeID")))) Add(row.Text("AttributeType"), row.I("AttributeValue"));
        var points = ConstellationPoints(instance).ToHashSet();
        foreach (var row in content.Systems.Constellations.Values.Where(r => r.I("CharacterID") == id && points.Contains(r.I("Point"))))
        {
            var names = row.List("AttributeType"); var values = row.Numbers("AttributeValue");
            if (names.Length != values.Length) throw new ProtocolException("Constellation attribute arrays differ");
            for (var n = 0; n < names.Length; n++) Add((string)names[n], values[n]);
        }
        return attributes.ToArray();
    }
    private List<Envelope>? Traits(string name, Message request)
    {
        if (name == "CS_TALENT_QUERY") return [R("SC_TALENT_QUERY", ("result", 0), ("infos", Characters().Select(c => Of(("inst_id", c.I("inst_id")), ("nodes", db.Query("SELECT node AS node_id,level FROM qy_talent WHERE instance=$p0 ORDER BY node", c.I("inst_id"))))).ToArray()))];
        if (name == "CS_CONSTELLATION_QUERY_REQ") return [R("SC_CONSTELLATION_QUERY_RSP", ("result", 0), ("constellation_elems", Characters().Select(Constellation).ToArray()))];
        if (name == "CS_CONSTELLATION_ACTIVE_REQ")
        {
            var instance = request.I("unique_id"); var point = request.I("point"); var character = Characters().FirstOrDefault(c => c.I("inst_id") == instance);
            Envelope Reply(int result) => R("SC_CONSTELLATION_ACTIVE_RSP", ("result", result), ("constellation_elem", character == null ? new Message() : Constellation(character)));
            if (character == null || !content.Systems.Constellations.Values.Any(r => r.I("CharacterID") == character.I("character_id") && r.I("Point") == point)) return [Reply(Invalid)];
            var existing = ConstellationPoints(instance);
            if (existing.Contains(point)) return [Reply(0)];
            if (point != (existing.Length == 0 ? 1 : existing.Max() + 1)) return [Reply(Invalid)];
            var item = content.Characters[character.I("character_id")].I("Awaken_Item_Id");
            if (item <= 0 || !content.Items.ContainsKey(item)) return [Reply(Unsupported)];
            List<Envelope> changes = [];
            try
            {
                db.Atomic(() =>
                {
                    Spend(item, 1, "constellation:" + instance + ":" + point, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_ACTIVE_CONSTELLATION_POINT"), changes);
                    db.Execute("INSERT INTO qy_constellation VALUES($p0,$p1)", instance, point);
                    changes.AddRange(CharacterChanges(instance));
                });
                return [Reply(0), .. Batch(changes)];
            }
            catch (ArgumentException) { return [Reply(Invalid)]; }
        }
        if (name != "CS_TALENT_LEVEL_UP") return null;
        var inst = request.I("inst_id"); var node = request.I("node_id"); var owner = Characters().FirstOrDefault(c => c.I("inst_id") == inst);
        Envelope TalentReply(int result) => R("SC_TALENT_LEVEL_UP", ("result", result), ("inst_id", inst), ("node_info", Of(("node_id", node), ("level", TalentLevel(inst, node)))));
        if (owner == null) return [TalentReply(Invalid)];
        var characterId = owner.I("character_id"); var level = TalentLevel(inst, node); var next = level + 1;
        var template = content.Systems.TalentTemplates.Values.FirstOrDefault(t => t.I("CharacterID") == characterId)?.I("TemplateID") ?? 0;
        var nodeConfig = content.Systems.Tables.Rows("p_talentnodetable").FirstOrDefault(n => n.I("TemplateID") == template && n.I("NodeID") == node);
        if (nodeConfig == null || owner.I("level") < nodeConfig.I("UnlockLevel") || nodeConfig.Numbers("ParentIDList").Any(p => TalentLevel(inst, p) == 0)) return [TalentReply(Invalid)];
        var cost = content.Systems.Tables.Rows("p_talentskillcontenttable").FirstOrDefault(r => r.I("CharacterID") == characterId && r.I("NodeID") == node && r.I("Level") == next);
        if (cost == null && level == 0) cost = content.Systems.Tables.Rows("p_talentattributecontenttable").FirstOrDefault(r => r.I("CharacterID") == characterId && r.I("NodeID") == node);
        if (cost == null || owner.I("break_level") < cost.I("BreakLevel")) return [TalentReply(Invalid)];
        var ids = cost.Numbers("ItemIDList"); var counts = cost.Numbers("ItemCountList");
        if (ids.Length != counts.Length || ids.Length > 64 || counts.Any(c => c <= 0) || cost.I("MoneyCount") < 0) return [TalentReply(Unsupported)];
        List<Envelope> output = [];
        try
        {
            db.Atomic(() =>
            {
                for (var n = 0; n < ids.Length; n++) Spend(ids[n], counts[n], $"talent:{inst}:{node}:{next}", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_TALENT"), output);
                if (cost.I("MoneyCount") > 0) Spend(Definitions.Money[1].I("ItemID"), cost.I("MoneyCount"), $"talent:{inst}:{node}:{next}", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_TALENT"), output);
                db.Execute("INSERT INTO qy_talent VALUES($p0,$p1,$p2) ON CONFLICT(instance,node) DO UPDATE SET level=excluded.level", inst, node, next);
                output.Add(R("SC_TALENT_LEVEL_CHANGED_NTF", ("inst_id", inst), ("node_info", Of(("node_id", node), ("level", next)))));
                output.AddRange(CharacterChanges(inst));
            });
            return [TalentReply(0), .. Batch(output)];
        }
        catch (ArgumentException) { return [TalentReply(Invalid)]; }
    }
}
