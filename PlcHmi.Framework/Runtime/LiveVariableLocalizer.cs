namespace PlcHmi.Framework.Runtime;

using PlcHmi.Framework.Hmi;

/// <summary>
/// LiveVariable 显示文本的本地化入口（全局，默认中文）。
/// 项目启动时设置 <see cref="Current"/> 可切换语言。
/// </summary>
/// <remarks>
/// 语言热切换：修改 <see cref="Current"/> 会触发 <see cref="LanguageChanged"/> 事件。
/// LiveVariable 订阅该事件，在语言切换时自动刷新 DisplayValue 的 PropertyChanged，
/// 让 WPF 绑定立即刷新（无需值本身变化）。
/// </remarks>
public static class LiveVariableLocalizer
{
    private static volatile ILocalizer _current = ChineseLocalizer.Instance;

    /// <summary>当前本地化器（默认中文）。设置时触发 <see cref="LanguageChanged"/>。</summary>
    public static ILocalizer Current
    {
        get => _current;
        set
        {
            var newLocalizer = value ?? ChineseLocalizer.Instance;
            var changed = !ReferenceEquals(_current, newLocalizer);
            _current = newLocalizer;
            if (changed) LanguageChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 语言切换事件。修改 <see cref="Current"/> 且引用确实变化时触发。
    /// </summary>
    public static event EventHandler? LanguageChanged;
}
