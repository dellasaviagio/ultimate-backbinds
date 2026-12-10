using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UltimateBackBinds.Core;

// UpdateCheck — offline assertions for the update rules (spec §3 Updates): version parsing and
// comparison, GitHub release JSON parsing (sample responses), URL allow-lists, SHA256SUMS parsing and
// the install-kind decision. Pure computation on the linked UpdateRules.cs; it never opens a network
// connection, downloads or runs anything. It also reads UpdateChecker.cs and Config.cs as text to
// confirm the wiring (manual redirects, no other endpoints, the setting's default and import rule).
// Usage: UpdateCheck [path to src/UltimateBackBinds]  (found automatically when omitted).
// Exit code 0 only if every assertion passes.
static class Program
{
    private static int _failures;
    private static int _checks;

    private const string Download = UpdateRules.ReleaseDownloadPrefix;
    private const string Page = UpdateRules.ReleasePagePrefix;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
        if (!ok) _failures++;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Versions();
        Endpoints();
        ReleaseParsing();
        DownloadUrls();
        Redirects();
        Sums();
        UrlCharacters();
        Hashes();
        InstallKinds();
        UpdateFolders();
        Presentation();
        SourceWiring(args.Length > 0 ? args[0] : null);

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine($"ALL PASS ({_checks} checks)");
            return 0;
        }
        Console.WriteLine($"{_failures} of {_checks} checks FAILED");
        return 1;
    }

    // ------------------------------------------------------------------ versions

    private static ReleaseVersion V(string text)
    {
        if (!ReleaseVersion.TryParse(text, out var v)) throw new InvalidOperationException("test version " + text);
        return v;
    }

    private static void Versions()
    {
        foreach (var (text, expected) in new[]
        {
            ("0.8.2", new ReleaseVersion(0, 8, 2)),
            ("v0.8.2", new ReleaseVersion(0, 8, 2)),
            ("v10.20.30", new ReleaseVersion(10, 20, 30)),
            ("0.0.0", new ReleaseVersion(0, 0, 0)),
            ("v1.02.3", new ReleaseVersion(1, 2, 3)),
            ("999999999.0.1", new ReleaseVersion(999999999, 0, 1)),
        })
        {
            bool ok = ReleaseVersion.TryParse(text, out var v);
            Check($"version \"{text}\" parses", ok && v == expected, v.ToString());
        }
        foreach (var text in new[]
        {
            null, "", "v", "0.8", "0.8.", ".8.2", "0.8.2.1", "V0.8.2", "vv0.8.2", " 0.8.2", "0.8.2 ", "0.8.2-beta",
            "0.8.2+build", "1..3", "-1.2.3", "+1.2.3", "1.-2.3", "1.2.3a", "a.b.c", "1,2,3", "1.2.3\n",
            "１.2.3", "٠.1.2", "1000000000.0.0", "v 1.2.3", "latest",
        })
        {
            Check($"version {(text == null ? "null" : "\"" + text.Replace("\n", "\\n") + "\"")} is rejected",
                !ReleaseVersion.TryParse(text, out _));
        }

        Check("v0.10.0 > v0.9.9", V("v0.10.0") > V("v0.9.9"));
        Check("1.0.0 > 0.99.99", V("1.0.0") > V("0.99.99"));
        Check("0.99.99 < 1.0.0", V("0.99.99") < V("1.0.0"));
        Check("0.8.10 > 0.8.9", V("0.8.10") > V("0.8.9"));
        Check("0.9.0 > 0.8.99", V("0.9.0") > V("0.8.99"));
        Check("v0.8.2 == 0.8.2", V("v0.8.2") == V("0.8.2") && V("v0.8.2").CompareTo(V("0.8.2")) == 0);
        Check("0.8.2 is not > 0.8.2", !(V("0.8.2") > V("0.8.2")) && V("0.8.2") >= V("0.8.2") && V("0.8.2") <= V("0.8.2"));
        Check("2.0.0 > 1.999.999", V("2.0.0") > V("1.999.999"));
        Check("version text is three parts", V("v0.10.0").ToString() == "0.10.0");
        Check("assembly version 0.8.2.0 → 0.8.2", ReleaseVersion.FromAssemblyVersion(new Version(0, 8, 2, 0)) == new ReleaseVersion(0, 8, 2));
        Check("assembly version 1.2 (no build) → 1.2.0", ReleaseVersion.FromAssemblyVersion(new Version(1, 2)) == new ReleaseVersion(1, 2, 0));
        Check("no assembly version → 0.0.0", ReleaseVersion.FromAssemblyVersion(null) == new ReleaseVersion(0, 0, 0));
    }

    private static void Endpoints()
    {
        Check("API endpoint", UpdateRules.LatestReleaseApiUrl == "https://api.github.com/repos/dellasaviagio/ultimate-backbinds/releases/latest");
        Check("API endpoint has no query string", !UpdateRules.LatestReleaseApiUrl.Contains('?'));
        Check("download prefix", Download == "https://github.com/dellasaviagio/ultimate-backbinds/releases/download/");
        Check("release page prefix", Page == "https://github.com/dellasaviagio/ultimate-backbinds/releases/");
        Check("latest page is an allowed page", UpdateRules.IsAllowedReleasePageUrl(UpdateRules.LatestReleasePageUrl));
        Check("User-Agent carries only the app version", UpdateRules.UserAgent(new ReleaseVersion(0, 8, 2)) == "UltimateBackBinds/0.8.2");
        Check("installer file name", UpdateRules.InstallerFileName(new ReleaseVersion(0, 9, 0)) == "UltimateBackBinds-Setup-0.9.0.exe");
        Check("silent installer arguments", UpdateRules.InstallerArguments == "/SILENT /SUPPRESSMSGBOXES /NORESTART");
        Check("sums file name", UpdateRules.SumsFileName == "SHA256SUMS.txt");
        Check("size caps (64 KB sums, 300 MB installer, 5 redirects)",
            UpdateRules.MaxSumsBytes == 64 * 1024 && UpdateRules.MaxInstallerBytes == 300L * 1024 * 1024 && UpdateRules.MaxRedirects == 5);
        Check("redirect hosts", UpdateRules.AllowedRedirectHosts.SequenceEqual(new[]
            { "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" }));
    }

    // ------------------------------------------------------------------ release JSON

    private static string Asset(string name, string? url = null, long size = 1234) =>
        $"{{\"name\":\"{name}\",\"size\":{size},\"browser_download_url\":\"{url ?? Download + "v0.9.0/" + name}\"}}";

    private static string ReleaseJson(string tag = "v0.9.0", string draft = "false", string prerelease = "false",
        string? assets = null, string? htmlUrl = null)
    {
        var parts = new List<string>
        {
            "\"url\":\"https://api.github.com/repos/dellasaviagio/ultimate-backbinds/releases/1\"",
            $"\"tag_name\":\"{tag}\"",
            "\"name\":\"Ultimate BackBinds\"",
            "\"body\":\"Notes with \\\"quotes\\\" and ünicode\"",
        };
        if (htmlUrl != "") parts.Add($"\"html_url\":\"{htmlUrl ?? Page + "tag/" + tag}\"");
        if (draft != "") parts.Add($"\"draft\":{draft}");
        if (prerelease != "") parts.Add($"\"prerelease\":{prerelease}");
        parts.Add($"\"assets\":[{assets ?? string.Join(",", Asset("UltimateBackBinds-Setup-0.9.0.exe"), Asset("UltimateBackBinds-win-x64.zip"), Asset("SHA256SUMS.txt"))}]");
        return "{" + string.Join(",", parts) + "}";
    }

    private static readonly ReleaseVersion Current = new(0, 8, 2);

    private static void ReleaseParsing()
    {
        var newer = UpdateRules.ParseRelease(ReleaseJson(), out var error);
        Check("newer release parses", newer != null && error == null, error ?? "");
        Check("newer release: version and tag", newer?.Version == new ReleaseVersion(0, 9, 0) && newer.Tag == "v0.9.0");
        Check("newer release is newer than 0.8.2", UpdateRules.IsNewer(newer, Current));
        Check("newer release has installer and sums", newer?.HasInstaller == true &&
            newer.InstallerUrl == Download + "v0.9.0/UltimateBackBinds-Setup-0.9.0.exe" &&
            newer.SumsUrl == Download + "v0.9.0/SHA256SUMS.txt" && newer.InstallerSize == 1234);
        Check("newer release page", newer?.PageUrl == Page + "tag/v0.9.0");
        Check("installer file name follows the release", newer?.InstallerFileName == "UltimateBackBinds-Setup-0.9.0.exe");
        Check("same release is not newer for 0.9.0", !UpdateRules.IsNewer(newer, new ReleaseVersion(0, 9, 0)));
        Check("older release is not newer for 0.10.0", !UpdateRules.IsNewer(newer, new ReleaseVersion(0, 10, 0)));
        Check("null release is not newer", !UpdateRules.IsNewer(null, Current));

        var equal = UpdateRules.ParseRelease(ReleaseJson(tag: "v0.8.2", assets: Asset("UltimateBackBinds-Setup-0.8.2.exe", Download + "v0.8.2/UltimateBackBinds-Setup-0.8.2.exe")), out _);
        Check("equal version parses and is not newer", equal != null && !UpdateRules.IsNewer(equal, Current));
        var older = UpdateRules.ParseRelease(ReleaseJson(tag: "v0.8.1"), out _);
        Check("older version is not newer", older != null && !UpdateRules.IsNewer(older, Current));
        var noV = UpdateRules.ParseRelease(ReleaseJson(tag: "0.9.0"), out _);
        Check("tag without v parses", noV?.Version == new ReleaseVersion(0, 9, 0) && UpdateRules.IsNewer(noV, Current));

        var pre = UpdateRules.ParseRelease(ReleaseJson(prerelease: "true"), out _);
        Check("pre-release parses but is never newer", pre is { IsPrerelease: true } && !UpdateRules.IsNewer(pre, Current));
        var draft = UpdateRules.ParseRelease(ReleaseJson(draft: "true"), out _);
        Check("draft parses but is never newer", draft is { IsDraft: true } && !UpdateRules.IsNewer(draft, Current));
        var noFlags = UpdateRules.ParseRelease(ReleaseJson(draft: "", prerelease: ""), out _);
        Check("missing draft/prerelease flags → not offered", noFlags != null && !UpdateRules.IsNewer(noFlags, Current));
        var stringFlags = UpdateRules.ParseRelease(ReleaseJson(draft: "\"false\"", prerelease: "null"), out _);
        Check("non-boolean flags → not offered", stringFlags != null && !UpdateRules.IsNewer(stringFlags, Current));

        var noAssets = UpdateRules.ParseRelease(ReleaseJson(assets: ""), out _);
        Check("no assets → page only", noAssets != null && UpdateRules.IsNewer(noAssets, Current) && !noAssets.HasInstaller &&
            noAssets.InstallerUrl == null && noAssets.SumsUrl == null && noAssets.PageUrl == Page + "tag/v0.9.0");
        var noAssetsMember = UpdateRules.ParseRelease("{\"tag_name\":\"v0.9.0\",\"draft\":false,\"prerelease\":false}", out _);
        Check("assets member missing → page only (latest page)", noAssetsMember != null && !noAssetsMember.HasInstaller &&
            noAssetsMember.PageUrl == UpdateRules.LatestReleasePageUrl);
        var noSums = UpdateRules.ParseRelease(ReleaseJson(assets: Asset("UltimateBackBinds-Setup-0.9.0.exe")), out _);
        Check("installer without sums → page only", noSums != null && noSums.InstallerUrl != null && noSums.SumsUrl == null && !noSums.HasInstaller);
        var noInstaller = UpdateRules.ParseRelease(ReleaseJson(assets: Asset("SHA256SUMS.txt")), out _);
        Check("sums without installer → page only", noInstaller != null && !noInstaller.HasInstaller);
        var wrongName = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",", Asset("UltimateBackBinds-Setup-0.8.9.exe"), Asset("SHA256SUMS.txt"))), out _);
        Check("installer of another version is ignored", wrongName != null && wrongName.InstallerUrl == null);
        var wrongCase = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",", Asset("ultimatebackbinds-setup-0.9.0.exe"), Asset("sha256sums.txt"))), out _);
        Check("asset names are case-sensitive", wrongCase != null && wrongCase.InstallerUrl == null && wrongCase.SumsUrl == null);

        foreach (var (label, url) in new[]
        {
            ("foreign host", "https://evil.example/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"),
            ("http", "http://github.com/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"),
            ("other repository", "https://github.com/someone/ultimate-backbinds/releases/download/v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"),
            ("look-alike host", "https://github.com.evil.example/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"),
            ("raw objects host", "https://objects.githubusercontent.com/github-production-release-asset/UltimateBackBinds-Setup-0.9.0.exe"),
            ("dot segments", Download + "../../../../someone/x/releases/download/v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"),
            ("query string", Download + "v0.9.0/UltimateBackBinds-Setup-0.9.0.exe?x=1/UltimateBackBinds-Setup-0.9.0.exe"),
            ("other file name", Download + "v0.9.0/other.exe"),
            ("api host", "https://api.github.com/repos/dellasaviagio/ultimate-backbinds/releases/assets/1/UltimateBackBinds-Setup-0.9.0.exe"),
        })
        {
            var foreign = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",", Asset("UltimateBackBinds-Setup-0.9.0.exe", url), Asset("SHA256SUMS.txt"))), out _);
            Check($"installer URL refused: {label}", foreign != null && foreign.InstallerUrl == null && !foreign.HasInstaller);
        }
        var foreignSums = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",", Asset("UltimateBackBinds-Setup-0.9.0.exe"),
            Asset("SHA256SUMS.txt", "https://evil.example/SHA256SUMS.txt"))), out _);
        Check("sums URL on a foreign host refused", foreignSums != null && foreignSums.SumsUrl == null && !foreignSums.HasInstaller);
        var twoInstallers = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",",
            Asset("UltimateBackBinds-Setup-0.9.0.exe", "https://evil.example/UltimateBackBinds-Setup-0.9.0.exe"),
            Asset("UltimateBackBinds-Setup-0.9.0.exe"), Asset("SHA256SUMS.txt"))), out _);
        Check("a refused duplicate does not hide the valid asset", twoInstallers?.InstallerUrl == Download + "v0.9.0/UltimateBackBinds-Setup-0.9.0.exe");
        var huge = UpdateRules.ParseRelease(ReleaseJson(assets: string.Join(",", Asset("UltimateBackBinds-Setup-0.9.0.exe", size: 400L * 1024 * 1024), Asset("SHA256SUMS.txt"))), out _);
        Check("installer announced over 300 MB → page only", huge != null && huge.InstallerUrl == null && !huge.HasInstaller);

        foreach (var (label, html) in new[]
        {
            ("foreign", "https://evil.example/releases/tag/v0.9.0"),
            ("http", "http://github.com/dellasaviagio/ultimate-backbinds/releases/tag/v0.9.0"),
            ("other repository", "https://github.com/someone/ultimate-backbinds/releases/tag/v0.9.0"),
            ("javascript", "javascript:alert(1)"),
            ("missing", ""),
        })
        {
            var r = UpdateRules.ParseRelease(ReleaseJson(htmlUrl: html), out _);
            Check($"release page {label} → latest release page", r?.PageUrl == UpdateRules.LatestReleasePageUrl);
        }

        foreach (var (label, json) in new[]
        {
            ("empty", ""),
            ("not JSON", "<html>rate limited</html>"),
            ("truncated", ReleaseJson()[..40]),
            ("array root", "[" + ReleaseJson() + "]"),
            ("no tag", "{\"draft\":false,\"prerelease\":false,\"assets\":[]}"),
            ("tag not a version", ReleaseJson(tag: "latest")),
            ("tag with suffix", ReleaseJson(tag: "v0.9.0-beta")),
            ("tag with four parts", ReleaseJson(tag: "v0.9.0.1")),
            ("tag is a number", "{\"tag_name\":90,\"draft\":false,\"prerelease\":false}"),
            ("GitHub error object", "{\"message\":\"API rate limit exceeded\",\"documentation_url\":\"https://docs.github.com\"}"),
        })
        {
            var r = UpdateRules.ParseRelease(json, out var why);
            Check($"invalid response refused: {label}", r == null && why != null, why ?? "");
        }
        Check("null response refused", UpdateRules.ParseRelease(null, out var nullError) == null && nullError != null);
    }

    // ------------------------------------------------------------------ URLs

    private static void DownloadUrls()
    {
        Check("download URL allowed", UpdateRules.IsAllowedDownloadUrl(Download + "v0.9.0/UltimateBackBinds-Setup-0.9.0.exe"));
        Check("asset URL must end with the asset name", UpdateRules.IsAllowedAssetUrl(Download + "v0.9.0/SHA256SUMS.txt", "SHA256SUMS.txt") &&
            !UpdateRules.IsAllowedAssetUrl(Download + "v0.9.0/SHA256SUMS.txt", "UltimateBackBinds-Setup-0.9.0.exe") &&
            !UpdateRules.IsAllowedAssetUrl(Download + "v0.9.0/XSHA256SUMS.txt", "SHA256SUMS.txt"));
        foreach (var (label, url) in new[]
        {
            ("null", (string?)null),
            ("prefix only", Download),
            ("http", Download.Replace("https://", "http://") + "v0.9.0/a.exe"),
            ("uppercase host", "https://GITHUB.com/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/a.exe"),
            ("port", "https://github.com:444/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/a.exe"),
            ("user info", "https://x@github.com/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/a.exe"),
            ("fragment", Download + "v0.9.0/a.exe#b"),
            ("query", Download + "v0.9.0/a.exe?b=1"),
            ("dot segments", Download + "../x/a.exe"),
            ("backslash", Download + "v0.9.0\\a.exe"),
            ("space", Download + "v0.9.0/a b.exe"),
            ("non-ASCII", Download + "v0.9.0/á.exe"),
            ("release page instead of download", Page + "tag/v0.9.0"),
        })
        {
            Check($"download URL refused: {label}", !UpdateRules.IsAllowedDownloadUrl(url));
        }

        Check("release page allowed", UpdateRules.IsAllowedReleasePageUrl(Page + "tag/v0.9.0"));
        foreach (var (label, url) in new[]
        {
            ("repository root", "https://github.com/dellasaviagio/ultimate-backbinds"),
            ("releases prefix only", Page),
            ("other repository", "https://github.com/someone/ultimate-backbinds/releases/tag/v0.9.0"),
            ("http", "http://github.com/dellasaviagio/ultimate-backbinds/releases/tag/v0.9.0"),
            ("dot segments", Page + "../../../someone/x"),
            ("file", "file:///C:/Windows/System32/calc.exe"),
        })
        {
            Check($"release page refused: {label}", !UpdateRules.IsAllowedReleasePageUrl(url));
        }
    }

    private static void Redirects()
    {
        foreach (var url in new[]
        {
            "https://github.com/dellasaviagio/ultimate-backbinds/releases/download/v0.9.0/a.exe",
            "https://objects.githubusercontent.com/github-production-release-asset-2e65be/1?X-Amz-Signature=abc",
            "https://release-assets.githubusercontent.com/github-production-release-asset/1/2?sp=r&sig=x",
            "https://OBJECTS.githubusercontent.com/a",
        })
        {
            Check($"redirect allowed: {url}", UpdateRules.IsAllowedRedirect(new Uri(url)));
        }
        foreach (var url in new[]
        {
            "http://objects.githubusercontent.com/a",
            "https://evil.example/a",
            "https://github.com.evil.example/a",
            "https://evilgithub.com/a",
            "https://sub.objects.githubusercontent.com/a",
            "https://githubusercontent.com/a",
            "https://raw.githubusercontent.com/a",
            "https://objects.githubusercontent.com:8443/a",
            "https://user:pass@objects.githubusercontent.com/a",
            "https://140.82.112.3/a",
            "ftp://github.com/a",
            "file:///C:/a.exe",
        })
        {
            Check($"redirect refused: {url}", !UpdateRules.IsAllowedRedirect(new Uri(url)));
        }
        Check("redirect refused: null", !UpdateRules.IsAllowedRedirect(null));
        Check("redirect refused: relative", !UpdateRules.IsAllowedRedirect(new Uri("/a", UriKind.Relative)));
    }

    // ------------------------------------------------------------------ SHA256SUMS

    private const string HashA = "3b4f2c1d9e8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c3d2e1f0a9b8c7d6e5f4a3b2c";
    private const string HashB = "0000000000000000000000000000000000000000000000000000000000000001";
    private const string Setup = "UltimateBackBinds-Setup-0.9.0.exe";

    private static void Sums()
    {
        string good = $"{HashA}  {Setup}\n{HashB}  UltimateBackBinds-win-x64.zip\n";
        Check("sums: good file", UpdateRules.TryFindSha256(good, Setup, out var h1) && h1 == HashA);
        Check("sums: second line", UpdateRules.TryFindSha256(good, "UltimateBackBinds-win-x64.zip", out var h2) && h2 == HashB);
        Check("sums: CRLF", UpdateRules.TryFindSha256(good.Replace("\n", "\r\n"), Setup, out var h3) && h3 == HashA);
        Check("sums: no trailing newline", UpdateRules.TryFindSha256($"{HashA}  {Setup}", Setup, out _));
        Check("sums: leading BOM ignored", UpdateRules.TryFindSha256("\uFEFF" + good, Setup, out var hb) && hb == HashA);
        Check("sums: leading BOM with CRLF", UpdateRules.TryFindSha256("\uFEFF" + good.Replace("\n", "\r\n"), Setup, out _));
        Check("sums: only one BOM ignored", !UpdateRules.TryFindSha256("\uFEFF\uFEFF" + good, Setup, out _));
        Check("sums: BOM in the middle refused", !UpdateRules.TryFindSha256(good + "\uFEFF" + good, Setup, out _));
        Check("sums: binary marker", UpdateRules.TryFindSha256($"{HashA} *{Setup}\n", Setup, out var h4) && h4 == HashA);
        Check("sums: uppercase hex accepted, returned lowercase",
            UpdateRules.TryFindSha256($"{HashA.ToUpperInvariant()}  {Setup}\n", Setup, out var h5) && h5 == HashA);
        Check("sums: blank lines ignored", UpdateRules.TryFindSha256($"\n\n{HashA}  {Setup}\n\n", Setup, out _));
        Check("sums: identical duplicate accepted", UpdateRules.TryFindSha256($"{HashA}  {Setup}\n{HashA.ToUpperInvariant()}  {Setup}\n", Setup, out _));

        foreach (var (label, text) in new[]
        {
            ("file name in other case", $"{HashA}  {Setup.ToLowerInvariant()}\n"),
            ("missing line", $"{HashB}  UltimateBackBinds-win-x64.zip\n"),
            ("empty", ""),
            ("only blank lines", "\n\r\n  \n"),
            ("63 hex digits", $"{HashA[..63]}  {Setup}\n"),
            ("65 hex digits", $"{HashA}0  {Setup}\n"),
            ("non-hex digit", $"{HashA[..63]}g  {Setup}\n"),
            ("one space", $"{HashA} {Setup}\n"),
            ("tab separator", $"{HashA}\t{Setup}\n"),
            ("three spaces", $"{HashA}   {Setup}\n"),
            ("trailing space in name", $"{HashA}  {Setup} \n"),
            ("name only", $"  {Setup}\n"),
            ("hash only", $"{HashA}\n"),
            ("leading space", $" {HashA}  {Setup}\n"),
            ("malformed other line", $"{HashA}  {Setup}\nnot a checksum line\n"),
            ("comment line", $"# checksums\n{HashA}  {Setup}\n"),
            ("conflicting duplicate", $"{HashA}  {Setup}\n{HashB}  {Setup}\n"),
            ("path instead of name", $"{HashA}  dist/{Setup}\n"),
            ("prefix of the name", $"{HashA}  {Setup}.bak\n"),
            ("BSD format", $"SHA256 ({Setup}) = {HashA}\n"),
        })
        {
            Check($"sums refused: {label}", !UpdateRules.TryFindSha256(text, Setup, out var none) && none == "");
        }
        Check("sums refused: null text", !UpdateRules.TryFindSha256(null, Setup, out _));
        Check("sums refused: empty file name", !UpdateRules.TryFindSha256(good, "", out _));
    }

    private static void Hashes()
    {
        var data = Encoding.UTF8.GetBytes("installer bytes");
        var digest = SHA256.HashData(data);
        var hex = Convert.ToHexString(digest).ToLowerInvariant();
        Check("hash matches (lowercase)", UpdateRules.HashMatches(hex, digest));
        Check("hash matches (uppercase)", UpdateRules.HashMatches(hex.ToUpperInvariant(), digest));
        Check("sums line → hash match end to end",
            UpdateRules.TryFindSha256($"{hex}  {Setup}\n", Setup, out var found) && UpdateRules.HashMatches(found, digest));
        var tampered = SHA256.HashData(Encoding.UTF8.GetBytes("installer bytes!"));
        Check("tampered bytes do not match", !UpdateRules.HashMatches(hex, tampered));
        Check("short expected hash does not match", !UpdateRules.HashMatches(hex[..62], digest));
        Check("non-hex expected hash does not match", !UpdateRules.HashMatches(new string('z', 64), digest));
        Check("short digest does not match", !UpdateRules.HashMatches(hex, digest[..31]));
    }

    // ------------------------------------------------------------------ install kind

    private static void InstallKinds()
    {
        const string pf = @"C:\Program Files";
        foreach (var (label, exe, programFiles, expected) in new[]
        {
            ("installed", @"C:\Program Files\Ultimate BackBinds\UltimateBackBinds.exe", pf, InstallKind.Installed),
            ("installed, other case", @"c:\program files\ULTIMATE BACKBINDS\UltimateBackBinds.exe", pf, InstallKind.Installed),
            ("installed, Program Files with trailing slash", @"C:\Program Files\Ultimate BackBinds\UltimateBackBinds.exe", pf + "\\", InstallKind.Installed),
            ("installed, dot segments normalized", @"C:\Program Files\Other\..\Ultimate BackBinds\UltimateBackBinds.exe", pf, InstallKind.Installed),
            ("installed, other drive", @"D:\Apps\Ultimate BackBinds\UltimateBackBinds.exe", @"D:\Apps", InstallKind.Installed),
            ("subfolder of the install folder", @"C:\Program Files\Ultimate BackBinds\sub\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("sibling folder with a longer name", @"C:\Program Files\Ultimate BackBinds2\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("Program Files itself", @"C:\Program Files\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("Program Files (x86)", @"C:\Program Files (x86)\Ultimate BackBinds\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("Downloads (portable zip)", @"C:\Users\someone\Downloads\UltimateBackBinds-win-x64\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("development build", @"C:\src\UltimateBackBinds\bin\Release\net10.0-windows\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("relative path", @"Ultimate BackBinds\UltimateBackBinds.exe", pf, InstallKind.Portable),
            ("relative Program Files", @"C:\Program Files\Ultimate BackBinds\UltimateBackBinds.exe", "Program Files", InstallKind.Portable),
            ("drive-relative path", @"C:Program Files\Ultimate BackBinds\UltimateBackBinds.exe", pf, InstallKind.Portable),
        })
        {
            Check($"install kind: {label}", UpdateRules.GetInstallKind(exe, programFiles) == expected);
        }
        Check("install kind: no exe path", UpdateRules.GetInstallKind(null, pf) == InstallKind.Portable);
        Check("install kind: empty exe path", UpdateRules.GetInstallKind("", pf) == InstallKind.Portable);
        Check("install kind: no Program Files", UpdateRules.GetInstallKind(@"C:\Program Files\Ultimate BackBinds\UltimateBackBinds.exe", null) == InstallKind.Portable);
        Check("install kind: invalid characters", UpdateRules.GetInstallKind("C:\\Program Files\\Ultimate BackBinds\\a\0.exe", pf) == InstallKind.Portable);
    }

    // ------------------------------------------------------------------ URL characters

    private static void UrlCharacters()
    {
        foreach (var (label, bad) in new[]
        {
            ("ampersand", "&"), ("pipe", "|"), ("percent", "%"), ("space", " "), ("caret", "^"), ("quote", "\""),
            ("percent-encoded quote", "%22"), ("less-than", "<"), ("apostrophe", "'"), ("semicolon", ";"),
            ("comma", ","), ("parenthesis", "("), ("plus", "+"), ("equals", "="), ("at", "@"), ("colon", ":"),
            ("exclamation", "!"), ("dollar", "$"), ("asterisk", "*"), ("tab", "\t"), ("non-ASCII", "é"),
        })
        {
            Check($"page URL with {label} refused", !UpdateRules.IsAllowedReleasePageUrl(Page + "tag/v0.9.0" + bad + "x"));
            Check($"download URL with {label} refused", !UpdateRules.IsAllowedDownloadUrl(Download + "v0.9.0" + bad + "x/a.exe"));
            var json = ReleaseJson(htmlUrl: (Page + "tag/v0.9.0" + bad + "x").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\t", "\\t"),
                assets: string.Join(",",
                    Asset("UltimateBackBinds-Setup-0.9.0.exe", (Download + "v0.9.0" + bad + "x/UltimateBackBinds-Setup-0.9.0.exe").Replace("\"", "\\\"").Replace("\t", "\\t")),
                    Asset("SHA256SUMS.txt")));
            var release = UpdateRules.ParseRelease(json, out var error);
            Check($"release with {label} in URLs → latest page, page only",
                release != null && release.PageUrl == UpdateRules.LatestReleasePageUrl && release.InstallerUrl == null && !release.HasInstaller,
                error ?? "");
        }
        foreach (var c in "ABCxyz019._~/-")
            Check($"URL path character '{c}' allowed", UpdateRules.IsUrlPathChar(c));
        Check("page URL with every allowed character", UpdateRules.IsAllowedReleasePageUrl(Page + "tag/v0.9.0-rc_1~a.b"));
    }

    // ------------------------------------------------------------------ download folder and file identity

    private static void UpdateFolders()
    {
        const string exe = @"C:\Program Files\Ultimate BackBinds\UltimateBackBinds.exe";
        const string local = @"C:\Users\someone\AppData\Local";
        Check("elevated installed → install folder\\updates",
            UpdateRules.GetUpdatesRoot(true, InstallKind.Installed, exe, local) == @"C:\Program Files\Ultimate BackBinds\updates");
        Check("not elevated → %LOCALAPPDATA%\\UltimateBackBinds\\updates",
            UpdateRules.GetUpdatesRoot(false, InstallKind.Installed, exe, local) == @"C:\Users\someone\AppData\Local\UltimateBackBinds\updates");
        Check("not elevated portable → %LOCALAPPDATA% (cleanup only)",
            UpdateRules.GetUpdatesRoot(false, InstallKind.Portable, @"D:\Tools\UltimateBackBinds.exe", local) == @"C:\Users\someone\AppData\Local\UltimateBackBinds\updates");
        Check("elevated portable → no folder", UpdateRules.GetUpdatesRoot(true, InstallKind.Portable, @"D:\Tools\UltimateBackBinds.exe", local) == null);
        Check("elevated without exe path → no folder", UpdateRules.GetUpdatesRoot(true, InstallKind.Installed, null, local) == null);
        Check("elevated with relative exe path → no folder", UpdateRules.GetUpdatesRoot(true, InstallKind.Installed, "UltimateBackBinds.exe", local) == null);
        Check("not elevated without LOCALAPPDATA → no folder", UpdateRules.GetUpdatesRoot(false, InstallKind.Installed, exe, "") == null);
        Check("not elevated with relative LOCALAPPDATA → no folder", UpdateRules.GetUpdatesRoot(false, InstallKind.Installed, exe, "AppData") == null);
        bool neverLocal = true;
        foreach (var kind in new[] { InstallKind.Installed, InstallKind.Portable })
            foreach (var path in new[] { exe, local + @"\UltimateBackBinds.exe", @"D:\x\UltimateBackBinds.exe", null })
            {
                var root = UpdateRules.GetUpdatesRoot(true, kind, path, local);
                if (root != null && (root.StartsWith(local, StringComparison.OrdinalIgnoreCase) && !(path ?? "").StartsWith(local, StringComparison.OrdinalIgnoreCase)))
                    neverLocal = false;
                if (root != null && root.Contains(@"\UltimateBackBinds\updates", StringComparison.OrdinalIgnoreCase) && path != local + @"\UltimateBackBinds.exe")
                    neverLocal = false;
            }
        Check("elevated never maps to the %LOCALAPPDATA% updates folder", neverLocal);

        const string root2 = @"C:\Program Files\Ultimate BackBinds\updates";
        var chain = UpdateRules.PathChain(root2, root2 + @"\0123abcd\UltimateBackBinds-Setup-0.9.0.exe");
        Check("path chain root → folder → file", chain != null && chain.SequenceEqual(new[]
        {
            root2, root2 + @"\0123abcd", root2 + @"\0123abcd\UltimateBackBinds-Setup-0.9.0.exe",
        }), chain == null ? "null" : string.Join(" | ", chain));
        Check("path chain with trailing separator on root", UpdateRules.PathChain(root2 + "\\", root2 + @"\a\b.exe")?.Count == 3);
        Check("path chain, other case", UpdateRules.PathChain(root2.ToUpperInvariant(), root2 + @"\a\b.exe")?.Count == 3);
        Check("path chain refuses a file outside the root", UpdateRules.PathChain(root2, @"C:\Program Files\Ultimate BackBinds\b.exe") == null);
        Check("path chain refuses a sibling with a longer name", UpdateRules.PathChain(root2, root2 + @"2\a\b.exe") == null);
        Check("path chain refuses dot segments escaping the root", UpdateRules.PathChain(root2, root2 + @"\..\..\b.exe") == null);
        Check("path chain refuses the root itself", UpdateRules.PathChain(root2, root2) == null);
        Check("path chain refuses relative paths", UpdateRules.PathChain("updates", @"updates\a.exe") == null);

        const string file = @"C:\Users\someone\AppData\Local\UltimateBackBinds\updates\0123\UltimateBackBinds-Setup-0.9.0.exe";
        Check("final path: \\\\?\\ prefix normalised", UpdateRules.IsExpectedFinalPath(@"\\?\" + file, file));
        Check("final path: case-insensitive", UpdateRules.IsExpectedFinalPath(@"\\?\" + file.ToUpperInvariant(), file));
        Check("final path: plain path", UpdateRules.IsExpectedFinalPath(file, file));
        Check("final path: UNC prefix normalised", UpdateRules.NormalizeFinalPath(@"\\?\UNC\server\share\a.exe") == @"\\server\share\a.exe");
        Check("final path: other file refused", !UpdateRules.IsExpectedFinalPath(@"\\?\C:\Windows\Temp\evil.exe", file));
        Check("final path: redirected folder refused", !UpdateRules.IsExpectedFinalPath(@"\\?\D:\elsewhere\UltimateBackBinds-Setup-0.9.0.exe", file));
        Check("final path: null refused", !UpdateRules.IsExpectedFinalPath(null, file));
        Check("final path: relative expected refused", !UpdateRules.IsExpectedFinalPath(file, "a.exe"));
    }

    // ------------------------------------------------------------------ presentation (phases)

    private static void Presentation()
    {
        var withInstaller = UpdateRules.ParseRelease(ReleaseJson(), out _)!;
        var pageOnly = UpdateRules.ParseRelease(ReleaseJson(assets: ""), out _)!;
        UpdateView D(UpdatePhase phase, ReleaseInfo? release, bool busy = false, int? percent = null,
            InstallKind kind = InstallKind.Installed, ReleaseVersion? dismissed = null) =>
            UpdateRules.Describe(new UpdateState(phase, release, percent, busy), kind, dismissed);

        var idle = D(UpdatePhase.Idle, null);
        Check("idle: version only, no banner, check enabled", idle.StatusKey == null && !idle.ShowBanner && idle.CheckNowEnabled);
        var upToDate = D(UpdatePhase.UpToDate, null);
        Check("up to date: status, no banner", upToDate.StatusKey == "Update.UpToDate" && !upToDate.ShowBanner);
        var checking = D(UpdatePhase.Checking, null, busy: true);
        Check("manual check: status, check disabled", checking.StatusKey == "Update.Checking" && !checking.CheckNowEnabled);
        var failedCheck = D(UpdatePhase.CheckFailed, null);
        Check("check failed: status, check enabled", failedCheck.StatusKey == "Update.CheckFailed" && failedCheck.CheckNowEnabled);

        var available = D(UpdatePhase.Available, withInstaller);
        Check("available installed: banner with Atualizar enabled, no page", available.ShowBanner && available.StatusKey == "Update.Available" &&
            available.ShowInstall && available.InstallEnabled && !available.ShowPage && available.ShowDismiss && available.DetailKey == null);
        var autoBusy = D(UpdatePhase.Available, withInstaller, busy: true);
        Check("automatic check running: Atualizar and Procurar agora disabled", autoBusy.ShowInstall && !autoBusy.InstallEnabled && !autoBusy.CheckNowEnabled);
        var manualBusy = D(UpdatePhase.Checking, withInstaller, busy: true);
        Check("manual check with a known release: Atualizar disabled", manualBusy.ShowBanner && !manualBusy.InstallEnabled);
        var portable = D(UpdatePhase.Available, withInstaller, kind: InstallKind.Portable);
        Check("available portable: page only with hint", !portable.ShowInstall && portable.ShowPage && portable.DetailKey == "Update.PortableHint");
        var noAssets = D(UpdatePhase.Available, pageOnly);
        Check("available without installer: page only with hint", !noAssets.ShowInstall && noAssets.ShowPage && noAssets.DetailKey == "Update.PageOnlyHint");

        var downloading = D(UpdatePhase.Downloading, withInstaller, busy: true, percent: 42);
        Check("downloading: progress, no buttons, no dismiss", downloading.ShowProgress && !downloading.ProgressIndeterminate &&
            !downloading.ShowInstall && !downloading.ShowPage && !downloading.ShowDismiss && downloading.DetailKey == "Update.Downloading" &&
            !downloading.CheckNowEnabled);
        var downloadingNoSize = D(UpdatePhase.Downloading, withInstaller, busy: true);
        Check("downloading without size: indeterminate", downloadingNoSize.ProgressIndeterminate && downloadingNoSize.DetailKey == "Update.DownloadingNoSize");
        var verifying = D(UpdatePhase.Verifying, withInstaller, busy: true);
        Check("verifying: indeterminate progress", verifying.ShowProgress && verifying.ProgressIndeterminate && verifying.DetailKey == "Update.Verifying");
        var starting = D(UpdatePhase.Starting, withInstaller, busy: true);
        Check("starting: no buttons", starting.DetailKey == "Update.Starting" && !starting.ShowInstall && !starting.ShowPage);
        var started = D(UpdatePhase.Started, withInstaller, busy: true);
        Check("installer running: message, no buttons, no checks", started.DetailKey == "Update.Started" && !started.ShowInstall &&
            !started.ShowPage && !started.ShowDismiss && !started.ShowProgress && !started.CheckNowEnabled);

        foreach (var (phase, key) in new[]
        {
            (UpdatePhase.InstallerClosed, "Update.InstallerClosed"),
            (UpdatePhase.VerificationFailed, "Update.VerificationFailed"),
            (UpdatePhase.DownloadFailed, "Update.DownloadFailed"),
            (UpdatePhase.Cancelled, "Update.Cancelled"),
            (UpdatePhase.LaunchFailed, "Update.LaunchFailed"),
        })
        {
            var v = D(phase, withInstaller);
            Check($"{phase}: warning, Atualizar again and the release page, checks allowed", v.ShowBanner && v.DetailKey == key &&
                v.DetailIsWarning && v.ShowInstall && v.InstallEnabled && v.ShowPage && v.ShowDismiss && v.CheckNowEnabled && !v.ShowProgress);
        }
        var closedPortable = D(UpdatePhase.InstallerClosed, withInstaller, kind: InstallKind.Portable);
        Check("failure on a portable copy never offers Atualizar", !closedPortable.ShowInstall && closedPortable.ShowPage);

        var dismissed = D(UpdatePhase.Available, withInstaller, dismissed: withInstaller.Version);
        Check("dismissed version: banner hidden, status kept", !dismissed.ShowBanner && dismissed.StatusKey == "Update.Available");
        var dismissedOlder = D(UpdatePhase.Available, withInstaller, dismissed: new ReleaseVersion(0, 8, 9));
        Check("newer than the dismissed version: banner shown", dismissedOlder.ShowBanner);
        var dismissedDownloading = D(UpdatePhase.Downloading, withInstaller, busy: true, percent: 5, dismissed: withInstaller.Version);
        Check("dismissed but downloading: banner shown", dismissedDownloading.ShowBanner);
    }

    // ------------------------------------------------------------------ source wiring

    private static void SourceWiring(string? root)
    {
        root ??= FindSourceRoot();
        bool found = root != null && File.Exists(Path.Combine(root, "UltimateBackBinds.csproj"));
        Check("app source found (src/UltimateBackBinds)", found, root ?? "not found; pass the path as the first argument");
        if (!found) return;

        var checker = File.ReadAllText(Path.Combine(root!, "Core", "UpdateChecker.cs"));
        Check("checker: automatic redirects off", checker.Contains("AllowAutoRedirect = false"));
        Check("checker: cookies off", checker.Contains("UseCookies = false"));
        Check("checker: every download starts on the release path", checker.Contains("UpdateRules.IsAllowedDownloadUrl(url)"));
        Check("checker: every redirect hop validated", checker.Contains("UpdateRules.IsAllowedRedirect(next)"));
        Check("checker: installer hashed on a read-only, no-write/no-delete handle",
            checker.Contains("new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)"));
        Check("checker: installer written without sharing", checker.Contains("FileMode.CreateNew, FileAccess.Write, FileShare.None"));
        Check("checker: silent installer arguments from the rules", checker.Contains("Arguments = UpdateRules.InstallerArguments"));
        Check("checker: no runas verb (the installer asks for consent itself)", !checker.Contains("runas", StringComparison.OrdinalIgnoreCase) && !checker.Contains("Verb ="));
        Check("checker: final path of the open handle checked", checker.Contains("GetFinalPathNameByHandle") &&
            checker.Contains("UpdateRules.IsExpectedFinalPath(finalPath, path)"));
        Check("checker: no reparse point from the updates root to the file", checker.Contains("UpdateRules.PathChain(root, path)") &&
            checker.Contains("FileAttributes.ReparsePoint"));
        Check("checker: updates root chosen by elevation (install folder when elevated)",
            checker.Contains("UpdateRules.GetUpdatesRoot(Elevation.IsElevated, InstallKind, Environment.ProcessPath"));
        Check("checker: no other %LOCALAPPDATA% use", Regex.Matches(checker, "LocalApplicationData").Count == 1);
        Check("checker: installer exit watched", checker.Contains("WaitForExitAsync") && checker.Contains("UpdatePhase.InstallerClosed"));
        Check("checker: install waits for a running check", checker.Contains("await _operation.WaitAsync("));
        Check("checker: a second install request is ignored (atomic flag before the wait)",
            checker.Contains("Interlocked.CompareExchange(ref _installRequested, 1, 0) != 0") &&
            checker.IndexOf("Interlocked.CompareExchange(ref _installRequested", StringComparison.Ordinal) <
            checker.IndexOf("await _operation.WaitAsync(", StringComparison.Ordinal));
        Check("checker: no process to watch → launch failed", Regex.IsMatch(checker,
            @"if \(process == null\)\s*\{[^}]*return \(UpdatePhase\.LaunchFailed, null\);"));
        var window = File.ReadAllText(Path.Combine(root!, "UI", "MainWindow.xaml.cs"));
        Check("window: Atualizar disabled on click", Regex.IsMatch(window,
            @"UpdateInstallButton_Click\([^)]*\)\s*\{[^}]*UpdateInstallButton\.IsEnabled = false;"));
        Check("checker: consent declined (1223) handled", checker.Contains("ErrorCancelled = 1223") && checker.Contains("NativeErrorCode == ErrorCancelled"));
        var literals = Regex.Matches(checker, "\"[a-z]+://[^\"]*\"").Select(m => m.Value).ToList();
        Check("checker: no URL literal (endpoints only from UpdateRules)", literals.Count == 0, string.Join(", ", literals));
        Check("checker: no credentials or tokens sent", !Regex.IsMatch(checker, "Authorization|Bearer|token=", RegexOptions.IgnoreCase));

        var rules = File.ReadAllText(Path.Combine(root!, "Core", "UpdateRules.cs"));
        var hosts = Regex.Matches(rules, "https://([a-z0-9.-]+)/").Select(m => m.Groups[1].Value).Distinct().OrderBy(h => h).ToList();
        Check("rules: only api.github.com and github.com endpoints", hosts.SequenceEqual(new[] { "api.github.com", "github.com" }), string.Join(", ", hosts));

        var config = File.ReadAllText(Path.Combine(root!, "Core", "Config.cs"));
        Check("config: CheckForUpdates defaults to on", config.Contains("public bool CheckForUpdates { get; set; } = true;"));
        var replace = Regex.Match(config, @"public void ReplaceWith\(AppConfig imported\)\s*\{(?<body>[^}]*)\}");
        Check("config: import does not carry CheckForUpdates", replace.Success && !replace.Groups["body"].Value.Contains("CheckForUpdates"));
    }

    /// <summary>Walks up from the tool's folder to the project root that holds src/UltimateBackBinds.</summary>
    private static string? FindSourceRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "UltimateBackBinds");
            if (File.Exists(Path.Combine(candidate, "UltimateBackBinds.csproj"))) return candidate;
        }
        return null;
    }
}
