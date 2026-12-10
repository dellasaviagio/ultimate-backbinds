using System.Threading.Tasks;

namespace UltimateBackBinds.Core;

/// <summary>External links shown in the app.</summary>
public static class ProjectLinks
{
    /// <summary>Support page of the developer (Buy Me a Coffee).</summary>
    public const string SupportUrl = "https://buymeacoffee.com/dsgio";

    /// <summary>
    /// Opens the support page in the default browser. Goes through <see cref="Launcher"/>, so in
    /// administrator mode the browser still starts as the normal user.
    /// </summary>
    public static void OpenSupportPage() => Task.Run(() => Launcher.Run(SupportUrl, ""));

    /// <summary>
    /// Opens a release page of the project in the default browser (through <see cref="Launcher"/>, so
    /// unelevated in administrator mode). Anything that is not a page of the project's releases opens
    /// the latest-release page instead.
    /// </summary>
    public static void OpenReleasePage(string? url)
    {
        var page = UpdateRules.IsAllowedReleasePageUrl(url) ? url! : UpdateRules.LatestReleasePageUrl;
        Task.Run(() => Launcher.Run(page, ""));
    }
}
