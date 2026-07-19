using System.Windows.Controls;

namespace PlcHmi.Framework.UI.Controls;

/// <summary>
/// 品牌 Logo 图标控件。
/// 从公司 SVG 中提取图标部分（6 个多边形），用 TextPrimaryBrush 填充，
/// 自动跟随主题（浅色=黑/深色 Logo，深色=白/浅色 Logo）。
/// </summary>
public partial class LogoIcon : UserControl
{
    public LogoIcon()
    {
        InitializeComponent();
    }
}
