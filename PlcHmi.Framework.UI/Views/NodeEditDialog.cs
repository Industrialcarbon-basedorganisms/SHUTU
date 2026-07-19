using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using PlcHmi.Framework.Runtime;
using PlcHmi.Framework.UI.Models;

namespace PlcHmi.Framework.UI.Views;

/// <summary>
/// 双击节点时弹出的编辑对话框：修改名称、分类色、显示指标。
/// 所有颜色均使用 FindResource 动态查找主题色板，深色/浅色模式自动适配。
/// 返回 null 表示用户取消。
/// </summary>
internal sealed class NodeEditResult
{
    public string DisplayName { get; set; } = "";
    public string CategoryColor { get; set; } = "";
    /// <summary>设备节点类型（罐=Source / Centrifuge / MixTank / WaterTank / CheckValve / HubValve）。</summary>
    public string NodeType { get; set; } = "Source";
    /// <summary>阀门所属设备 deviceKey（仅阀门类型用，如 "TankA"）。</summary>
    public string? ValveHost { get; set; }
    /// <summary>阀门实例名（仅阀门类型用，如 "6#阀" "罐底阀"）。</summary>
    public string? ValveInstance { get; set; }
    public List<(string varName, string label, string unit, LiveVariable? lv)> SelectedMetrics { get; set; } = new();
}

/// <summary>
/// ComboBox 选项项（value/显示文本）。用属性而非 ValueTuple 字段，
/// 因为 WPF 数据绑定只可靠地绑定属性——ValueTuple 的 Item1/Item2 是字段，绑定会静默失败导致下拉空白。
/// </summary>
internal sealed record ComboOption(string Value, string Display)
{
    public override string ToString() => Display;
}

internal static class NodeEditDialog
{
    private static readonly string[] PresetColors =
    {
        // 低饱和度色板：与状态语义色（红/绿/橙）错开，避免类型色与状态色混淆。
        "#4F6D9E", "#6E6199", "#3D7A75", "#8C7A55",
        "#9E5F5B", "#4A8A99", "#5B6BB5", "#A85E86",
        "#6B7280", "#7A8290", "#8C7960", "#5E7C6E",
    };

    /// <summary>从当前应用资源中查找主题感知 Brush（安全查找，缺资源返回 Transparent）。</summary>
    private static Brush R(string key)
        => Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;

