using System;
using System.IO;
using System.Security.Cryptography;
using UltimateBackBinds.Device;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary>
/// %APPDATA%\UltimateBackBinds\controller-backup.bin: the controller config as it was before
/// BackBinds first wrote to it, plus a SHA-256 sidecar (controller-backup.bin.sha256) checked before
/// a restore. Both are written atomically; the backup is never overwritten automatically.
/// </summary>
public static class ControllerBackup
{
    public static string FilePath => Path.Combine(AppConfig.Directory, "controller-backup.bin");
    public static string HashPath => FilePath + ".sha256";

    /// <summary>BackBinds has written to the controller (it owns the extras of the slot it uses).</summary>
    public static bool Exists
    {
        get
        {
            try { return File.Exists(FilePath); }
            catch { return false; }
        }
    }

    /// <summary>When the backup was taken, or null when there is none.</summary>
    public static DateTime? TakenAt
    {
        get
        {
            try { return File.Exists(FilePath) ? File.GetLastWriteTime(FilePath) : null; }
            catch { return null; }
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    /// <summary>
    /// Saves <paramref name="config"/> as the backup (sidecar first, then the backup without
    /// overwriting). Returns true when a backup exists afterwards.
    /// </summary>
    public static bool Save(byte[] config, ushort? subPid)
    {
        if (Exists) return true;
        var tmp = FilePath + ".tmp";
        var hashTmp = HashPath + ".tmp";
        try
        {
            Directory.CreateDirectory(AppConfig.Directory);
            var hash = Hash(config);
            File.WriteAllText(hashTmp, $"{hash}  controller-backup.bin\n");
            File.Move(hashTmp, HashPath, overwrite: true); // a sidecar without its backup is stale
            File.WriteAllBytes(tmp, config);
            File.Move(tmp, FilePath, overwrite: false);
            Log.Write($"Controle: cópia de segurança salva em controller-backup.bin (SHA-256 {hash[..8]}…, " +
                      $"sub-PID {(subPid is ushort pid ? $"0x{pid:X4}" : "desconhecido")}, cur_slot {ControllerConfigLayout.U16(config, ControllerConfigLayout.CurSlotOffset)}).");
            return true;
        }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch { }
            try { File.Delete(hashTmp); } catch { }
            if (Exists) return true;
            Log.Write("Controle: cópia de segurança não foi salva; nada foi gravado: " + ex.Message);
            return false;
        }
    }

    /// <summary>Reads the backup and checks its size and SHA-256 sidecar. On failure returns null
    /// and a message for the user.</summary>
    public static byte[]? LoadVerified(out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(FilePath)) { problem = Localizer.Get("Backup.None"); return null; }
            var data = File.ReadAllBytes(FilePath);
            if (data.Length != ControllerConfigLayout.ConfigSize)
            {
                problem = Localizer.Get("Backup.BadSize");
                return null;
            }
            string expected = File.Exists(HashPath) ? File.ReadAllText(HashPath).Trim().Split(' ', 2)[0] : "";
            if (!expected.Equals(Hash(data), StringComparison.OrdinalIgnoreCase))
            {
                Log.Write("Controle: a cópia de segurança não confere com controller-backup.bin.sha256; restauração recusada.");
                problem = Localizer.Get("Backup.HashMismatch");
                return null;
            }
            return data;
        }
        catch (Exception ex)
        {
            problem = Localizer.Format("Backup.ReadFailed", ex.Message);

            return null;
        }
    }
}
