using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    public (string Text, List<Envelope> Notifications) Maximize(string category)
    {
        if (category is not ("level" or "characters" or "talents" or "constellations")) throw new ArgumentException("Unknown maximum-state category.");
        List<Envelope> notifications = []; var changed = 0;
        db.Atomic(() =>
        {
            if (category == "level")
            {
                var before = LevelData(); var world = Definitions.WorldLevels.Keys.Max(); var level = Definitions.WorldLevels[world].I("max_team_level");
                if (!Definitions.TeamLevels.ContainsKey(level)) throw new ProtocolException("Maximum team level has no authored row");
                db.Execute("UPDATE qy_progression SET level=$p0,exp=0,world=$p1 WHERE role=$p2", level, world, role);
                db.SetSetting("world_current_" + role, System.Text.Encoding.ASCII.GetBytes(world.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (before.I("team_level") != level || before.I("team_exp") != 0 || before.I("world_level_max") != world || before.I("world_level_cur") != world)
                    notifications.Add(R("SC_PLAYER_LEVEL_DATA_NTF", ("result", 0), ("before_list", before), ("update_list", LevelData())));
                return;
            }
            foreach (var character in Characters())
            {
                var instance = character.I("inst_id"); var id = character.I("character_id"); var dirty = false;
                if (category == "characters")
                {
                    var maximum = content.OwnedAttributes.Characters.Keys.Where(k => k.Character == id && k.Level <= Definitions.WorldLevels[LevelData().I("world_level_max")].I("max_character_level")).OrderBy(k => k.Level).ThenBy(k => k.Break).LastOrDefault();
                    if (maximum.Character != id) throw new ProtocolException("Character has no supported growth state");
                    if (character.I("level") != maximum.Level || character.I("break_level") != maximum.Break || character.I("exp") != 0)
                    { SaveCharacterGrowth(instance, maximum.Level, 0, maximum.Break); dirty = true; }
                }
                else if (category == "constellations")
                {
                    foreach (var point in content.Systems.Constellations.Values.Where(r => r.I("CharacterID") == id).Select(r => r.I("Point")))
                        dirty |= db.Execute("INSERT OR IGNORE INTO qy_constellation VALUES($p0,$p1)", instance, point) == 1;
                    if (dirty) notifications.Add(R("SC_CONSTELLATION_ACTIVE_RSP", ("result", 0), ("constellation_elem", Constellation(character))));
                }
                else
                {
                    var template = content.Systems.TalentTemplates.Values.FirstOrDefault(t => t.I("CharacterID") == id)?.I("TemplateID") ?? 0;
                    var nodes = content.Systems.Tables.Rows("p_talentnodetable").Where(n => n.I("TemplateID") == template && n.I("UnlockLevel") <= character.I("level")).ToArray();
                    for (var pass = 0; pass < nodes.Length; pass++)
                    {
                        var passChanged = false;
                        foreach (var node in nodes)
                        {
                            var number = node.I("NodeID"); if (node.Numbers("ParentIDList").Any(p => TalentLevel(instance, p) == 0)) continue;
                            var skills = content.Systems.Tables.Rows("p_talentskillcontenttable").Where(r => r.I("CharacterID") == id && r.I("NodeID") == number && r.I("BreakLevel") <= character.I("break_level")).ToArray();
                            var target = skills.Length != 0 ? skills.Max(r => r.I("Level")) : content.Systems.Tables.Rows("p_talentattributecontenttable").Any(r => r.I("CharacterID") == id && r.I("NodeID") == number) ? 1 : 0;
                            if (target <= TalentLevel(instance, number)) continue;
                            db.Execute("INSERT INTO qy_talent VALUES($p0,$p1,$p2) ON CONFLICT(instance,node) DO UPDATE SET level=excluded.level", instance, number, target);
                            notifications.Add(R("SC_TALENT_LEVEL_CHANGED_NTF", ("inst_id", instance), ("node_info", Of(("node_id", number), ("level", target)))));
                            dirty = passChanged = true;
                        }
                        if (!passChanged) break;
                    }
                }
                if (dirty) { changed++; notifications.AddRange(CharacterChanges(instance)); }
            }
            notifications = Batch(notifications);
        });
        var text = category == "level" ? $"Local admin: team level {LevelData().I("team_level")}, world level {LevelData().I("world_level_max")}. Authored level milestones update from these values; quest completion is unchanged."
            : $"Local admin: {category} updated for {changed} owned characters within available build profiles and current world/character caps. No items consumed; quest completion is unchanged.";
        return (text, notifications);
    }
}
