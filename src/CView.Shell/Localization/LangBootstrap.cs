using System.Globalization;
using CodeWF.Toolkit.Lang;
using CodeWF.Toolkit.Lang.Json;

namespace CVideo.Shell.Localization;

/// <summary>
/// i18n 引导:应用启动时注册 JSON 语言插件并设定默认 culture;
/// 语言文件随包输出到 I18n/ 目录,用户数据目录可放置覆盖文件(后续扩展)。
/// </summary>
public static class LangBootstrap
{
    private static bool _initialized;

    public static void Initialize(string? contentRoot = null)
    {
        if (_initialized)
        {
            return;
        }

        var folder = Path.Combine(contentRoot ?? AppContext.BaseDirectory, "I18n");
        Directory.CreateDirectory(folder);
        ExtractAndroidAssets(folder);
        I18nManager.Instance.Register(
            new JsonLangPlugin { ResourceFolder = folder },
            CultureInfo.GetCultureInfo("zh-CN"));
        I18nManager.Instance.Culture = CultureInfo.GetCultureInfo("zh-CN");
        _initialized = true;
    }

    /// <summary>
    /// Android:语言 JSON 打包在 APK assets(I18n/&lt;库&gt;/),文件系统没有;
    /// 首次引导前落盘到数据目录(JsonLangPlugin 只认文件夹)。桌面无此目录,跳过。
    /// </summary>
    private static void ExtractAndroidAssets(string folder)
    {
#if ANDROID
        try
        {
            var assets = Android.App.Application.Context.Assets!;
            foreach (var ns in assets.List("I18n") ?? [])
            {
                var targetDir = Path.Combine(folder, ns);
                Directory.CreateDirectory(targetDir);
                foreach (var file in assets.List($"I18n/{ns}") ?? [])
                {
                    var target = Path.Combine(targetDir, file);
                    if (File.Exists(target))
                    {
                        continue; // 已落盘:保持用户数据目录语义(不覆盖)。
                    }

                    using var source = assets.Open($"I18n/{ns}/{file}");
                    using var stream = File.Create(target);
                    source.CopyTo(stream);
                }
            }
        }
        catch (Exception ex)
        {
            // 诊断落盘:Trace 不进 logcat,写文件实证异常(AV 联调期,稳定后可撤)。
            try
            {
                File.WriteAllText(Path.Combine(folder, "extract-error.txt"), ex.ToString());
            }
            catch
            {
                // 连错误文件都写不进:folder 不可写,资源根选择有问题。
            }
        }
#endif
    }

    /// <summary>运行时切换语言(设置页语言选择器调用)。</summary>
    public static void SetCulture(string cultureName)
    {
        Initialize();
        I18nManager.Instance.Culture = CultureInfo.GetCultureInfo(cultureName);
    }
}
