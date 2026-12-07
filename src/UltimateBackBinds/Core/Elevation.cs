using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UltimateBackBinds.Core;

public enum ElevationRequest { Started, Cancelled, Failed }

/// <summary>
/// Optional administrator mode. Windows blocks simulated input sent from a normal process to
/// windows of elevated programs (UIPI), so the app can relaunch itself through UAC.
/// </summary>
public static class Elevation
{
    /// <summary>Tells the new instance to wait for this one to exit instead of quitting.</summary>
    public const string ReplaceArg = "--replace";

    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the user declined the UAC prompt

    private const int TokenElevationTypeClass = 18; // TOKEN_INFORMATION_CLASS.TokenElevationType
    private const int TokenElevationClass = 20;     // TOKEN_INFORMATION_CLASS.TokenElevation
    private const int TokenElevationTypeDefault = 1, TokenElevationTypeLimited = 3;

    // Read once from this process's token (null when the query fails). Declared before the
    // properties below because static initializers run in textual order.
    private static readonly int? ElevationFlag = QueryToken(TokenElevationClass);
    private static readonly int? ElevationType = QueryToken(TokenElevationTypeClass);

    /// <summary>True when this process runs with an elevated (administrator) token.</summary>
    public static bool IsElevated { get; } = ElevationFlag is int flag ? flag != 0 : FallbackIsAdministrator();

    /// <summary>
    /// True when elevating keeps the same Windows account (an administrator with a filtered UAC
    /// token, or already elevated). A standard user would elevate as a different account, with a
    /// different profile, config and autostart, so the option is not offered to them.
    /// </summary>
    public static bool CanElevateSameUser { get; } = IsElevated || ElevationType == TokenElevationTypeLimited;

    /// <summary>
    /// "Abrir programa / comando" must be started as the normal user: the token is elevated (or its
    /// state could not be read — fail closed) and a lower identity exists. With UAC off or the built-in
    /// Administrator account (token type "default") every program is already administrator, so there
    /// is nothing lower to drop to and launches go through the normal path.
    /// </summary>
    public static bool MustLaunchUnelevated { get; } =
        (ElevationFlag is null || ElevationFlag != 0) && ElevationType != TokenElevationTypeDefault;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    private static int? QueryToken(int infoClass)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return GetTokenInformation(identity.Token, infoClass, out int value, sizeof(int), out _) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool FallbackIsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Starts an elevated copy of this executable with the given arguments plus --replace.</summary>
    public static ElevationRequest RelaunchElevated(IEnumerable<string> args)
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return ElevationRequest.Failed;

        var list = args.Where(a => !a.Equals(ReplaceArg, StringComparison.OrdinalIgnoreCase)).Append(ReplaceArg);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = string.Join(" ", list.Select(Quote)),
                UseShellExecute = true,
                Verb = "runas",
            })?.Dispose();
            return ElevationRequest.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            Log.Write("Pedido de administrador cancelado pelo usuário.");
            return ElevationRequest.Cancelled;
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao reabrir como administrador: " + ex.Message);
            return ElevationRequest.Failed;
        }
    }

    private static string Quote(string a) => a.Contains(' ') ? "\"" + a + "\"" : a;
}
