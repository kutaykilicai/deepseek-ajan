using System.IO;
using System.Text;

namespace DeepSeekAjan.App;

/// <summary>Tiny append-only error log in %APPDATA%\DeepSeekAjan\logs. Never throws.</summary>
public static class AppLog
{
    const long MaxBytes = 512 * 1024;
    static readonly object Gate = new();

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeepSeekAjan", "logs");

    public static string FilePath => Path.Combine(Directory, "app.log");

    public static void Write(string source, Exception ex)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var old = FilePath + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(FilePath, old);
                }
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz")).Append("] ").Append(source).AppendLine();
                sb.AppendLine(ex.ToString()).AppendLine();
                File.AppendAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { /* logging must never take the app down */ }
    }
}
