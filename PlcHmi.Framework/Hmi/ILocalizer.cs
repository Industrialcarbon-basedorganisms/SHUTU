namespace PlcHmi.Framework.Hmi;

/// <summary>
/// 本地化抽象：框架层显示文本（Bool 开/关、无数据占位符、全局设备名、未注册占位符等）的统一入口。
/// </summary>
/// <remarks>
/// 默认实现 <see cref="ChineseLocalizer"/> 返回现有中文字符串（向后兼容）。
/// 项目可注入英文本地化器（实现本接口）以支持多语言。
/// 设备/状态等业务名称不在框架层本地化，由项目层维护（如 GetChineseName）。
/// </remarks>
public interface ILocalizer
{
    /// <summary>Bool 变量显示为「开」的文本。</summary>
    string BoolOn { get; }

    /// <summary>Bool 变量显示为「关」的文本。</summary>
    string BoolOff { get; }

    /// <summary>无数据/数据不可信时的占位符（Quality=Bad/WaitingForData）。</summary>
    string NoData { get; }

    /// <summary>无设备归属变量的默认设备名（原 "全局"）。</summary>
    string GlobalDeviceName { get; }

    /// <summary>变量未注册时的占位符（{0} 为 Key）。</summary>
    string Unregistered(string key);
}