    public static NodeEditResult? Show(
        ProcessNodeItem node,
        List<(string varName, string label, string unit, LiveVariable? lv)> availableMetrics,
        List<string> currentMetrics,
        bool allowTypeChange = true)
    {
        var accentBrush = R("AccentBrush");
        var accentColor = accentBrush is SolidColorBrush scb ? scb.Color : Color.FromRgb(59, 130, 246);

        var window = new Window
        {
            Title = "编辑设备节点",
            Width = 380,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
        };
        // 窗口背景用主题色（而非系统色）
        window.SetResourceReference(Window.BackgroundProperty, "ApplicationBackgroundBrush");

        // 自定义标题栏
        var chrome = new WindowChrome
        {
            CaptionHeight = 36,
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(4),
        };
        chrome.CornerRadius = new CornerRadius(8);
        WindowChrome.SetWindowChrome(window, chrome);

        // 外层边框（区分弹窗边界）
        var outerBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        outerBorder.SetResourceReference(Border.BorderBrushProperty, "StrokeStrongBrush");
        outerBorder.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");

        // 根容器
        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        outerBorder.Child = rootGrid;

        // 标题栏（和主窗口结构一致：Border + Grid 两列）
        var titleBar = new Border { Height = 36 };
        titleBar.SetResourceReference(Border.BackgroundProperty, "CaptionBarBackgroundBrush");
        titleBar.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        titleBar.BorderThickness = new Thickness(0, 0, 0, 1);

        var titleBarGrid = new Grid();
        titleBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.Child = titleBarGrid;

        var titleText = new TextBlock
        {
            Text = "编辑设备节点",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(titleText, 0);
        titleBarGrid.Children.Add(titleText);

        // 关闭按钮：复用主窗口的 CaptionCloseButtonStyle
        var closeBtn = new Button
        {
            Content = new TextBlock { Text = "\u2715", FontSize = 11 },
        };
        closeBtn.Style = Application.Current.TryFindResource("CaptionCloseButtonStyle") as Style;
        closeBtn.Click += (_, _) => window.Close();
        Grid.SetColumn(closeBtn, 1);
        titleBarGrid.Children.Add(closeBtn);

        Grid.SetRow(titleBar, 0);
        rootGrid.Children.Add(titleBar);

        // 外层 ScrollViewer
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(20),
        };
        var panel = new StackPanel();
        scrollViewer.Content = panel;

        // ===== 名称 =====
        panel.Children.Add(MakeLabel("设备名称"));

        var nameBox = new TextBox
        {
            Text = node.DisplayName,
            FontSize = 14,
            Margin = new Thickness(0, 4, 0, 16),
            Padding = new Thickness(10, 10, 10, 10),
        };
        nameBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        nameBox.SetResourceReference(Control.BackgroundProperty, "InputBackgroundBrush");
        nameBox.SetResourceReference(Control.BorderBrushProperty, "StrokeStrongBrush");
        nameBox.SetResourceReference(TextBox.CaretBrushProperty, "AccentBrush");
        nameBox.SetResourceReference(TextBox.SelectionBrushProperty, "AccentBrushSubtle");
        panel.Children.Add(nameBox);

        // ===== 设备类型 =====
        panel.Children.Add(MakeLabel("设备类型"));

        var typeItems = new[]
        {
            new ComboOption("Source", "罐"),
            new ComboOption("Centrifuge", "离心机"),
            new ComboOption("MixTank", "混合机"),
            new ComboOption("WaterTank", "水箱"),
            new ComboOption("CheckValve", "阀门(带反馈)"),
            new ComboOption("HubValve", "阀门(无反馈)"),
            new ComboOption("TextLabel", "文本标注"),
        };
        var typeCombo = new ComboBox
        {
            FontSize = 13,
            Margin = new Thickness(0, 4, 0, 16),
            ItemsSource = typeItems,
            DisplayMemberPath = nameof(ComboOption.Display),
            SelectedValuePath = nameof(ComboOption.Value),
        };
        // 套用 ModernComboBoxStyle（含完整 ControlTemplate，下拉 Popup 背景用 CardBackgroundBrush 跟随主题）
        typeCombo.Style = Application.Current.TryFindResource("ModernComboBoxStyle") as Style;
        // 默认选中节点当前类型。Transfer/Receiver 同属"罐"，映射到 Source；
        // 其他不在下拉里的类型（如旧 Custom）回退到第一个选项（罐）。
        var nt = node.NodeType ?? "";
        var currentType = nt is "Source" or "Transfer" or "Receiver" ? "Source" : nt;
        typeCombo.SelectedValue = typeItems.Any(t => t.Value == currentType)
            ? currentType : typeItems[0].Value;
        // 双击编辑现有节点时不允许改类型（避免 Rows 结构与类型不一致）
        typeCombo.IsEnabled = allowTypeChange;
        panel.Children.Add(typeCombo);

        // ===== 阀门配置（仅阀门类型显示）=====
        var valvePanel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(MakeLabel("阀门所属设备"));
        var hostItems = new[] { "TankA", "TankB", "TankC", "TankD", "TankE", "TankF",
            "MixTankA", "MixTankB", "CentrifugeA", "CentrifugeB", "WaterTankA", "WaterTankB" };
        var hostCombo = new ComboBox
        {
            FontSize = 13,
            Margin = new Thickness(0, 4, 0, 8),
            ItemsSource = hostItems,
        };
        // 套用 ModernComboBoxStyle，下拉列表跟随主题（背景/文字/悬停选中态）
        hostCombo.Style = Application.Current.TryFindResource("ModernComboBoxStyle") as Style;
        hostCombo.SelectedIndex = 0;
        valvePanel.Children.Add(hostCombo);

        valvePanel.Children.Add(MakeLabel("阀门实例名（如 6#阀、罐底阀）"));
        var instanceBox = new TextBox
        {
            FontSize = 13,
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(10, 8, 10, 8),
        };
        instanceBox.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        instanceBox.SetResourceReference(Control.BackgroundProperty, "InputBackgroundBrush");
        instanceBox.SetResourceReference(Control.BorderBrushProperty, "StrokeStrongBrush");
        valvePanel.Children.Add(instanceBox);
        panel.Children.Add(valvePanel);

        // 阀门面板的显隐跟随类型选择
        void UpdateValveVisibility()
        {
            var sel = typeCombo.SelectedValue as string ?? "Source";
            valvePanel.Visibility = (sel == "CheckValve" || sel == "HubValve")
                ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateValveVisibility();
        typeCombo.SelectionChanged += (_, _) => UpdateValveVisibility();

        // ===== 颜色 =====
        panel.Children.Add(MakeLabel("分类色"));

        var colorPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        var selectedColor = node.CategoryColor;
        var colorButtons = new List<(Ellipse ellipse, string hex)>();

        // 颜色提示（提前声明，避免 lambda 前向引用报错）
        var colorHint = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 16) };
        colorHint.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");

        // "无颜色"按钮
        var noneBtn = new Button
        {
            Width = 32, Height = 40, Margin = new Thickness(0, 0, 6, 6),
            Content = "无", FontSize = 10,
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = "",
        };
        noneBtn.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
        noneBtn.SetResourceReference(Control.BackgroundProperty, "SecondarySurfaceBrush");
        noneBtn.Click += (_, _) =>
        {
            selectedColor = "";
            UpdateColorSelection(colorButtons, noneBtn, selectedColor, accentColor);
            UpdateColorHint(colorHint, selectedColor);
        };
        colorPanel.Children.Add(noneBtn);

