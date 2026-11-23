using System.Text.Json;

namespace DeepSeekAjan.Core;

/// <summary>One JSON file per conversation, under %APPDATA%\DeepSeekAjan\chats on Windows.</summary>
public sealed class ConversationStore
{
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = false, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    readonly string _dir;

    public ConversationStore(string dir) { _dir = dir; Directory.CreateDirectory(dir); }

    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeepSeekAjan");

    string FileOf(string id) => Path.Combine(_dir, id + ".json");

    public void Save(Conversation c)
    {
        var tmp = FileOf(c.Id) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c, Opts));
        File.Move(tmp, FileOf(c.Id), overwrite: true);
    }

    public Conversation? Load(string id) =>
        File.Exists(FileOf(id)) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(FileOf(id)), Opts) : null;

    public List<Conversation> LoadAll()
    {
        var list = new List<Conversation>();
        foreach (var f in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try { if (JsonSerializer.Deserialize<Conversation>(File.ReadAllText(f), Opts) is { } c) list.Add(c); }
            catch (JsonException) { }
        }
        return list.OrderByDescending(c => c.Updated).ToList();
    }

    public void Delete(string id) { if (File.Exists(FileOf(id))) File.Delete(FileOf(id)); }

    public static string TitleFrom(string firstUserMessage)
    {
        var t = firstUserMessage.Replace('\n', ' ').Trim();
        return t.Length == 0 ? "Yeni sohbet" : t.Length <= 40 ? t : t[..40].TrimEnd() + "…";
    }
}
