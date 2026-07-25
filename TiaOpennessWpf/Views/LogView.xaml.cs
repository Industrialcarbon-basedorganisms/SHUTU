using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TiaOpennessWpf.ViewModels;

namespace TiaOpennessWpf.Views;

public partial class LogView : UserControl
{
    public LogView()
    {
        InitializeComponent();
        Loaded += (_, _) => { if (DataContext is LogViewModel vm) vm.Start(); };
        Unloaded += (_, _) => { if (DataContext is LogViewModel vm) vm.Stop(); };
    }

    private void CopyOperationLog_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is LogViewModel vm)
            Clipboard.SetText(string.Join("\n", vm.OperationLog));
    }

    private void CopyServerLog_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is LogViewModel vm)
            Clipboard.SetText(vm.ServerLog ?? string.Empty);
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // MCP 服务器日志目录：%LOCALAPPDATA%\TiaOpennessMcp\
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TiaOpennessMcp");
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }
        catch { }
    }
}
