using System.IO;
using System.Text;

namespace MuroPlayer.Settings;

/// <summary>Простой файловый лог ошибок (errors.log рядом с exe или в LocalAppData).</summary>
public static class AppLogger
{
    private static readonly object LockObj = new();

    public static void Error(string context, Exception ex)
    {
        string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}";
        lock (LockObj)
        {
            if (TryAppend(Path.Combine(AppContext.BaseDirectory, "errors.log"), entry)) return;
            string fallbackDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuroPlayer");
            TryAppend(Path.Combine(fallbackDir, "errors.log"), entry);
        }
    }

    private static bool TryAppend(string path, string text)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(path, text, Encoding.UTF8);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
