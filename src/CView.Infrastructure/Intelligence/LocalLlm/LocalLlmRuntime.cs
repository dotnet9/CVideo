using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>管线阶段:与 CVideo 的 LocalLLMRuntime.Stage 一一对应。</summary>
public enum LocalLlmStage
{
    Idle,
    Checking,
    DownloadingRuntime,
    ExtractingRuntime,
    StartingServer,
    DownloadingModel,
    CreatingModel,
    Ready,
    Failed,
}

/// <summary>
/// 本地语言模型的「一键装好」流程。
///
/// 点开关后会依次:下载 Ollama 运行时 → 解压到用户模型目录 → 启动本机服务
/// → 从国内镜像(ModelScope)下载 GGUF → <c>ollama create</c> 注册成模型 → 接入 AI 配置。
/// 全程不需要管理员权限,也不依赖用户预先装过 Ollama;用户自己装/自己起的 Ollama
/// 直接复用,不接管也不升级。
/// </summary>
public sealed class LocalLlmRuntime
{
    public const int ServerPort = 11434;
    public static string LocalBaseUrl => $"http://127.0.0.1:{ServerPort}/v1";

    private static readonly HttpClient Http = new()
    {
        // 本机探测要快失败;下载有自己的挂起检测,不走这个客户端。
        Timeout = TimeSpan.FromSeconds(5),
    };

    private readonly LocalLlmCatalogData _catalog;
    private readonly string _root;
    private readonly string _runtimeDir;
    private readonly string _runtimeBinary;
    private readonly string _ollamaModelsDir;
    private readonly string _downloadsDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _logLock = new();
    private Process? _serverProcess;
    private StreamWriter? _serverLog;

    public LocalLlmRuntime(string? rootDir = null, LocalLlmCatalogData? catalog = null)
    {
        _catalog = catalog ?? LocalLlmCatalog.Load();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _root = rootDir ?? Path.Combine(home, ".cvideo", "models", "LocalLLM");
        _runtimeDir = Path.Combine(_root, "runtime");
        _runtimeBinary = Path.Combine(_runtimeDir, "ollama.exe");
        _ollamaModelsDir = Path.Combine(_root, "ollama");
        _downloadsDir = Path.Combine(_root, "downloads");
        SelectedOptionId = _catalog.DefaultModelId;
    }

    // ── 状态(Changed 在后台线程触发,UI 编组由 ViewModel 负责) ─────────────────

    public event Action? Changed;