        foreach (var hex in PresetColors)
        {
            var ellipse = new Ellipse
            {
                Width = 28, Height = 28, Margin = new Thickness(3, 0, 3, 6),
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                Stroke = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)),
                StrokeThickness = 1,
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = hex,
            };
            ellipse.MouseLeftButtonDown += (_, _) =>
            {
                selectedColor = hex;
                UpdateColorSelection(colorButtons, noneBtn, selectedColor, accentColor);
                UpdateColorHint(colorHint, selectedColor);
            };
            colorButtons.Add((ellipse, hex));
            colorPanel.Children.Add(ellipse);
        }
        panel.Children.Add(colorPanel);

        // 添加颜色提示到面板
        panel.Children.Add(colorHint);

        // 初始化选中
        UpdateColorSelection(colorButtons, noneBtn, selectedColor, accentColor);
        UpdateColorHint(colorHint, selectedColor);

        // ===== 指标勾选 =====
        panel.Children.Add(MakeLabel("显示指标（勾选要显示的变量）"));

        var checkBoxes = new List<(CheckBox cb, string varName, string label, string unit, LiveVariable? lv)>();
        foreach (var (varName, label, unit, lv) in availableMetrics)
        {
            var displayText = string.IsNullOrEmpty(unit)
                ? $"{label}（{varName}）"
                : $"{label}（{varName}，单位 {unit}）";
            var cb = new CheckBox
            {
                Content = displayText,
                FontSize = 12,
                Margin = new Thickness(0, 3, 0, 3),
                IsChecked = currentMetrics.Contains(varName),
                Tag = varName,
            };
            cb.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            checkBoxes.Add((cb, varName, label, unit, lv));
            panel.Children.Add(cb);
        }

        if (availableMetrics.Count == 0)
        {
            var emptyHint = new TextBlock
            {
                Text = "（该设备没有可用的变量）",
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0),
            };
            emptyHint.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
            panel.Children.Add(emptyHint);
        }

        // ===== 按钮 =====
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0),
        };

        var okBtn = MakeButton("确定", 80, isPrimary: true);
        okBtn.IsDefault = true;
        var cancelBtn = MakeButton("取消", 80, isPrimary: false);
        cancelBtn.IsCancel = true;
        btnPanel.Children.Add(okBtn);
        btnPanel.Children.Add(cancelBtn);
        panel.Children.Add(btnPanel);

        Grid.SetRow(scrollViewer, 1);
        rootGrid.Children.Add(scrollViewer);
        window.Content = outerBorder;

        NodeEditResult? result = null;
        okBtn.Click += (_, _) =>
        {
            var selType = typeCombo.SelectedValue as string ?? "Source";
            // 阀门类型校验：必须填写实例名
            if ((selType == "CheckValve" || selType == "HubValve")
                && string.IsNullOrWhiteSpace(instanceBox.Text))
            {
                MessageBox.Show("请填写阀门实例名（如 6#阀、罐底阀）。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            result = new NodeEditResult
            {
                DisplayName = nameBox.Text.Trim(),
                CategoryColor = selectedColor,
                NodeType = selType,
                ValveHost = (selType == "CheckValve" || selType == "HubValve")
                    ? hostCombo.SelectedItem as string : null,
                ValveInstance = (selType == "CheckValve" || selType == "HubValve")
                    ? instanceBox.Text.Trim() : null,
            };
            foreach (var (cb, varName, label, unit, lv) in checkBoxes)
            {
                if (cb.IsChecked == true)
                    result.SelectedMetrics.Add((varName, label, unit, lv));
            }
            window.Close();
        };

        window.ShowDialog();
        return result;
    }

    private static TextBlock MakeLabel(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return tb;
    }

    private static Button MakeButton(string content, double width, bool isPrimary)
    {
        var btn = new Button
        {
            Content = content,
            Width = width,
            Height = 40,
            Margin = new Thickness(4, 0, 0, 0),
        };
        if (isPrimary)
        {
            btn.SetResourceReference(Control.BackgroundProperty, "AccentBrush");
            btn.Foreground = Brushes.White;
        }
        else
        {
            btn.SetResourceReference(Control.BackgroundProperty, "SecondarySurfaceBrush");
            btn.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            btn.SetResourceReference(Control.BorderBrushProperty, "StrokeStrongBrush");
        }
        return btn;
    }

    private static void UpdateColorSelection(
        List<(Ellipse ellipse, string hex)> colorButtons,
        Button noneBtn,
        string selected,
        Color accentColor)
    {
        var selBrush = new SolidColorBrush(accentColor);
        var unselBrush = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128));

        noneBtn.BorderBrush = selected == "" ? selBrush : unselBrush;
        noneBtn.BorderThickness = selected == "" ? new Thickness(2.5) : new Thickness(1);

        foreach (var (ellipse, hex) in colorButtons)
        {
            ellipse.Stroke = hex == selected ? selBrush : unselBrush;
            ellipse.StrokeThickness = hex == selected ? 3 : 1;
        }
    }

    private static void UpdateColorHint(TextBlock hint, string selected)
    {
        hint.Text = string.IsNullOrEmpty(selected)
            ? "当前：无颜色"
            : $"当前：{selected}";
    }
}
