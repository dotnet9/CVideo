using System.Diagnostics;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>本机硬件快照:内存总量 + 显卡名/显存(探测不到显卡时走纯 CPU 估算)。</summary>
public sealed record LocalLlmHardware(
    long RamBytes,
    string? GpuName,
    long? VramBytes)
{
    /// <summary>有独立显存可做 GPU 推理(数值来自 nvidia-smi / 注册表探测)。</summary>
    public bool GpuAvailable => VramBytes is > 0;

    /// <summary>硬件一行文(设置页展示)。</summary>
    public string SummaryText
    {
        get
        {
            var ram = LocalLlmCatalog.BytesText(RamBytes);
            var gpu = GpuAvailable
                ? $"{GpuName} {LocalLlmCatalog.BytesText(VramBytes!.Value)}(GPU 加速)"
                : "未检测到独立显卡(CPU 推理)";
            return $"{ram} 内存 · {gpu}";
        }
    }
}

/// <summary>档位适配结论:GPU 加速可跑 / CPU 可跑(偏慢)/ 资源不足。</summary>
public enum LocalLlmFitKind
{
    GpuOk,
    CpuOk,
    Insufficient,
}

/// <summary>
/// 档位适配顾问(纯逻辑,离线可测):按档位下载体积与显存/内存余量估算能否承载。
/// 经验系数:GPU 侧权重+KV 缓存按 1.35× 下载体积估;CPU 侧系统占用按 1.6× 且要留系统余量。
/// </summary>
public static class LocalLlmAdvisor
{
    public const double GpuOverheadFactor = 1.35;
    public const double CpuOverheadFactor = 1.6;

    /// <summary>判定档位在本机怎么跑。numCtx 取档位参数里的 num_ctx(缺省 32768)。</summary>
    public static LocalLlmFitKind Fit(LocalLlmOption option, LocalLlmHardware hardware)
    {
        var ctx = option.Parameters.TryGetValue("num_ctx", out var ctxValue) ? ctxValue : 32768d;
        // KV 缓存随上下文线性涨,粗估:每 16K 上下文在下载体积外多 ~15%。
        var ctxFactor = 1.0 + Math.Min(ctx, 65536) / 16384.0 * 0.15;
        var need = option.TotalBytes;

        if (hardware.GpuAvailable && hardware.VramBytes!.Value >= need * GpuOverheadFactor * ctxFactor)
        {
            return LocalLlmFitKind.GpuOk;
        }

        if (hardware.RamBytes >= need * CpuOverheadFactor * ctxFactor)
        {
            return LocalLlmFitKind.CpuOk;
        }

        return LocalLlmFitKind.Insufficient;
    }

    /// <summary>档位徽标文(UI 标题后缀):GPU 加速 / CPU 可跑(偏慢) / 资源不足。</summary>
    public static string Badge(LocalLlmFitKind kind) => kind switch
    {
        LocalLlmFitKind.GpuOk => "GPU 加速",
        LocalLlmFitKind.CpuOk => "CPU 可跑(偏慢)",
        _ => "资源不足",
    };
}

/// <summary>本机硬件实时探测:Windows 走 nvidia-smi 与显卡注册表;其它平台退化为只读内存。</summary>
public static class LocalLlmHardwareProbe
{
    private static LocalLlmHardware? _cached;

    /// <summary>探测快照(进程内缓存;硬件不会在运行中变化)。</summary>
    public static LocalLlmHardware Probe() => _cached ??= ProbeCore();

    private static LocalLlmHardware ProbeCore()
    {
        var ram = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        string? gpuName = null;
        long? vram = null;

        try
        {
            var probed = ProbeNvidiaSmi() ?? ProbeWindowsRegistry();
            if (probed is { } found)
            {
                gpuName = found.Name;
                vram = found.VramBytes;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            // 探测失败按纯 CPU 处理,不挡设置页。
        }

        return new LocalLlmHardware(ram, gpuName, vram);
    }

    /// <summary>nvidia-smi 查显卡名与显存(装了 NVIDIA 驱动基本都在 System32)。</summary>
    private static (string Name, long VramBytes)? ProbeNvidiaSmi()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            "nvidia-smi",
        };

        foreach (var smi in candidates)
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = smi,
                        Arguments = "--query-gpu=name,memory.total --format=csv,noheader,nounits",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    },
                };
                process.Start();
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(3000);
                if (process.ExitCode != 0)
                {
                    continue;
                }

                var line = output.Split('\n').FirstOrDefault(l => l.Trim().Length > 0);
                if (line is null)
                {
                    continue;
                }

                var parts = line.Split(',');
                if (parts.Length < 2 || !long.TryParse(parts[1].Trim(), out var mib))
                {
                    continue;
                }

                return (parts[0].Trim(), mib * 1024L * 1024L);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                // 换下一个候选路径。
            }
        }

        return null;
    }

    /// <summary>Windows 注册表兜底:显卡描述与显存大小(非 NVIDIA 卡也能拿到显存)。</summary>
    private static (string Name, long VramBytes)? ProbeWindowsRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        const string classKey =
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        var best = (default(string?), default(long));
        foreach (var index in new[] { "0000", "0001", "0002" })
        {
            var value = Microsoft.Win32.Registry.GetValue(
                $@"{classKey}\{index}", "HardwareInformation.qwMemorySize", null);
            if (value is not long size || size <= 0)
            {
                continue;
            }

            var desc = Microsoft.Win32.Registry.GetValue(
                $@"{classKey}\{index}", "DriverDesc", null) as string;
            if (size > best.Item2)
            {
                best = (desc, size);
            }
        }

        return best.Item2 > 0 ? (best.Item1 ?? "显卡", best.Item2) : null;
    }
}
