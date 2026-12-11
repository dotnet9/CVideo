using System.Globalization;
using CodeWF.Toolkit.Lang;

namespace CVideo.Shell.Localization;

/// <summary>
/// 运行时翻译助手:VM/代码侧按当前 culture 取资源字符串(XAML 侧走 codewf:I18n 标记扩展)。
/// 未注册语言插件时 GetResource 回退为键本身,测试与设计态安全。
/// </summary>
public static class Tr
{
    /// <summary>按键取当前语言的文案。</summary>
    public static string R(string key) => I18nManager.Instance.GetResource(key);

    /// <summary>按格式键取文案并填充占位符(资源形如「已撤销:{0}」)。</summary>
    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, I18nManager.Instance.GetResource(key), args);
}
