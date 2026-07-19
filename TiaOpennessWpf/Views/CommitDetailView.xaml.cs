using System;
using System.Windows;
using System.Windows.Controls;

namespace TiaOpennessWpf.Views;

/// <summary>
/// 「提交详情」弹窗内容：展示单次提交的完整信息与变更文件清单。
/// 供 VersionControlViewModel.ViewCommitDetailCmd 调用。
/// </summary>
public sealed partial class CommitDetailView : UserControl
{
    public CommitDetailView()
    {
        InitializeComponent();
    }

    /// <summary>由宿主在 ShowDialogWithMask 后设置，用于关闭弹窗。</summary>
    public Action? CloseAction { get; set; }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseAction?.Invoke();
}
