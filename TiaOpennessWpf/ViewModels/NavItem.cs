namespace TiaOpennessWpf.ViewModels;

/// <summary>侧边栏导航菜单项（驱动 Prism 区域导航）。</summary>
public sealed class NavItem
{
    public string Title { get; init; } = "";
    public string View { get; init; } = "";
    /// <summary>菜单图标资源路径（pack URI，指向 Assets/Images/menus 下的彩色 PNG）。
    /// 仅在 <see cref="Glyph"/> 为空时作为兜底显示（双轨兼容：Segoe Fluent 字体在 Win10 可能缺失）。</summary>
    public string IconSource { get; init; } = "";
    /// <summary>Segoe Fluent Icons 字体图标码点（如 "\uE71B"）。非空时优先于 <see cref="IconSource"/> 渲染，
    /// 解决 10 个 PNG 被 22 页复用导致语义错乱的问题。</summary>
    public string Glyph { get; init; } = "";
    /// <summary>侧边栏分组名称，用于 GroupStyle 按工作流阶段分组展示。</summary>
    public string Group { get; init; } = "";
}
