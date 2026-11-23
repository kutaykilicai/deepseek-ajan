using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeepSeekAjan.Core;

namespace DeepSeekAjan.App;

/// <summary>Settings in settings.json; the API key encrypted with DPAPI (current Windows user) in key.bin.</summary>
public sealed class AppSettings
{
    public string BaseUrl { get; set; } = ModelSettings.DefaultBaseUrl;
    public string Model { get; set; } = ModelSettings.DefaultModel;
    public bool Reasoning { get; set; }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DeepSeekAjan.v1");
    static string Root => ConversationStore.DefaultRoot;
    static string SettingsFile => Path.Combine(Root, "settings.json");
    static string KeyFile => Path.Combine(Root, "key.bin");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string LoadKey()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    public static void SaveKey(string key)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }
}
