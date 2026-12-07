using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UltimateBackBinds.Core;

/// <summary>
/// Starts "Abrir programa / comando" actions as the normal (non-elevated) user while the app runs as
/// administrator. It borrows the token of the desktop shell (explorer.exe, which runs unelevated) and
/// starts a short-lived copy of this executable with it (<c>--launch &lt;command&gt; &lt;arguments&gt;</c>,
/// Base64 UTF-8). That copy runs the ordinary <see cref="Launcher"/> (ShellExecute, cmd fallback), so
/// programs, files, folders, URLs and command lines behave exactly as in normal mode, just without
/// administrator rights. Returns false (and nothing is run) when that is not possible.
/// </summary>
internal static class UnelevatedLauncher
{
    public const string LaunchArg = "--launch";

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008,
        TOKEN_ADJUST_DEFAULT = 0x0080, TOKEN_ADJUST_SESSIONID = 0x0100;
    private const int SecurityImpersonation = 2, TokenPrimary = 1, TokenElevationClass = 20;

    public static bool TryRun(string command, string arguments)
    {
        IntPtr process = IntPtr.Zero, shellToken = IntPtr.Zero, primary = IntPtr.Zero;
        try
        {
            IntPtr shellWindow = GetShellWindow();
            if (shellWindow == IntPtr.Zero || GetWindowThreadProcessId(shellWindow, out uint pid) == 0 || pid == 0)
                return Fail("o shell do Windows não foi encontrado");

            process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return Fail("OpenProcess", Marshal.GetLastWin32Error());
            if (!OpenProcessToken(process, TOKEN_DUPLICATE, out shellToken)) return Fail("OpenProcessToken", Marshal.GetLastWin32Error());

            const uint access = TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
            if (!DuplicateTokenEx(shellToken, access, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primary))
                return Fail("DuplicateTokenEx", Marshal.GetLastWin32Error());

            // If the shell itself is elevated (UAC off) there is no unelevated identity to use.
            if (!GetTokenInformation(primary, TokenElevationClass, out int elevated, sizeof(int), out _) || elevated != 0)
                return Fail("o shell do Windows também está como administrador");

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return Fail("caminho do app desconhecido");
            var line = new StringBuilder($"\"{exe}\" {LaunchArg} {Encode(command)} {Encode(arguments)}");
            // CreateProcessWithTokenW limits the command line to 1024 characters.
            if (line.Length >= 1024) return Fail("comando e argumentos longos demais para abrir sem administrador (limite do Windows)");

            var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!CreateProcessWithTokenW(primary, 0, exe, line, 0, IntPtr.Zero,
                    Directory.Exists(folder) ? folder : null, ref startup, out var info))
                return Fail("CreateProcessWithTokenW", Marshal.GetLastWin32Error());

            CloseHandle(info.hThread);
            CloseHandle(info.hProcess);
            return true;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
        finally
        {
            if (primary != IntPtr.Zero) CloseHandle(primary);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    /// <summary>
    /// Entry point of the helper copy: when started with --launch, runs the command as this (normal)
    /// user and returns true so the app exits without starting. Refuses if the helper itself is
    /// elevated, which also rules out any relaunch loop.
    /// </summary>
    public static bool HandleLaunchRequest(string[] args)
    {
        if (args.Length != 3 || !args[0].Equals(LaunchArg, StringComparison.Ordinal)) return false;
        if (Elevation.MustLaunchUnelevated)
        {
            Log.Write("Pedido de abertura ignorado: o processo auxiliar está como administrador.");
            return true;
        }
        try
        {
            Launcher.Run(Decode(args[1]), Decode(args[2]));
        }
        catch (Exception ex)
        {
            Log.Write("Pedido de abertura inválido: " + ex.Message);
        }
        return true;
    }

    private static string Encode(string value) =>
        string.IsNullOrEmpty(value) ? "-" : Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string Decode(string value) =>
        value == "-" ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(value));

    private static bool Fail(string what, int error = 0)
    {
        Log.Write($"Abrir sem administrador falhou: {what}{(error != 0 ? $" (erro {error})" : "")}.");
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonationLevel, int tokenType, out IntPtr newToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string applicationName, StringBuilder commandLine,
        uint creationFlags, IntPtr environment, string? currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
