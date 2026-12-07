using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;
using UltimateBackBinds.UI.Localization;

namespace UltimateBackBinds.Core;

/// <summary>
/// "Iniciar com o Windows". Normal mode uses HKCU\...\Run (no admin rights needed). Administrator
/// mode uses a per-user Task Scheduler logon task with highest privileges, because Windows does not
/// start elevated programs from the Run key without a UAC prompt.
/// </summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "UltimateBackBinds";
    private const string StartArgs = "--minimized";

    private static string ExePath => Environment.ProcessPath ?? "";
    private static string RunCommand => $"\"{ExePath}\" {StartArgs}";

    /// <summary>Per-user task name, so several Windows accounts never overwrite each other's task.</summary>
    private static readonly string TaskName = "UltimateBackBinds-" + CurrentUserSid();

    private static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? "user";
    }

    /// <summary>
    /// The elevated logon task runs the app with administrator rights and no UAC prompt, so every
    /// file that process loads must be writable by administrators only. That holds for a folder
    /// install inside Program Files (exe and its native WPF libraries side by side). It does NOT hold
    /// for the single-file release, which extracts its native libraries to the user's temp folder,
    /// nor for an exe in a user folder: any normal program could then plant code and gain
    /// administrator rights silently. In those cases the Run entry is used and UAC is asked at start.
    /// </summary>
    public static bool ElevatedTaskIsSafe
    {
        get
        {
            var exe = Path.GetFullPath(ExePath);
            var dir = Path.GetDirectoryName(exe) ?? "";
            bool nativeLibrariesBesideExe = File.Exists(Path.Combine(dir, "wpfgfx_cor3.dll"));
            if (!nativeLibrariesBesideExe) return false;
            foreach (var folder in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            })
            {
                if (folder.Length == 0) continue;
                var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    /// <summary>Informational notice (not a problem): administrator mode without the logon task.</summary>
    private const string ElevatedTaskUnavailableKey = "Autostart.UacNotice";

    public static bool IsEnabled => RunValueExists || TaskExists;

    private static bool RunValueExists
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool TaskExists => Schtasks($"/Query /TN \"{TaskName}\"") == 0;

    /// <summary>
    /// Enables or disables autostart with the mechanism that matches the elevation setting.
    /// Returns a message for the user (in the session language), or null on success.
    /// </summary>
    public static string? Set(bool enabled, bool elevated) =>
        SetWithMessageKey(enabled, elevated) is string key ? Localizer.Get(key) : null;

    /// <summary><see cref="Set"/>, returning the string-table key of the message (so it can also be
    /// logged in Portuguese).</summary>
    private static string? SetWithMessageKey(bool enabled, bool elevated)
    {
        try
        {
            if (!enabled)
            {
                SetRunValue(false);
                if (TaskExists && Schtasks($"/Delete /TN \"{TaskName}\" /F") != 0)
                    return "Autostart.RemoveTaskFailed";
                return null;
            }

            if (elevated && Elevation.IsElevated && ElevatedTaskIsSafe)
            {
                if (!CreateTask()) return "Autostart.CreateTaskFailed";
                SetRunValue(false);
                return null;
            }

            if (elevated && TaskExists)
            {
                // Not elevated right now (UAC declined), but the elevated logon task is in place: keep it.
                SetRunValue(false);
                return null;
            }

            // Normal mode, or administrator mode without a protected location / while not elevated:
            // the Run entry starts the app normally and it asks for UAC itself.
            if (TaskExists && Schtasks($"/Delete /TN \"{TaskName}\" /F") != 0)
            {
                // Keep a single mechanism: the existing (elevated) task stays, no Run entry.
                SetRunValue(false);
                return "Autostart.TaskKept";
            }
            SetRunValue(true);
            return elevated && !ElevatedTaskIsSafe ? ElevatedTaskUnavailableKey : null;
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao alterar início automático: " + ex.Message);
            return "Autostart.Failed";
        }
    }

    /// <summary>
    /// Keeps an enabled autostart current (exe moved, elevation setting changed). Returns a problem
    /// the user must know about (not the informational UAC notice), or null.
    /// </summary>
    public static string? Refresh(bool elevated)
    {
        if (!IsEnabled) return null;
        var key = SetWithMessageKey(true, elevated);
        if (key == null || key == ElevatedTaskUnavailableKey) return null;
        Log.Write("Início automático: " + Localizer.GetIn(AppLanguage.Portuguese, key));
        return Localizer.Get(key);
    }

    /// <summary>Command-line switch used by the uninstaller: remove this copy's autostart and exit.</summary>
    public const string RemoveArg = "--remove-autostart";

    /// <summary>
    /// Uninstall cleanup: removes the current user's Run entry and every account's logon task
    /// ("UltimateBackBinds-&lt;SID&gt;"; the uninstaller is elevated, so all are visible), but only
    /// those that start exactly this executable — a portable copy elsewhere keeps its own autostart.
    /// Never throws.
    /// </summary>
    public static void RemoveForUninstall()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string command && IsThisExe(RunValueCommand(command)))
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                Log.Write("Desinstalação: início automático (Run) removido.");
            }
        }
        catch (Exception ex)
        {
            Log.Write("Desinstalação: falha ao remover a entrada Run: " + ex.Message);
        }

        try
        {
            dynamic folder = TaskRootFolder();
            var names = new System.Collections.Generic.List<string>();
            foreach (dynamic task in folder.GetTasks(TaskEnumHidden))
            {
                string name = task.Name;
                if (name.StartsWith("UltimateBackBinds-", StringComparison.OrdinalIgnoreCase) && IsThisExe(TaskCommand((string)task.Xml)))
                    names.Add(name);
            }
            foreach (var name in names)
            {
                try
                {
                    folder.DeleteTask(name, 0);
                    Log.Write("Desinstalação: tarefa de início automático removida (" + name + ").");
                }
                catch (Exception ex)
                {
                    Log.Write("Desinstalação: não foi possível remover a tarefa " + name + ": " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Desinstalação: falha ao consultar as tarefas de início automático: " + ex.Message);
        }
    }

    private static void SetRunValue(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, RunCommand);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private static bool CreateTask()
    {
        string user;
        using (var identity = WindowsIdentity.GetCurrent()) user = identity.Name;

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{SecurityElement.Escape(Localizer.Get("Autostart.TaskDescription"))}</Description>

              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(ExePath)}</Command>
                  <Arguments>{StartArgs}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;

        // Registered in memory through the Task Scheduler API: the definition never touches a file a
        // normal process could swap before it is read (an earlier temp-file version could be raced).
        try
        {
            dynamic folder = TaskRootFolder();
            folder.RegisterTask(TaskName, xml, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Início automático: o Agendador de Tarefas recusou a tarefa: " + ex.Message);
            return false;
        }
    }

    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int TaskEnumHidden = 1;

    /// <summary>The Task Scheduler root folder (COM, late bound; no extra dependency).</summary>
    private static dynamic TaskRootFolder()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    /// <summary>The program a task's first Exec action starts, or null.</summary>
    private static string? TaskCommand(string taskXml)
    {
        try
        {
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            var command = XDocument.Parse(taskXml).Descendants(ns + "Exec").Elements(ns + "Command").FirstOrDefault()?.Value;
            return string.IsNullOrWhiteSpace(command) ? null : Environment.ExpandEnvironmentVariables(command.Trim().Trim('"'));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The program a Run value starts (the quoted path, or the text up to the first space).</summary>
    private static string RunValueCommand(string value)
    {
        value = value.Trim();
        if (value.StartsWith('"'))
        {
            int end = value.IndexOf('"', 1);
            return end > 0 ? value[1..end] : value[1..];
        }
        int space = value.IndexOf(' ');
        return space > 0 ? value[..space] : value;
    }

    private static bool IsThisExe(string? path)
    {
        if (string.IsNullOrEmpty(path) || ExePath.Length == 0) return false;
        try
        {
            return string.Equals(Path.GetFullPath(path), Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Runs schtasks.exe hidden; returns its exit code (-1 on failure to start or timeout).</summary>
    private static int Schtasks(string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return -1;
            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return -1; }
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Write("schtasks falhou: " + ex.Message);
            return -1;
        }
    }
}