    public LocalLlmStage Stage { get; private set; } = LocalLlmStage.Idle;
    public double Progress { get; private set; }
    public string Detail { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public bool IsRuntimeInstalled { get; private set; }
    public bool IsServerRunning { get; private set; }
    public string? RuntimeVersion { get; private set; }
    public IReadOnlyList<string> InstalledModels { get; private set; } = [];
    public string SelectedOptionId { get; private set; }

    public LocalLlmCatalogData Catalog => _catalog;

    public LocalLlmOption SelectedOption =>
        _catalog.Options.FirstOrDefault(o => o.Id == SelectedOptionId) ?? _catalog.Options[0];

    /// <summary>本地推理只在 Windows 桌面端提供(移动端无进程模型)。</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    public bool IsBusy =>
        Stage is LocalLlmStage.Checking or LocalLlmStage.DownloadingRuntime or LocalLlmStage.ExtractingRuntime
            or LocalLlmStage.StartingServer or LocalLlmStage.DownloadingModel or LocalLlmStage.CreatingModel;

    private void SetStage(LocalLlmStage stage, string detail = "", double progress = 0)
    {
        Stage = stage;
        Detail = detail;
        Progress = progress;
        Changed?.Invoke();
    }

    private void Touch() => Changed?.Invoke();

    private static string FailMessage(Exception ex) =>
        ex is LocalizedOperationException localized ? localized.Message : ex.Message;

    // ── 档位与开关 ───────────────────────────────────────────────────────────

    /// <summary>换档位:已就绪且该档还没装时自动补装,避免切了档位却什么都没发生。</summary>
    public async Task SetSelectedOptionAsync(string id, CancellationToken cancellationToken = default)
    {
        if (id == SelectedOptionId || _catalog.Options.All(o => o.Id != id))
        {
            return;
        }

        SelectedOptionId = id;
        Touch();

        var shouldFetch = Stage == LocalLlmStage.Ready
            && IsEnabled
            && !InstalledModels.Contains(id)
            && LocateBinary() is not null;
        if (!shouldFetch)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallSelectedModelAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStage(LocalLlmStage.Idle);
        }
        catch (Exception ex)
        {
            SetStage(LocalLlmStage.Failed, FailMessage(ex));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>开关记忆由调用方持久化;这里只同步内存状态。</summary>
    public void SetEnabled(bool enabled) => IsEnabled = enabled;

    /// <summary>启动时恢复记忆的档位;不触发下载,下载由开关或显式操作触发。</summary>
    public void RestoreSelectedOption(string id)
    {
        if (_catalog.Options.Any(o => o.Id == id) && id != SelectedOptionId)
        {
            SelectedOptionId = id;
            Touch();
        }
    }

    /// <summary>点开关的完整管线:运行时 → 服务 → 模型,任何一步都能从断点重来。</summary>
    public async Task EnableAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            SetStage(LocalLlmStage.Failed, "本地模型仅支持 Windows 桌面端");
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SetStage(LocalLlmStage.Checking, "检查环境…");
            // 用户自己的 Ollama 已经在跑就直接用,不再重复下载运行时;
            // 但 `ollama create` 注册模型要 CLI,找不到可执行文件时仍需备一份。
            var serverUp = await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null;
            string binary;
            if (serverUp && LocateBinary() is { } existing)
            {
                binary = existing;
            }
            else
            {
                binary = await EnsureRuntimeAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!serverUp)
            {
                await EnsureServerAsync(binary, cancellationToken).ConfigureAwait(false);
            }

            await InstallSelectedModelAsync(cancellationToken).ConfigureAwait(false);
            IsEnabled = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStage(LocalLlmStage.Idle);
        }
        catch (Exception ex)
        {
            SetStage(LocalLlmStage.Failed, FailMessage(ex));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>关开关:停掉本机服务(模型文件保留),下次开启直接复用。</summary>
    public async Task DisableAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsEnabled = false;
            StopServer();
            SetStage(LocalLlmStage.Idle);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>服务没在跑就拉起来(设置页的一键启动)。</summary>
    public async Task StartServerIfNeededAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported || IsBusy)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureServerRunningAsync(cancellationToken).ConfigureAwait(false);
            await RefreshStateLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 刷新被打断不算失败。
        }
        catch (Exception ex)
        {
            SetStage(LocalLlmStage.Failed, FailMessage(ex));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>应用退出时调用:服务跟着应用走,模型文件保留,下次启动会再拉起来。</summary>
    public void Shutdown() => StopServer();

    /// <summary>删除运行时与已下载模型,回到「未安装」。</summary>
    public async Task UninstallAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsEnabled = false;
            StopServer();
            TryDeleteDirectory(_runtimeDir);
            TryDeleteDirectory(_ollamaModelsDir);
            TryDeleteDirectory(_downloadsDir);
            IsRuntimeInstalled = false;
            IsServerRunning = false;
            RuntimeVersion = null;
            InstalledModels = [];
            SetStage(LocalLlmStage.Idle);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ── 状态刷新(设置页进入 / 操作后调用) ───────────────────────────────────

    /// <summary>探测环境并按需自愈:拉起服务、重建过期参数、收敛状态。</summary>
    public async Task RefreshStateAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RefreshStateLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 刷新被打断不算失败。
        }
        catch (Exception ex)
        {
            if (!IsBusy)
            {
                SetStage(LocalLlmStage.Failed, FailMessage(ex));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>持锁状态的探测与自愈;调用方必须已持有 <see cref="_gate" />。</summary>
    private async Task RefreshStateLockedAsync(CancellationToken cancellationToken)
    {
        IsRuntimeInstalled = LocateBinary() is not null;
        RuntimeVersion = await BinaryVersionAsync(_runtimeBinary, cancellationToken).ConfigureAwait(false)
            ?? await BinaryVersionAsync(ExternalBinaryCandidates().FirstOrDefault(File.Exists), cancellationToken)
                .ConfigureAwait(false);
        IsServerRunning = await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null;

        // 开关是关的:把上次残留的本机服务(旧版本没停干净的孤儿)收掉。
        // 只认我们运行时目录下的 ollama,不动用户自己装的。
        if (!IsEnabled && IsServerRunning)
        {
            await KillResidualServerAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            IsServerRunning = await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null;
        }

        InstalledModels = await TagsAsync(cancellationToken).ConfigureAwait(false) ?? [];

        if (IsEnabled)
        {
            await EnsureServerRunningAsync(cancellationToken).ConfigureAwait(false);
            InstalledModels = await TagsAsync(cancellationToken).ConfigureAwait(false) ?? InstalledModels;
            if (IsServerRunning && InstalledModels.Contains(SelectedOptionId))
            {
                // 旧版本按 Ollama 默认 num_ctx=4096 注册的模型:按清单重建一次参数,不重下 GGUF。
                await EnsureModelParametersAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (IsEnabled && IsServerRunning && InstalledModels.Contains(SelectedOptionId))
        {
            SetStage(LocalLlmStage.Ready, "运行中 · 全部在本机", 1);
        }
        else if (!IsBusy)
        {
            SetStage(LocalLlmStage.Idle);
        }
    }

    // ── 运行时 ───────────────────────────────────────────────────────────────

    /// <summary>找可用的 ollama.exe:应用自带的优先,再找用户自己装的(默认安装位置 / PATH)。</summary>
    public string? LocateBinary()
    {
        if (File.Exists(_runtimeBinary))
        {
            return _runtimeBinary;
        }

        return ExternalBinaryCandidates().FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> ExternalBinaryCandidates()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(localAppData, "Programs", "Ollama", "ollama.exe");
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return Path.Combine(dir, "ollama.exe");
        }
    }

    /// <summary>读 <c>ollama --version</c>,统一成 <c>v0.40.19</c> 这种形式。</summary>
    public static async Task<string?> BinaryVersionAsync(string? binaryPath, CancellationToken cancellationToken)
    {
        if (binaryPath is null || !File.Exists(binaryPath))
        {
            return null;
        }

        var result = await RunProcessAsync(binaryPath, ["--version"], TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);
        return result.ExitCode == 0 ? ExtractVersion(result.Output) : null;
    }

    /// <summary>从 <c>ollama --version</c> 输出提取版本,统一 <c>v0.40.19</c> 形式。</summary>
    public static string? ExtractVersion(string? text)
    {
        var match = Regex.Match(text ?? string.Empty, @"\d+\.\d+\.\d+");
        return match.Success ? "v" + match.Value : null;
    }

    private async Task<string> EnsureRuntimeAsync(CancellationToken cancellationToken)
    {
        // 我们自己的运行时:版本和清单一致就直接用。
        var current = await BinaryVersionAsync(_runtimeBinary, cancellationToken).ConfigureAwait(false);
        if (current == _catalog.Runtime.Release)
        {
            IsRuntimeInstalled = true;
            return _runtimeBinary;
        }

        // 用户自己装的 Ollama(安装器 / PATH):直接用,不接管也不升级。
        if (!File.Exists(_runtimeBinary) && LocateBinary() is { } external)
        {
            IsRuntimeInstalled = true;
            return external;
        }

        var release = _catalog.Runtime.Release;
        var archive = Path.Combine(_downloadsDir, "ollama-windows-amd64.zip");
        SetStage(LocalLlmStage.DownloadingRuntime,
            $"Ollama 运行时 {release}{(_catalog.Runtime.Bytes > 0 ? $" · {LocalLlmCatalog.BytesText(_catalog.Runtime.Bytes)}" : "")}");
        var progress = new Progress<LocalLlmDownloadProgress>(p =>
        {
            if (p.Total > 0)
            {
                Progress = Math.Clamp((double)p.Received / p.Total, 0, 1);
                Touch();
            }
        });
        await LocalLlmDownloader.DownloadAsync(
            _catalog.Runtime.Urls, archive, _catalog.Runtime.Bytes, progress, cancellationToken)
            .ConfigureAwait(false);

        SetStage(LocalLlmStage.ExtractingRuntime, "解压 Ollama 运行时…");
        // 升级时先清掉旧版本,避免旧 DLL / GPU 库混在新包里。
        TryDeleteDirectory(_runtimeDir);
        Directory.CreateDirectory(_runtimeDir);
        ExtractZip(archive, _runtimeDir);
        TryDeleteFile(archive);
        TryDeleteFile(archive + ".part");
        if (!File.Exists(_runtimeBinary))
        {
            throw new LocalizedOperationException("运行时解压后缺少 ollama.exe");
        }

        IsRuntimeInstalled = true;
        return _runtimeBinary;
    }

    /// <summary>解压 zip,防 Zip Slip:目标路径必须仍在解压目录内。</summary>
    public static void ExtractZip(string archivePath, string targetDir)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var root = Path.GetFullPath(targetDir + Path.DirectorySeparatorChar);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(
                Path.Combine(targetDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new LocalizedOperationException($"压缩包路径可疑:{entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    // ── 服务 ─────────────────────────────────────────────────────────────────

    private async Task EnsureServerAsync(string binary, CancellationToken cancellationToken)
    {
        if (await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            IsServerRunning = true;
            return;
        }

        SetStage(LocalLlmStage.StartingServer, "启动本地服务…");
        StartServer(binary);
        for (var i = 0; i < 60; i++)
        {
            if (await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                IsServerRunning = true;
                return;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        throw new LocalizedOperationException("本地服务启动超时");
    }

    /// <summary>服务没在跑就拉起来,并等它真正可用(最多 6 秒);失败不打断调用方。</summary>
    private async Task EnsureServerRunningAsync(CancellationToken cancellationToken)
    {
        if (await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            IsServerRunning = true;
            return;
        }

        var binary = LocateBinary();
        if (binary is null)
        {
            return;
        }

        StartServer(binary);
        for (var i = 0; i < 20; i++)
        {
            if (await ServerVersionAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                IsServerRunning = true;
                return;
            }

            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }
    }

    private void StartServer(string binary)
    {
        Directory.CreateDirectory(_ollamaModelsDir);
        var logPath = Path.Combine(_ollamaModelsDir, "server.log");
        // Process 只持有句柄,这里要留住 StreamWriter,否则它析构时会把日志关掉。
        _serverLog = new StreamWriter(
            new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read));

        var startInfo = new ProcessStartInfo
        {
            FileName = binary,
            Arguments = "serve",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment["OLLAMA_HOST"] = $"127.0.0.1:{ServerPort}";
        startInfo.Environment["OLLAMA_MODELS"] = _ollamaModelsDir;
        startInfo.Environment["OLLAMA_KEEP_ALIVE"] = "15m";

        var process = Process.Start(startInfo)
            ?? throw new LocalizedOperationException($"无法启动进程:{binary}");
        // 输出异步入日志文件,避免管道缓冲区塞满后服务卡死。
        process.OutputDataReceived += (_, e) => WriteLog(e.Data);
        process.ErrorDataReceived += (_, e) => WriteLog(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _serverProcess = process;
    }

    private void WriteLog(string? line)
    {
        try
        {
            lock (_logLock)
            {
                _serverLog?.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
                _serverLog?.Flush();
            }
        }
        catch (IOException)
        {
            // 日志写失败不影响服务本身。
        }
    }

    /// <summary>停服务:先停自己拉起的进程,再收我们运行时目录下的残留孤儿。</summary>
    private void StopServer()
    {
        if (_serverProcess is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or SystemException)
            {
                // 进程已自行退出,无需处理。
            }

            _serverProcess = null;
        }

        _serverLog?.Dispose();
        _serverLog = null;
        IsServerRunning = false;
    }

    /// <summary>
    /// 上次崩溃留下的孤儿服务:只结束我们运行时目录里的 ollama,
    /// 别动用户自己装的(哪怕它也监听 11434)。
    /// </summary>
    private async Task KillResidualServerAsync(CancellationToken cancellationToken)
    {
        foreach (var pid in await ListeningPidsAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                var module = process.MainModule?.FileName;
                if (module is null
                    || !Path.GetFileName(module).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase)
                    || !module.StartsWith(_runtimeDir, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or SystemException)
            {
                // 进程已退出或无权限查看,跳过。
            }
        }
    }

    /// <summary>本机端口上正在监听的进程号(netstat -ano)。</summary>
    internal static async Task<IReadOnlyList<int>> ListeningPidsAsync(CancellationToken cancellationToken)
    {
        var result = await RunProcessAsync("netstat", ["-ano", "-p", "tcp"], TimeSpan.FromSeconds(5), cancellationToken)
            .ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            return [];
        }

        var pids = new List<int>();
        foreach (var line in result.Output.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 5
                && parts[1].EndsWith($":{ServerPort}", StringComparison.OrdinalIgnoreCase)
                && parts[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(parts[4], out var pid))
            {
                pids.Add(pid);
            }
        }

        return pids;
    }

    // ── 模型 ─────────────────────────────────────────────────────────────────

    /// <summary>装当前档位(下载 → 注册),成功后收敛到 Ready。</summary>
    private async Task InstallSelectedModelAsync(CancellationToken cancellationToken)
    {
        var option = SelectedOption;
        InstalledModels = await TagsAsync(cancellationToken).ConfigureAwait(false) ?? [];
        if (InstalledModels.Contains(option.Id))
        {
            // 已经装过:检查注册时写进去的参数还是不是当前这一套。
            await EnsureModelParametersAsync(cancellationToken).ConfigureAwait(false);
            SetStage(LocalLlmStage.Ready, $"{option.Title} 已就绪", 1);
            return;
        }

        // 视觉模型分两部分(语言模型 + mmproj):进度按总字节算,不分文件各自从 0 开始。
        var paths = new List<string>();
        long finishedBytes = 0;
        foreach (var file in option.Files)
        {
            var destination = Path.Combine(_downloadsDir, file.Name);
            var baseProgress = option.TotalBytes > 0 ? (double)finishedBytes / option.TotalBytes : 0;
            var weight = option.TotalBytes > 0 ? (double)file.Bytes / option.TotalBytes : 1;
            SetStage(LocalLlmStage.DownloadingModel,
                $"{option.Title} · {option.SizeText}", baseProgress);
            var progress = new Progress<LocalLlmDownloadProgress>(p =>
            {
                if (p.Total > 0)
                {
                    Progress = Math.Clamp(baseProgress + (double)p.Received / p.Total * weight, 0, 1);
                    Touch();
                }
            });
            await LocalLlmDownloader.DownloadAsync(file.Urls, destination, file.Bytes, progress, cancellationToken)
                .ConfigureAwait(false);
            finishedBytes += file.Bytes;
            paths.Add(destination);
        }

        SetStage(LocalLlmStage.CreatingModel, $"注册 {option.Id}…");
        var binary = LocateBinary()
            ?? throw new LocalizedOperationException("找不到 ollama 可执行文件");
        await OllamaCreateAsync(binary, option, paths, cancellationToken).ConfigureAwait(false);

        // 注册完成后 GGUF 已经进了 Ollama 自己的库,原件删掉省一份空间。
        foreach (var path in paths)
        {
            TryDeleteFile(path);
        }

        InstalledModels = await TagsAsync(cancellationToken).ConfigureAwait(false) ?? InstalledModels;
        SetStage(LocalLlmStage.Ready, $"{option.Title} 已就绪", 1);
    }

    /// <summary>写 Modelfile 并执行 <c>ollama create</c>。</summary>
    private async Task OllamaCreateAsync(
        string binary, LocalLlmOption option, IReadOnlyList<string> filePaths, CancellationToken cancellationToken)
    {
        var modelfileDir = Path.Combine(_downloadsDir, option.Id.Replace(':', '-'));
        Directory.CreateDirectory(modelfileDir);
        var modelfilePath = Path.Combine(modelfileDir, "Modelfile");
        await File.WriteAllTextAsync(
            modelfilePath, LocalLlmCatalog.BuildModelfile(option, filePaths), cancellationToken)
            .ConfigureAwait(false);

        var result = await RunOllamaAsync(binary, ["create", option.Id, "-f", modelfilePath],
            TimeSpan.FromSeconds(900), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            // 错误取最后一行非空输出(截 320 字符,与 CVideo 一致),避免整页日志刷屏。
            var lastLine = result.Output
                .Split('\n')
                .Select(l => l.Trim())
                .LastOrDefault(l => l.Length > 0) ?? $"退出码 {result.ExitCode}";
            if (lastLine.Length > 320)
            {
                lastLine = lastLine[^320..];
            }

            throw new LocalizedOperationException($"ollama create 失败:{lastLine}");
        }
    }

    /// <summary>换参数不用重新下载 GGUF:FROM 现有模型再写一遍 PARAMETER 就能重建。</summary>
    private async Task EnsureModelParametersAsync(CancellationToken cancellationToken)
    {
        var option = SelectedOption;
        if (!option.Parameters.TryGetValue("num_ctx", out var numCtx))
        {
            return;
        }

        var shown = await ShowModelAsync(option.Id, cancellationToken).ConfigureAwait(false);
        if (shown is null || LocalLlmCatalog.ParameterMatches(shown, "num_ctx", numCtx))
        {
            return;
        }

        SetStage(LocalLlmStage.CreatingModel, $"按新参数重建 {option.Id}…");
        var modelfileDir = Path.Combine(_downloadsDir, option.Id.Replace(':', '-'));
        Directory.CreateDirectory(modelfileDir);
        var modelfilePath = Path.Combine(modelfileDir, "Modelfile");
        await File.WriteAllTextAsync(
            modelfilePath, LocalLlmCatalog.BuildParameterModelfile(option), cancellationToken)
            .ConfigureAwait(false);
        var binary = LocateBinary()
            ?? throw new LocalizedOperationException("找不到 ollama 可执行文件");
        var result = await RunOllamaAsync(binary, ["create", option.Id, "-f", modelfilePath],
            TimeSpan.FromSeconds(300), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new LocalizedOperationException($"按新参数重建失败:退出码 {result.ExitCode}");
        }

        InstalledModels = await TagsAsync(cancellationToken).ConfigureAwait(false) ?? InstalledModels;
    }

    // ── 本机 HTTP(Ollama 原生 API) ──────────────────────────────────────────

    private static async Task<string?> ServerVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1.5));
            using var response = await Http.GetAsync(
                $"http://127.0.0.1:{ServerPort}/api/version", timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                ? version.GetString()
                : "unknown";
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException or SocketException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // 服务没起来是最常见路径,探测失败就是「没在跑」;
            // 本机超时用的 TaskCanceledException 也归入「没在跑」,用户取消除外(继续上抛)。
            return null;
        }
    }

    private async Task<IReadOnlyList<string>?> TagsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await Http.GetAsync(
                $"http://127.0.0.1:{ServerPort}/api/tags", timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return models.EnumerateArray()
                .Select(m => m.TryGetProperty("name", out var name) ? name.GetString() : null)
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!)
                .ToList();
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException or SocketException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    private async Task<string?> ShowModelAsync(string model, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var content = new StringContent(
                JsonSerializer.Serialize(new { name = model }),
                Encoding.UTF8,
                "application/json");
            using var response = await Http.PostAsync(
                $"http://127.0.0.1:{ServerPort}/api/show", content, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("parameters", out var parameters)
                && parameters.ValueKind == JsonValueKind.String
                ? parameters.GetString()
                : null;
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException or SocketException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    // ── 进程工具 ─────────────────────────────────────────────────────────────

    /// <summary>带 Ollama 环境变量的单次命令;stdout/stderr 全文带回,供错误信息使用。</summary>
    private async Task<(int ExitCode, string Output)> RunOllamaAsync(
        string binary, string[] arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = binary,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["OLLAMA_HOST"] = $"127.0.0.1:{ServerPort}";
        startInfo.Environment["OLLAMA_MODELS"] = _ollamaModelsDir;

        using var process = Process.Start(startInfo)
            ?? throw new LocalizedOperationException($"无法启动进程:{binary}");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        string executable, string[] arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return (-1, string.Empty);
        }

        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SystemException)
        {
            // 进程已自行退出,无需处理。
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 删除失败不掩盖主流程结果。
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 服务还没退干净等情况:留给下次清理。
        }
    }
}

/// <summary>带用户可读消息的失败:管线把 Message 直接当阶段文案展示。</summary>
public sealed class LocalizedOperationException(string message) : Exception(message);
