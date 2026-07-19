namespace PlcHmi.Framework.Hmi;

/// <summary>
/// 中文本地化器（默认实现）。
/// 返回现有中文字符串，保证迁移后行为和测试断言不变。
/// </summary>
public sealed class ChineseLocalizer : ILocalizer
{
    /// <summary>默认单例（无状态，可安全共享）。</summary>
    public static readonly ChineseLocalizer Instance = new();

    public string BoolOn => "开";
    public string BoolOff => "关";
    public string NoData => "—";
    public string GlobalDeviceName => "全局";
    public string Unregistered(string key) => $"(未注册:{key})";
}
