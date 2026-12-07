using System;
using System.Diagnostics;

namespace UltimateBackBinds.Core;

/// <summary>
/// Detects the official 8BitDo software, which polls the same dongle channel. Matches any process
/// whose name starts with "8BitDo" (e.g. "8BitDo Ultimate Software V2"), so renamed or newer
/// versions are caught too.
/// </summary>
public static class OfficialSoftware
{
    private const string Prefix = "8BitDo";

    /// <summary>Name of the first matching process, or null when none is running.</summary>
    public static string? FindRunning()
    {
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return null; }

        string? found = null;
        foreach (var p in processes)
        {
            try
            {
                if (found == null && p.ProcessName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                    found = p.ProcessName;
            }
            catch
            {
                // The process exited while we were looking at it.
            }
            finally
            {
                p.Dispose();
            }
        }
        return found;
    }
}
