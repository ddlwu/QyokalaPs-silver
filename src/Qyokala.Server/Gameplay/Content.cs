using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class Content
{
    public Message Tables { get; }
    public Message Profile { get; }
    public Message Contracts { get; }
    public Message InitialCharacter { get; }
    public Dictionary<long, Message> Items { get; }
    public Dictionary<long, Message> Characters { get; }
    public Dictionary<long, Message> Maps { get; }
    public Dictionary<long, Message> Worlds { get; }
    public Dictionary<long, Message> TaskTypes { get; }
    public Dictionary<long, Message> BattleFields { get; }
    public Dictionary<long, Message> BattleAttributes { get; }
    public TemporaryCharacterContent TemporaryCharacters { get; }
    public EconomyContent Economy { get; }
    public OwnedAttributeContent OwnedAttributes { get; }
    public CollectibleContent Collectibles { get; }
    public QuestActionContent QuestActions { get; }
    public LetterContent Letters { get; }
    public AffinityContent Affinity { get; }
    public ExposureContent Exposure { get; }
    public MotiveProgressionContent MotiveProgression { get; }
    public SystemsContent Systems { get; }
    public GraphicGuideContent GraphicGuides { get; }
    public MenuContent Menus { get; }
    public TravelContent Travel { get; }
    public GachaContent Gacha { get; }
    public EventContent Events { get; }
    public WorldMechanicsContent WorldMechanics { get; }
    public CaseContent Cases { get; }
    public WorldSkillContent WorldSkills { get; }
    public Dictionary<(long Type, long Id), Message> Tasks { get; } = [];
    public Dictionary<(long Type, long Id), Message> Steps { get; } = [];
    public Dictionary<(long Type, long Id), Message> Actions { get; } = [];
    public Dictionary<(long Type, long Id), Message> Variables { get; } = [];
    public long Male { get; }
    public HashSet<long> AvailableMaps { get; }
    public Content(string dataDirectory, string? gachaRules = null)
    {
        var directory = Path.Combine(dataDirectory, "content"); var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
        Tables = Message.Json(Catalog.VerifiedFile(directory, "catalog.json", manifest, "catalog_sha256", 16 * 1024 * 1024));
        Items = Index("p_itemtable"); Characters = Index("p_charactertable"); Maps = Index("p_mapdatatable"); Worlds = Index("c_worlddata"); TaskTypes = Index("c_taskconfigreadtarget");
        Economy = new(directory, Items);
        Collectibles = new(directory, Economy.UseEffects);
        QuestActions = new(directory);
        Letters = new(directory);
        OwnedAttributes = new(directory);
        MotiveProgression = new(directory, Economy, Items, OwnedAttributes);
        Systems = new(directory);
        GraphicGuides = new(directory, Systems);
        Menus = new(directory);
        WorldSkills = new(this);
        WorldMechanics = new(directory, this);
        Cases = new(directory);
        Events = new(directory, this);
        Gacha = new(this, rulesPath: gachaRules);
        if (OwnedAttributes.Characters.Keys.Any(p => !Characters.ContainsKey(p.Character)) || !OwnedAttributes.Equipment.Keys.ToHashSet().SetEquals(Economy.MainEquipment.Keys.Concat(Economy.SubEquipment.Keys)) || !OwnedAttributes.Motives.Keys.ToHashSet().SetEquals(Economy.Motives.Keys)) throw new ProtocolException("Owned attribute references differ from the item catalog");
        BattleFields = Index("c_battlefieldsystemtable");
        var battleManifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "battle_attributes_manifest.json")));
        var battleRows = Message.Json(Catalog.VerifiedFile(directory, "battle_attributes.json", battleManifest, "battle_attributes_sha256", 1024 * 1024));
        if (!string.Equals(battleRows.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Battle attribute build identity differs");
        var attributesById = battleRows.Rows("rows");
        if (attributesById.Length is < 1 or > 4096) throw new ProtocolException("Battle attribute row count exceeds bound");
        foreach (var row in attributesById) BattleDataCodec.ValidateRow(row);
        BattleAttributes = attributesById.ToDictionary(row => row.I("AttributeID"));
        TemporaryCharacters = new(directory);
        var constants = Tables.Rows("p_characterconstconfig").ToDictionary(r => r.Text("Key"), r => r.I("Value")); Male = constants["MaleMainCharacterID"];
        if (!Characters.ContainsKey(Male) || !Characters.ContainsKey(constants["FemaleMainCharacterID"])) throw new ProtocolException("Protagonist content is inconsistent");
        if (TemporaryCharacters.Profiles.Keys.Any(key => !Characters.ContainsKey(key.Character))) throw new ProtocolException("Temporary profile references an unknown character");
        foreach (var suffix in new[] { "", "_questmain", "_poiquest", "_wanted", "_dailytask" })
        {
            Add(Tasks, "p_taskslist" + suffix); Add(Steps, "p_tasksteps" + suffix); Add(Actions, "p_taskactions" + suffix);
            if (suffix != "") Add(Variables, "p_tasklocalvar" + suffix);
        }
        Affinity = new(directory, this);
        Exposure = new(directory);
        Profile = Message.Json(File.ReadAllBytes(Path.Combine(dataDirectory, "build_profile.json"))); Contracts = Message.Json(File.ReadAllBytes(Path.Combine(dataDirectory, "contracts.json")));
        if (!string.Equals(Profile.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("World profile build differs");
        AvailableMaps = Profile.Numbers("available_map_ids").ToHashSet(); if (!AvailableMaps.IsSubsetOf(Maps.Keys)) throw new ProtocolException("World profile has unknown map IDs");
        var start = Profile.Child("initial_quest"); var task = Tasks[(start.I("task_type"), start.I("task_id"))];
        var first = Steps[(start.I("task_type"), task.Numbers("steps")[0])];
        var arrivals = first.Numbers("actions").Select(a => Actions[(start.I("task_type"), a)]).Where(a => a.I("server_target_type") == 4).Select(a => a.Text("server_param1")).ToHashSet();
        if (!arrivals.SetEquals([Profile.I("initial_map_id").ToString(System.Globalization.CultureInfo.InvariantCulture)])) throw new ProtocolException("Initial quest and map differ");
        var initialManifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "initial_character_manifest.json")));
        InitialCharacter = Message.Json(Catalog.VerifiedFile(directory, "initial_character.json", initialManifest, "initial_character_sha256", 65536));
        if (!string.Equals(InitialCharacter.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase) || InitialCharacter.I("character_id") != Male || InitialCharacter.I("level") <= 0 || InitialCharacter.I("break_level") != 0)
            throw new ProtocolException("Initial character identity differs");
        var attributes = InitialCharacter.Rows("attributes");
        if (attributes.Length is < 1 or > 256 || attributes.Select(a => a.I("attrib_type")).Distinct().Count() != attributes.Length) throw new ProtocolException("Initial attribute count is invalid");
        foreach (var a in attributes) if (!a.Keys.ToHashSet().SetEquals(["attrib_type", "total_base", "total_add", "total_multi"]) || a.I("attrib_type") <= 0 || a.Values.Any(v => v is not long n || n < int.MinValue || n > int.MaxValue)) throw new ProtocolException("Initial attribute shape is invalid");
        var clock = InitialCharacter.Child("world_time"); if (clock.I("minutes") is < 0 or >= 1440 || clock.I("weather") is <= 0 or > uint.MaxValue) throw new ProtocolException("Initial environment is invalid");
        Travel = new(directory, this);
    }
    private Dictionary<long, Message> Index(string name)
    {
        var result = Tables.Rows(name).ToDictionary(r => r.I("ID")); if (result.Keys.Any(k => k <= 0)) throw new ProtocolException("Content ID is invalid"); return result;
    }
    private void Add(Dictionary<(long, long), Message> target, string name)
    {
        foreach (var row in Tables.Rows(name))
        {
            var key = (row.I("TaskType"), row.I("ID"));
            if (target.TryGetValue(key, out var old) && System.Text.Json.JsonSerializer.Serialize(old) != System.Text.Json.JsonSerializer.Serialize(row)) throw new ProtocolException("Conflicting quest content"); target[key] = row;
        }
    }
    public Message? Step(long kind, long id) => Steps.GetValueOrDefault((kind, id));
    public Message? Action(long kind, long id) => Actions.GetValueOrDefault((kind, id));
    public Message[]? Attributes(long character, long level) => OwnedAttributes.Build(character, level, 0);
}
