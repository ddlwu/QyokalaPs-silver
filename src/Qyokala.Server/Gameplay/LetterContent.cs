using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class LetterContent
{
    public Dictionary<long, Message> Letters { get; }
    public Dictionary<(long Template, long Option), Message> Options { get; }
    public LetterContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "quest_letters_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "quest_letters.json", manifest, "letters_sha256", 262144));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Quest letter build differs");
        Letters = data.Rows("letters").ToDictionary(r => r.I("ID"));
        Options = data.Rows("options").ToDictionary(r => (r.I("TempId"), r.I("OptionId")));
        if (Letters.Count is < 1 or > 4096 || Options.Count > 8192 || Letters.Any(p => p.Key <= 0 || p.Value.I("Delay") < 0) ||
            Options.Any(p => p.Key.Template <= 0 || p.Key.Option <= 0 || p.Value.I("OptionType") is < 1 or > 3)) throw new ProtocolException("Quest letter content is invalid");
    }
}
