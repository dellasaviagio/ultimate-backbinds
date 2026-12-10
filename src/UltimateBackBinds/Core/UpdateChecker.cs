using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace UltimateBackBinds.Core;

/// <summary>
/// Looks for a newer release on GitHub and, on the user's click, downloads, verifies and starts its
/// installer (spec §3 Updates). The only request it makes on its own is the "latest release" API call,
/// ~30 s after start and then every 24 h, and only while the setting is on. Nothing about the user or
/// the machine is sent (no token, cookies or query string; the User-Agent carries the app version).
/// Installers are kept in <see cref="UpdateRules.GetUpdatesRoot"/>: the administrators-only install
/// folder when elevated (never the user's %LOCALAPPDATA%), %LOCALAPPDATA% otherwise.
/// Every public member is safe to call from any thread and never throws; <see cref="StateChanged"/> is
/// raised on a background thread.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: Windows' confirmation declined
    private const uint FileAttributeReparsePoint = 0x400;

    private readonly Func<bool> _automaticEnabled;
    private readonly HttpClient _http;
    private readonly Timer _timer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();

    /// <summary>One operation at a time: a check, or a download-verify-run that lasts until the
    /// installer exits. An install waits for a running check instead of being dropped.</summary>
    private readonly SemaphoreSlim _operation = new(1, 1);

    /// <summary>1 while an install is queued or running (until the installer exits): a second
    /// "Atualizar" (e.g. a double click) is ignored instead of downloading and prompting again.</summary>
    private int _installRequested;

    /// <summary>Where installers are downloaded and run from for this process; null = no one-click.</summary>
    private readonly string? _updatesRoot;

    private UpdateState _state = new(UpdatePhase.Idle, null, null);
    private bool _checkedOnce;
    private bool _disposed;

    /// <summary>The verified installer, opened without write/delete sharing until the installer exits.</summary>
    private FileStream? _verifiedInstaller;
    private Process? _installer;

    /// <summary>Raised (on a background thread) whenever <see cref="State"/> changes.</summary>
    public event Action? StateChanged;

    /// <summary>Version of the running app (assembly version, three parts).</summary>
    public ReleaseVersion CurrentVersion { get; } =
        ReleaseVersion.FromAssemblyVersion(Assembly.GetExecutingAssembly().GetName().Version);

    /// <summary>Installed by the installer (one-click update) or portable (release page only).</summary>
    public InstallKind InstallKind { get; } =
        UpdateRules.GetInstallKind(Environment.ProcessPath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    public UpdateState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>The newer release can be installed with one click (installed copy and both assets present).</summary>
    public bool CanInstall(ReleaseInfo? release) =>
        release != null && release.HasInstaller && InstallKind == InstallKind.Installed && _updatesRoot != null;

    /// <summary>What Settings and the banner show now (see <see cref="UpdateRules.Describe"/>).</summary>
    public UpdateView Describe(ReleaseVersion? dismissed)
    {
        var view = UpdateRules.Describe(State, InstallKind, dismissed);
        // No usable download folder (should not happen for an installed copy): the page instead.
        if (_updatesRoot == null && view.ShowInstall) view = view with { ShowInstall = false, ShowPage = true };
        return view;
    }

    /// <param name="automaticEnabled">Read before every automatic check ("Procurar atualizações automaticamente").</param>
    public UpdateChecker(Func<bool> automaticEnabled)
    {
        _automaticEnabled = automaticEnabled;
        _updatesRoot = UpdateRules.GetUpdatesRoot(Elevation.IsElevated, InstallKind, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // every hop is validated by GetFollowingAllowedRedirectsAsync
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UpdateRules.UserAgent(CurrentVersion));
        _timer = new Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Removes leftovers of earlier downloads and schedules the automatic checks.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer.Change(FirstCheckDelay, CheckInterval);
        }
        var root = _updatesRoot;
        if (root != null) Task.Run(() => CleanUpdatesDirectory(root));
    }

    /// <summary>The setting was turned on: check now if nothing was checked yet in this session.</summary>
    public void OnAutomaticEnabled()
    {
        bool check;
        lock (_gate) check = !_checkedOnce && !_disposed;
        if (check) _ = CheckAsync(manual: false);
    }

    private void OnTimer()
    {
        bool enabled;
        try { enabled = _automaticEnabled(); }
        catch { enabled = false; }
        if (enabled) _ = CheckAsync(manual: false);
    }

    // ------------------------------------------------------------------ check

    /// <summary>
    /// Asks GitHub for the latest release. <paramref name="manual"/> ("Procurar agora") also shows a
    /// failure; an automatic failure is only logged and keeps the previous state. While it runs the
    /// state is busy (so "Atualizar" is disabled); nothing is checked while an update is in progress.
    /// </summary>
    public async Task CheckAsync(bool manual)
    {
        try
        {
            if (!_operation.Wait(0))
            {
                if (manual) Log.Write("Procura de atualizações ignorada: outra operação de atualização em andamento.");
                return;
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        UpdateState previous = State;
        try
        {
            lock (_gate) if (_disposed) return;
            SetState(manual ? new UpdateState(UpdatePhase.Checking, previous.Release, null, IsBusy: true) : previous with { IsBusy = true });
            Log.Write(manual ? "Procurando atualizações (pedido pelo usuário)." : "Procurando atualizações.");
            var (release, error) = await FetchLatestAsync().ConfigureAwait(false);
            lock (_gate) _checkedOnce = true;
            if (release == null)
            {
                Log.Write("Falha ao procurar atualizações: " + error);
                SetState(manual ? new UpdateState(UpdatePhase.CheckFailed, previous.Release, null) : previous with { IsBusy = false });
                return;
            }
            if (UpdateRules.IsNewer(release, CurrentVersion))
            {
                Log.Write($"Versão {release.Version} disponível ({(release.HasInstaller ? "com instalador" : "só a página")}; esta cópia: {(InstallKind == InstallKind.Installed ? "instalada" : "portátil")}).");
                SetState(new UpdateState(UpdatePhase.Available, release, null));
            }
            else
            {
                Log.Write($"Nenhuma atualização: a versão mais recente publicada é {release.Version}{(release.IsDraft || release.IsPrerelease ? " (rascunho ou pré-lançamento, ignorada)" : "")}.");
                SetState(new UpdateState(UpdatePhase.UpToDate, null, null));
            }
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao procurar atualizações: " + ex.Message);
            SetState(manual ? new UpdateState(UpdatePhase.CheckFailed, previous.Release, null) : previous with { IsBusy = false });
        }
        finally
        {
            _operation.Release();
        }
    }

    private async Task<(ReleaseInfo? Release, string? Error)> FetchLatestAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UpdateRules.LatestReleaseApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            // No redirect is followed for the API call: it must answer directly.
            if (response.StatusCode != HttpStatusCode.OK)
                return (null, $"HTTP {(int)response.StatusCode}");
            var bytes = await ReadBoundedAsync(response, UpdateRules.MaxReleaseJsonBytes, null, timeout.Token).ConfigureAwait(false);
            if (bytes == null) return (null, "resposta grande demais");
            var release = UpdateRules.ParseRelease(Encoding.UTF8.GetString(bytes), out var error);
            return (release, error);
        }
        catch (OperationCanceledException)
        {
            return (null, _lifetime.IsCancellationRequested ? "app encerrando" : "tempo esgotado");
        }
        catch (HttpRequestException ex)
        {
            return (null, ex.Message);
        }
    }

    // ------------------------------------------------------------------ one-click update

    /// <summary>
    /// "Atualizar": waits for a running check, then downloads the checksum file and the installer of the
    /// known newer release into a new folder under the updates root, checks that the file on disk is the
    /// expected plain file and its SHA-256, and starts it silently. Not elevated, the installer asks for
    /// Windows' confirmation itself; elevated (administrator mode, installed copy) it starts directly
    /// from the administrators-only install folder. The installer closes this app through its exit
    /// signal and reopens it after the upgrade; if it exits while the app still runs, nothing was
    /// updated (<see cref="UpdatePhase.InstallerClosed"/>).
    /// </summary>
    public async Task InstallAsync()
    {
        if (Interlocked.CompareExchange(ref _installRequested, 1, 0) != 0)
        {
            Log.Write("Pedido de atualização ignorado: já há uma atualização em andamento.");
            return;
        }
        try
        {
            await _operation.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            Volatile.Write(ref _installRequested, 0);
            return;
        }
        bool handedOff = false;
        ReleaseInfo? release = null;
        try
        {
            string? root = _updatesRoot;
            lock (_gate)
            {
                if (_disposed) return;
                release = _state.Release;
            }
            if (release == null || root == null || !CanInstall(release))
            {
                Log.Write("Atualização não iniciada: nenhuma versão nova com instalador para esta cópia.");
                return;
            }
            SetState(new UpdateState(UpdatePhase.Downloading, release, 0, IsBusy: true));
            Log.Write($"Baixando a atualização {release.Version}.");
            var folder = CreateDownloadFolder(root);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(DownloadTimeout);

            var sumsBytes = await DownloadAsync(release.SumsUrl!, UpdateRules.MaxSumsBytes, null, timeout.Token).ConfigureAwait(false);
            if (sumsBytes == null) { Fail(UpdatePhase.DownloadFailed, release, root, "SHA256SUMS.txt não baixado"); return; }
            if (!UpdateRules.TryFindSha256(Encoding.UTF8.GetString(sumsBytes), release.InstallerFileName, out var expected))
            {
                Fail(UpdatePhase.VerificationFailed, release, root, "SHA256SUMS.txt sem uma linha válida para " + release.InstallerFileName);
                return;
            }

            var path = Path.Combine(folder, release.InstallerFileName);
            int lastPercent = 0;
            var saved = await DownloadToFileAsync(release.InstallerUrl!, path, percent =>
            {
                if (percent == lastPercent) return;
                lastPercent = percent;
                SetState(new UpdateState(UpdatePhase.Downloading, release, percent, IsBusy: true));
            }, timeout.Token).ConfigureAwait(false);
            if (!saved) { Fail(UpdatePhase.DownloadFailed, release, root, "instalador não baixado"); return; }

            SetState(new UpdateState(UpdatePhase.Verifying, release, null, IsBusy: true));
            // Reopened without write or delete sharing and kept open until the installer exits: the
            // bytes hashed are the bytes Windows runs, and the file cannot be renamed or replaced.
            var installer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (VerifyLocation(installer, root, path) is string problem)
                {
                    installer.Dispose();
                    Fail(UpdatePhase.VerificationFailed, release, root, problem);
                    return;
                }
                var digest = await SHA256.HashDataAsync(installer, timeout.Token).ConfigureAwait(false);
                if (!UpdateRules.HashMatches(expected, digest))
                {
                    installer.Dispose();
                    Fail(UpdatePhase.VerificationFailed, release, root, "o SHA-256 do instalador não confere");
                    return;
                }
                Log.Write($"Instalador {release.Version} verificado (SHA-256 confere).");
                SetState(new UpdateState(UpdatePhase.Starting, release, null, IsBusy: true));
                var (outcome, process) = StartInstaller(path, folder);
                if (outcome != UpdatePhase.Started)
                {
                    installer.Dispose();
                    SetState(new UpdateState(outcome, release, null));
                    CleanUpdatesDirectory(root);
                    return;
                }
                lock (_gate)
                {
                    if (_disposed)
                    {
                        installer.Dispose();
                        process?.Dispose();
                        return;
                    }
                    _verifiedInstaller = installer;
                    _installer = process;
                }
                SetState(new UpdateState(UpdatePhase.Started, release, null, IsBusy: true));
                handedOff = true; // the watcher releases the operation when the installer exits
                _ = WatchInstallerAsync(process!, release, root);
            }
            catch
            {
                lock (_gate)
                {
                    if (_verifiedInstaller != installer) installer.Dispose();
                }
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            if (release != null && _updatesRoot != null)
                Fail(UpdatePhase.DownloadFailed, release, _updatesRoot, _lifetime.IsCancellationRequested ? "app encerrando" : "tempo esgotado");
        }
        catch (Exception ex)
        {
            if (release != null && _updatesRoot != null) Fail(UpdatePhase.DownloadFailed, release, _updatesRoot, ex.Message);
            else Log.Write("Falha na atualização: " + ex.Message);
        }
        finally
        {
            if (!handedOff) EndInstall();
        }
    }

    /// <summary>Allows "Atualizar" and checks again (the install request first, then the operation).</summary>
    private void EndInstall()
    {
        Volatile.Write(ref _installRequested, 0);
        try { _operation.Release(); }
        catch (ObjectDisposedException) { }
    }

    private void Fail(UpdatePhase phase, ReleaseInfo release, string root, string reason)
    {
        Log.Write((phase == UpdatePhase.VerificationFailed ? "Falha na verificação do download: " : "Falha ao baixar a atualização: ") + reason + ". Nada foi executado.");
        SetState(new UpdateState(phase, release, null));
        CleanUpdatesDirectory(root);
    }

    /// <summary>
    /// The open handle must name exactly the expected file, and neither it nor any folder from the
    /// updates root down to it may be a reparse point (junction, symbolic link, mount point). Returns
    /// the problem, or null.
    /// </summary>
    private static string? VerifyLocation(FileStream installer, string root, string path)
    {
        var finalPath = GetFinalPath(installer.SafeFileHandle);
        if (!UpdateRules.IsExpectedFinalPath(finalPath, path))
            return "o arquivo aberto não é o esperado (" + (finalPath ?? "caminho desconhecido") + ")";
        var chain = UpdateRules.PathChain(root, path);
        if (chain == null) return "o instalador está fora da pasta de atualizações";
        foreach (var entry in chain)
        {
            if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                return "há um link no caminho do instalador";
        }
        return null;
    }

    /// <summary>
    /// Starts the installer with the default verb: not elevated, the installer asks for Windows'
    /// confirmation itself; elevated, it inherits this process's rights. Returns the Process to watch.
    /// </summary>
    private static (UpdatePhase Outcome, Process? Process) StartInstaller(string path, string folder)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = path,
                Arguments = UpdateRules.InstallerArguments,
                WorkingDirectory = folder,
                UseShellExecute = true,
            });
            if (process == null)
            {
                // No process to watch: treated as a failed launch (the file is released and removed).
                Log.Write("Falha ao abrir o instalador: o Windows não informou o processo iniciado.");
                return (UpdatePhase.LaunchFailed, null);
            }
            Log.Write("Instalador iniciado; ele fecha e reabre o app.");
            return (UpdatePhase.Started, process);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            Log.Write("Atualização cancelada: o pedido de confirmação do Windows foi recusado.");
            return (UpdatePhase.Cancelled, null);
        }
        catch (Exception ex)
        {
            Log.Write("Falha ao abrir o instalador: " + ex.Message);
            return (UpdatePhase.LaunchFailed, null);
        }
    }

    /// <summary>
    /// A successful upgrade closes this app before the installer ends. If the installer exits while the
    /// app still runs (confirmation declined, setup cancelled or failed), nothing was updated: release
    /// the verified file, clean the updates folder and allow checks and "Atualizar" again.
    /// </summary>
    private async Task WatchInstallerAsync(Process process, ReleaseInfo release, string root)
    {
        try
        {
            await process.WaitForExitAsync(_lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // the app is exiting (Dispose closes the handles); the operation stays taken
        }
        catch (Exception ex)
        {
            // Exit unknown: keep the file locked (closed at app exit) and the install request taken (no
            // second installer), and just allow checks again.
            Log.Write("Não deu para acompanhar o instalador: " + ex.Message);
            try { _operation.Release(); }
            catch (ObjectDisposedException) { }
            return;
        }
        try
        {
            string code;
            try { code = process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            catch { code = "desconhecido"; }
            lock (_gate)
            {
                if (_disposed) return;
                _verifiedInstaller?.Dispose();
                _verifiedInstaller = null;
                _installer?.Dispose();
                _installer = null;
            }
            Log.Write($"O instalador fechou sem atualizar (código {code}).");
            CleanUpdatesDirectory(root);
            SetState(new UpdateState(UpdatePhase.InstallerClosed, release, null));
        }
        finally
        {
            EndInstall();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    /// <summary>The normalized DOS path of an open file (GetFinalPathNameByHandle), or null.</summary>
    private static string? GetFinalPath(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0); // FILE_NAME_NORMALIZED | VOLUME_NAME_DOS
            if (length == 0) return null;
            if (length < buffer.Length) return new string(buffer, 0, (int)length);
            buffer = new char[length + 1];
        }
        return null;
    }

    // ------------------------------------------------------------------ downloads

    /// <summary>Downloads at most <paramref name="maxBytes"/> into memory; null on any failure (logged).</summary>
    private async Task<byte[]?> DownloadAsync(string url, int maxBytes, Action<int>? progress, CancellationToken token)
    {
        using var response = await GetFollowingAllowedRedirectsAsync(url, token).ConfigureAwait(false);
        if (response == null) return null;
        var bytes = await ReadBoundedAsync(response, maxBytes, progress, token).ConfigureAwait(false);
        if (bytes == null) Log.Write("Download maior que o limite permitido.");
        return bytes;
    }

    /// <summary>Saves the installer with no sharing; false (and the partial file removed) on any failure.</summary>
    private async Task<bool> DownloadToFileAsync(string url, string path, Action<int> progress, CancellationToken token)
    {
        using var response = await GetFollowingAllowedRedirectsAsync(url, token).ConfigureAwait(false);
        if (response == null) return false;
        long? length = response.Content.Headers.ContentLength;
        if (length > UpdateRules.MaxInstallerBytes)
        {
            Log.Write("Instalador maior que o limite permitido.");
            return false;
        }
        bool complete = false;
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > UpdateRules.MaxInstallerBytes)
                {
                    Log.Write("Instalador maior que o limite permitido.");
                    return false;
                }
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                if (length is > 0) progress((int)Math.Min(100, total * 100 / length.Value));
            }
            if (length is long expectedLength && total != expectedLength)
            {
                Log.Write("Download do instalador incompleto.");
                return false;
            }
            await target.FlushAsync(token).ConfigureAwait(false);
            complete = total > 0;
            return complete;
        }
        finally
        {
            if (!complete) TryDelete(path);
        }
    }

    /// <summary>
    /// GET with redirects followed by hand: the first URL must be on the project's release download
    /// path and every hop (at most <see cref="UpdateRules.MaxRedirects"/>) must be HTTPS to an allowed
    /// host. Returns the final 200 response, or null (logged).
    /// </summary>
    private async Task<HttpResponseMessage?> GetFollowingAllowedRedirectsAsync(string url, CancellationToken token)
    {
        if (!UpdateRules.IsAllowedDownloadUrl(url))
        {
            Log.Write("Endereço de download recusado (fora da página de versões do projeto).");
            return null;
        }
        var current = new Uri(url);
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status == 200) return response;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location == null || hop >= UpdateRules.MaxRedirects)
                {
                    Log.Write("Download recusado: redirecionamento sem destino ou redirecionamentos demais.");
                    return null;
                }
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!UpdateRules.IsAllowedRedirect(next))
                {
                    Log.Write($"Download recusado: redirecionamento para um endereço não permitido ({next.Scheme}://{next.Host}).");
                    return null;
                }
                current = next;
                continue;
            }
            response.Dispose();
            Log.Write($"Download falhou: HTTP {status}.");
            return null;
        }
    }

    /// <summary>Reads the body, refusing more than <paramref name="maxBytes"/> (null then).</summary>
    private static async Task<byte[]?> ReadBoundedAsync(HttpResponseMessage response, int maxBytes, Action<int>? progress, CancellationToken token)
    {
        long? length = response.Content.Headers.ContentLength;
        if (length > maxBytes) return null;
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > maxBytes) return null;
            memory.Write(buffer, 0, read);
            if (progress != null && length is > 0) progress((int)Math.Min(100, memory.Length * 100 / length.Value));
        }
        return memory.ToArray();
    }

    // ------------------------------------------------------------------ files

    /// <summary>Empties the updates root, then creates a new randomly named folder in it.</summary>
    private static string CreateDownloadFolder(string root)
    {
        CleanUpdatesDirectory(root);
        var info = Directory.CreateDirectory(root);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            (info.Parent?.Attributes.HasFlag(FileAttributes.ReparsePoint) ?? false))
            throw new IOException("a pasta de atualizações é um link");
        var folder = Path.Combine(info.FullName, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(folder)) throw new IOException("pasta de download já existe");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Best-effort removal of everything in the updates root (a running installer's file stays). A
    /// junction or symbolic link — the root itself, its parent or an entry inside — is removed as a link
    /// and never followed. Only ever called with this process's root (<see cref="UpdateRules.GetUpdatesRoot"/>),
    /// so an elevated app never cleans the user's %LOCALAPPDATA%.
    /// </summary>
    private static void CleanUpdatesDirectory(string root)
    {
        try
        {
            var info = new DirectoryInfo(root);
            var parent = info.Parent;
            if (parent is { Exists: true } && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Log.Write("A pasta que contém a pasta de atualizações é um link; ela não foi limpa.");
                return;
            }
            if (!info.Exists) return;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                info.Delete(); // removes the link only
                return;
            }
            foreach (var entry in info.EnumerateFileSystemInfos())
            {
                try
                {
                    if (entry is DirectoryInfo directory && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        directory.Delete(recursive: true); // does not descend into links
                    else
                        entry.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // in use (an installer still running) or locked: removed at a later start
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Não deu para limpar a pasta de atualizações: " + ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ state

    private void SetState(UpdateState state)
    {
        lock (_gate)
        {
            if (_disposed || _state == state) return;
            _state = state;
        }
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write("Erro ao mostrar o estado da atualização: " + ex.Message);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _verifiedInstaller?.Dispose();
            _verifiedInstaller = null;
            _installer?.Dispose(); // only the handle: a running installer keeps running
            _installer = null;
        }
        try
        {
            _timer.Dispose();
            _lifetime.Cancel();
            _http.Dispose();
        }
        catch
        {
            // shutting down
        }
    }
}
