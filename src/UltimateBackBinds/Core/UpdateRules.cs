using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace UltimateBackBinds.Core;

/// <summary>A release version: exactly three numeric parts (major.minor.patch).</summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    /// <summary>
    /// Parses "1.2.3" or "v1.2.3": an optional lowercase leading "v", then three non-negative ASCII
    /// decimal numbers separated by dots. Nothing else is accepted (no spaces, signs, suffixes or a
    /// fourth part).
    /// </summary>
    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = default;
        if (string.IsNullOrEmpty(text) || text.Length > 40) return false;
        var span = text.AsSpan();
        if (span[0] == 'v') span = span[1..];
        var parts = new int[3];
        for (int i = 0; i < 3; i++)
        {
            int end = span.IndexOf('.');
            if (i < 2 && end < 0) return false;
            var part = i < 2 ? span[..end] : span;
            if (part.Length == 0 || part.Length > 9) return false;
            foreach (char c in part)
                if (c is < '0' or > '9') return false;
            parts[i] = int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
            if (i < 2) span = span[(end + 1)..];
        }
        version = new ReleaseVersion(parts[0], parts[1], parts[2]);
        return true;
    }

    /// <summary>The first three parts of an assembly version (missing parts count as 0).</summary>
    public static ReleaseVersion FromAssemblyVersion(Version? version) =>
        version == null ? default : new ReleaseVersion(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public int CompareTo(ReleaseVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public static bool operator >(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(ReleaseVersion a, ReleaseVersion b) => a.CompareTo(b) <= 0;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
}

/// <summary>
/// The latest release as published on GitHub, after validation: <see cref="PageUrl"/> is always a page
/// of the project's releases; <see cref="InstallerUrl"/> and <see cref="SumsUrl"/> are set only when the
/// asset exists under the expected name and its download URL is on the project's release download path.
/// </summary>
public sealed record ReleaseInfo(
    ReleaseVersion Version,
    string Tag,
    string PageUrl,
    string? InstallerUrl,
    long? InstallerSize,
    string? SumsUrl,
    bool IsDraft,
    bool IsPrerelease)
{
    /// <summary>Both the installer and the checksum file are available: one-click update possible.</summary>
    public bool HasInstaller => InstallerUrl != null && SumsUrl != null;

    /// <summary>File name of the installer of this version.</summary>
    public string InstallerFileName => UpdateRules.InstallerFileName(Version);
}

/// <summary>How the running copy was deployed.</summary>
public enum InstallKind
{
    /// <summary>Portable zip, development build or anything outside the installer's folder.</summary>
    Portable,

    /// <summary>Installed by the installer under Program Files\Ultimate BackBinds.</summary>
    Installed,
}

/// <summary>
/// Pure rules of the update check (spec §3 Updates): release JSON parsing, version comparison, URL
/// allow-lists, SHA256SUMS parsing and the install-kind decision. No network, no Win32, no WPF.
/// </summary>
public static class UpdateRules
{
    public const string RepositoryOwner = "dellasaviagio";
    public const string RepositoryName = "ultimate-backbinds";

    /// <summary>The only API endpoint the app ever contacts.</summary>
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/dellasaviagio/ultimate-backbinds/releases/latest";

    /// <summary>Every asset download must start with this prefix.</summary>
    public const string ReleaseDownloadPrefix = "https://github.com/dellasaviagio/ultimate-backbinds/releases/download/";

    /// <summary>Every release page opened in the browser must start with this prefix.</summary>
    public const string ReleasePagePrefix = "https://github.com/dellasaviagio/ultimate-backbinds/releases/";

    /// <summary>Opened when the release's own page URL is not acceptable.</summary>
    public const string LatestReleasePageUrl = "https://github.com/dellasaviagio/ultimate-backbinds/releases/latest";

    public const string SumsFileName = "SHA256SUMS.txt";

    /// <summary>Hosts a download may be redirected to (HTTPS only, default port).</summary>
    public static readonly IReadOnlyList<string> AllowedRedirectHosts = new[]
    {
        "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com",
    };

    /// <summary>Largest release JSON read from the API.</summary>
    public const int MaxReleaseJsonBytes = 1024 * 1024;

    /// <summary>Largest checksum file downloaded.</summary>
    public const int MaxSumsBytes = 64 * 1024;

    /// <summary>Largest installer downloaded.</summary>
    public const long MaxInstallerBytes = 300L * 1024 * 1024;

    /// <summary>Most redirects followed for one download.</summary>
    public const int MaxRedirects = 5;

    /// <summary>Folder name of the installer's fixed location under Program Files.</summary>
    public const string InstallFolderName = "Ultimate BackBinds";

    /// <summary>Command-line switches for a silent upgrade with Inno Setup.</summary>
    public const string InstallerArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART";

    public static string InstallerFileName(ReleaseVersion version) => $"UltimateBackBinds-Setup-{version}.exe";

    public static string UserAgent(ReleaseVersion current) => $"UltimateBackBinds/{current}";

    // ------------------------------------------------------------------ release JSON

    /// <summary>
    /// Reads the GitHub "latest release" JSON. Returns null (and a short reason, in Portuguese, for the log) when
    /// it is not an object, or its <c>tag_name</c> is missing or not a valid version. Draft and
    /// pre-release flags are reported, never acted upon here (see <see cref="IsNewer"/>).
    /// </summary>
    public static ReleaseInfo? ParseRelease(string? json, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "resposta vazia";
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "a resposta não é um objeto JSON";
                return null;
            }
            var tag = GetString(root, "tag_name");
            if (!ReleaseVersion.TryParse(tag, out var version))
            {
                error = "tag_name ausente ou não é uma versão";
                return null;
            }
            var page = GetString(root, "html_url");
            if (page == null || !IsAllowedReleasePageUrl(page)) page = LatestReleasePageUrl;

            string installerName = InstallerFileName(version);
            string? installerUrl = null, sumsUrl = null;
            long? installerSize = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object) continue;
                    var name = GetString(asset, "name");
                    var url = GetString(asset, "browser_download_url");
                    if (name == null || url == null || !IsAllowedAssetUrl(url, name)) continue;
                    if (installerUrl == null && name.Equals(installerName, StringComparison.Ordinal))
                    {
                        installerUrl = url;
                        if (asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
                            size.TryGetInt64(out long bytes) && bytes >= 0)
                            installerSize = bytes;
                    }
                    else if (sumsUrl == null && name.Equals(SumsFileName, StringComparison.Ordinal))
                    {
                        sumsUrl = url;
                    }
                }
            }
            // An installer announced as larger than the cap can never be downloaded: page only.
            if (installerSize > MaxInstallerBytes) installerUrl = null;

            return new ReleaseInfo(version, tag!, page, installerUrl, installerSize, sumsUrl,
                GetBool(root, "draft"), GetBool(root, "prerelease"));
        }
        catch (JsonException)
        {
            error = "JSON inválido";
            return null;
        }
    }

    /// <summary>True only for a published (not draft, not pre-release) release strictly newer than the running version.</summary>
    public static bool IsNewer(ReleaseInfo? release, ReleaseVersion current) =>
        release != null && !release.IsDraft && !release.IsPrerelease && release.Version > current;

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A missing or non-boolean flag is treated as true (unknown → not a normal release).</summary>
    private static bool GetBool(JsonElement element, string name) =>
        !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.False;

    // ------------------------------------------------------------------ URLs

    /// <summary>
    /// An HTTPS URL on the project's release download path (no user info, default port, no query or
    /// fragment), compared after normalization so "..", escapes or a different host cannot escape it.
    /// </summary>
    public static bool IsAllowedDownloadUrl(string? url) => IsUnderPrefix(url, ReleaseDownloadPrefix);

    /// <summary>A download URL that also ends with "/&lt;asset name&gt;".</summary>
    public static bool IsAllowedAssetUrl(string? url, string assetName) =>
        IsAllowedDownloadUrl(url) && assetName.Length > 0 &&
        url!.EndsWith("/" + assetName, StringComparison.Ordinal);

    /// <summary>An HTTPS page of the project's releases (what "Abrir página da versão" may open).</summary>
    public static bool IsAllowedReleasePageUrl(string? url) => IsUnderPrefix(url, ReleasePagePrefix);

    private static bool IsUnderPrefix(string? url, string prefix)
    {
        if (string.IsNullOrEmpty(url) || url.Length > 2048) return false;
        if (!url.StartsWith(prefix, StringComparison.Ordinal) || url.Length == prefix.Length) return false;
        // After the prefix only unreserved path characters: nothing a shell, cmd.exe or an escape
        // sequence could interpret (no %, &, |, ^, quotes, spaces, query or fragment).
        for (int i = prefix.Length; i < url.Length; i++)
            if (!IsUrlPathChar(url[i])) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return IsSafeHttps(uri) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
               uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
               uri.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) &&
               uri.AbsoluteUri.Equals(url, StringComparison.Ordinal);
    }

    /// <summary>The characters allowed after a page or download prefix: [A-Za-z0-9._~/-].</summary>
    public static bool IsUrlPathChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '~' or '/' or '-';

    /// <summary>A redirect target: HTTPS on the default port, no user info, host in <see cref="AllowedRedirectHosts"/>.</summary>
    public static bool IsAllowedRedirect(Uri? target)
    {
        if (target == null || !target.IsAbsoluteUri || !IsSafeHttps(target)) return false;
        foreach (var host in AllowedRedirectHosts)
            if (target.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsSafeHttps(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.HostNameType == UriHostNameType.Dns;

    // ------------------------------------------------------------------ SHA256SUMS

    /// <summary>
    /// Finds the SHA-256 of <paramref name="fileName"/> in a sha256sum-style file: lines
    /// "&lt;64 hex&gt;  &lt;name&gt;" or "&lt;64 hex&gt; *&lt;name&gt;" (LF or CRLF, blank lines allowed). Any other
    /// non-blank line makes the whole file invalid (one leading BOM is ignored), as do two different hashes for the requested name.
    /// The name must match exactly (case-sensitive). Returns the hash in lowercase hex.
    /// </summary>
    public static bool TryFindSha256(string? sums, string fileName, out string sha256)
    {
        sha256 = "";
        if (sums == null || fileName.Length == 0) return false;
        if (sums.Length > 0 && sums[0] == '\uFEFF') sums = sums[1..]; // one leading UTF-8 BOM
        string? found = null;
        foreach (var rawLine in sums.Split('\n'))
        {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.Trim().Length == 0) continue;
            if (line.Length < 67 || line[64] != ' ' || (line[65] != ' ' && line[65] != '*')) return false;
            var hash = line[..64];
            if (!IsHex(hash)) return false;
            var name = line[66..];
            if (name.Length == 0 || name.Trim().Length != name.Length) return false;
            if (!name.Equals(fileName, StringComparison.Ordinal)) continue;
            var lower = hash.ToLowerInvariant();
            if (found != null && found != lower) return false;
            found = lower;
        }
        if (found == null) return false;
        sha256 = found;
        return true;
    }

    /// <summary>True when the computed digest equals the expected hex (case-insensitive).</summary>
    public static bool HashMatches(string expectedHex, byte[] actual) =>
        expectedHex.Length == 64 && IsHex(expectedHex) && actual.Length == 32 &&
        Convert.ToHexString(actual).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);

    private static bool IsHex(string text)
    {
        foreach (char c in text)
            if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    // ------------------------------------------------------------------ install kind

    /// <summary>
    /// Installed only when the running executable sits directly in
    /// "&lt;Program Files&gt;\Ultimate BackBinds" (full paths, case-insensitive exact directory compare).
    /// Anything else, including a missing or relative path, is portable.
    /// </summary>
    public static InstallKind GetInstallKind(string? executablePath, string? programFilesPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(programFilesPath)) return InstallKind.Portable;
            if (!Path.IsPathFullyQualified(executablePath) || !Path.IsPathFullyQualified(programFilesPath)) return InstallKind.Portable;
            var directory = Path.GetDirectoryName(Path.GetFullPath(executablePath));
            if (string.IsNullOrEmpty(directory)) return InstallKind.Portable;
            var expected = Path.GetFullPath(Path.Combine(programFilesPath, InstallFolderName));
            return TrimSeparators(directory).Equals(TrimSeparators(expected), StringComparison.OrdinalIgnoreCase)
                ? InstallKind.Installed
                : InstallKind.Portable;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return InstallKind.Portable;
        }
    }

    private static string TrimSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // ------------------------------------------------------------------ download folder

    /// <summary>Folder name of downloaded installers, under the app's data or install folder.</summary>
    public const string UpdatesFolderName = "updates";

    /// <summary>
    /// Where installers are downloaded, verified and run from (null = nowhere, no one-click update).
    /// Elevated: only "&lt;install folder&gt;\updates" of an installed copy — writable by administrators
    /// alone, so no standard-user process can plant links or swap files there; never the user's
    /// %LOCALAPPDATA%. Not elevated: "%LOCALAPPDATA%\UltimateBackBinds\updates" (the installer then asks
    /// for consent itself, showing the real file).
    /// </summary>
    public static string? GetUpdatesRoot(bool elevated, InstallKind kind, string? executablePath, string? localAppData)
    {
        try
        {
            if (elevated)
            {
                if (kind != InstallKind.Installed || string.IsNullOrWhiteSpace(executablePath) ||
                    !Path.IsPathFullyQualified(executablePath)) return null;
                var installDir = Path.GetDirectoryName(Path.GetFullPath(executablePath));
                return string.IsNullOrEmpty(installDir) ? null : Path.Combine(installDir, UpdatesFolderName);
            }
            if (string.IsNullOrWhiteSpace(localAppData) || !Path.IsPathFullyQualified(localAppData)) return null;
            return Path.Combine(Path.GetFullPath(localAppData), "UltimateBackBinds", UpdatesFolderName);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// The folders from <paramref name="root"/> down to <paramref name="file"/>, both included, as
    /// full paths; null when the file is not strictly inside the root. Every one of them must be a
    /// plain folder/file (no reparse point) before an installer runs.
    /// </summary>
    public static IReadOnlyList<string>? PathChain(string root, string file)
    {
        try
        {
            if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(file)) return null;
            var top = TrimSeparators(Path.GetFullPath(root));
            var current = TrimSeparators(Path.GetFullPath(file));
            var chain = new List<string>();
            while (current.Length > top.Length)
            {
                chain.Add(current);
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent)) return null;
                current = TrimSeparators(parent);
            }
            if (chain.Count == 0 || !current.Equals(top, StringComparison.OrdinalIgnoreCase)) return null;
            chain.Add(top);
            chain.Reverse();
            return chain;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>A GetFinalPathNameByHandle result without its "\\?\" (or "\\?\UNC\") prefix.</summary>
    public static string NormalizeFinalPath(string finalPath)
    {
        if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + finalPath[8..];
        if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal)) return finalPath[4..];
        return finalPath;
    }

    /// <summary>The handle's final path names exactly the expected file (case-insensitive, full paths).</summary>
    public static bool IsExpectedFinalPath(string? finalPath, string expectedPath)
    {
        try
        {
            if (string.IsNullOrEmpty(finalPath) || !Path.IsPathFullyQualified(expectedPath)) return false;
            return NormalizeFinalPath(finalPath).Equals(Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ presentation

    /// <summary>
    /// What Settings and the home banner show for a state (pure, so it is tested offline). Text is given
    /// as localisation keys; "Update.Available" and the status line take the version.
    /// </summary>
    public static UpdateView Describe(UpdateState state, InstallKind kind, ReleaseVersion? dismissed)
    {
        var phase = state.Phase;
        var release = state.Release;
        bool transferring = phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Starting;
        bool started = phase == UpdatePhase.Started;
        bool busy = state.IsBusy || transferring || started || phase == UpdatePhase.Checking;

        string? status = phase switch
        {
            UpdatePhase.Checking => "Update.Checking",
            UpdatePhase.UpToDate => "Update.UpToDate",
            UpdatePhase.CheckFailed => "Update.CheckFailed",
            _ when release != null => "Update.Available",
            _ => null,
        };

        if (release == null || (!transferring && !started && dismissed == release.Version))
            return new UpdateView(status, !busy, false, null, false, false, false, false, false, false, false);

        bool canInstall = release.HasInstaller && kind == InstallKind.Installed;
        bool failed = phase is UpdatePhase.DownloadFailed or UpdatePhase.VerificationFailed or UpdatePhase.Cancelled
            or UpdatePhase.LaunchFailed or UpdatePhase.InstallerClosed;
        string? detail = phase switch
        {
            UpdatePhase.Downloading when state.DownloadPercent is not null => "Update.Downloading",
            UpdatePhase.Downloading => "Update.DownloadingNoSize",
            UpdatePhase.Verifying => "Update.Verifying",
            UpdatePhase.Starting => "Update.Starting",
            UpdatePhase.Started => "Update.Started",
            UpdatePhase.DownloadFailed => "Update.DownloadFailed",
            UpdatePhase.VerificationFailed => "Update.VerificationFailed",
            UpdatePhase.Cancelled => "Update.Cancelled",
            UpdatePhase.LaunchFailed => "Update.LaunchFailed",
            UpdatePhase.InstallerClosed => "Update.InstallerClosed",
            _ when kind != InstallKind.Installed => "Update.PortableHint",
            _ when !release.HasInstaller => "Update.PageOnlyHint",
            _ => null,
        };
        return new UpdateView(
            StatusKey: status,
            CheckNowEnabled: !busy,
            ShowBanner: true,
            DetailKey: detail,
            DetailIsWarning: failed,
            ShowProgress: transferring,
            ProgressIndeterminate: !(phase == UpdatePhase.Downloading && state.DownloadPercent is not null),
            ShowInstall: canInstall && !transferring && !started,
            InstallEnabled: !busy,
            ShowPage: (!canInstall || failed) && !transferring && !started,
            ShowDismiss: !transferring && !started);
    }
}

/// <summary>What the update checker is doing or found last (shown in Settings and the home banner).</summary>
public enum UpdatePhase
{
    /// <summary>No check finished yet in this session.</summary>
    Idle,
    /// <summary>An on-demand check is running (an automatic one only sets <see cref="UpdateState.IsBusy"/>).</summary>
    Checking,
    UpToDate,
    /// <summary>A newer release is known (<see cref="UpdateState.Release"/>).</summary>
    Available,
    /// <summary>An on-demand check failed (automatic failures are only logged).</summary>
    CheckFailed,
    Downloading,
    Verifying,
    /// <summary>Starting the installer (Windows may ask for confirmation).</summary>
    Starting,
    /// <summary>The installer is running; it closes and reopens the app.</summary>
    Started,
    DownloadFailed,
    /// <summary>Checksum missing or different, or the file on disk is not the verified one: nothing ran.</summary>
    VerificationFailed,
    /// <summary>Windows' confirmation was declined before the installer started.</summary>
    Cancelled,
    LaunchFailed,
    /// <summary>The installer exited while the app kept running (confirmation declined, setup cancelled or
    /// failed): nothing was updated.</summary>
    InstallerClosed,
}

/// <summary>A snapshot of the update checker. <see cref="Release"/> is the newer release, when one is
/// known; <see cref="IsBusy"/> is true while any check, download or installer run is in progress.</summary>
public sealed record UpdateState(UpdatePhase Phase, ReleaseInfo? Release, int? DownloadPercent, bool IsBusy = false);

/// <summary>Result of <see cref="UpdateRules.Describe"/>: localisation keys and visibility of the update UI.</summary>
public sealed record UpdateView(
    string? StatusKey,
    bool CheckNowEnabled,
    bool ShowBanner,
    string? DetailKey,
    bool DetailIsWarning,
    bool ShowProgress,
    bool ProgressIndeterminate,
    bool ShowInstall,
    bool InstallEnabled,
    bool ShowPage,
    bool ShowDismiss);
