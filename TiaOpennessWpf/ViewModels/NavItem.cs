using MaterialDesignThemes.Wpf;

namespace TiaOpennessWpf.ViewModels;

/// <summary>侧边栏导航菜单项（驱动 Prism 区域导航）。</summary>
public sealed class NavItem
{
    public string Title { get; init; } = "";
    public string View { get; init; } = "";
    /// <summary>MD PackIcon 矢量图标（路径数据内嵌在库中，不依赖系统字体，任何 Windows 版本都能渲染）。</summary>
    public PackIconKind IconKind { get; init; } = PackIconKind.CircleOutline;
    /// <summary>侧边栏分组名称，用于 GroupStyle 按工作流阶段分组展示。</summary>
    public string Group { get; init; } = "";
}
