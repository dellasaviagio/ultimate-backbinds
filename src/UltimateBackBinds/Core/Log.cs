using System;
using System.IO;

namespace UltimateBackBinds.Core;

/// <summary>Tiny append-only log in %APPDATA%\UltimateBackBinds\log.txt (trimmed when it grows past 512 KB).</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(AppConfig.Directory, "log.txt");

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.Directory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
            catch
            {
                // logging must never take the app down
            }
        }
    }
}
