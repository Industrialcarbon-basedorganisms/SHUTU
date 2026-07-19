using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace TiaOpennessWpf.Controls;

/// <summary>
/// 把 TIA Openness 导出的 LAD/FBD 块 XML（NetworkSource/FlgNet）
/// 渲染为西门子 TIA Portal 博途风格的梯形图。
/// </summary>
public static class LadderRenderer
{
    // ── 布局常量 ──
    private const double LeftRailX = 24;       // 左母线 X
    private const double RailRightMargin = 36;   // 最右侧留空
    private const double ColWidth = 130;         // 每列宽度（TIA 触点间距较宽）
    private const double RowHeight = 70;         // 每行高度
    private const double ContactW = 20;          // 触点宽度
    private const double ContactH = 30;         // 触点高度
    private const double CoilW = 18;            // 线圈半宽
    private const double CoilH = 22;            // 线圈半高
    private const double BoxW = 80;              // 方框指令宽
    private const double BoxH = 34;              // 方框指令高
    private const double LabelGap = 5;           // 标签与符号间距

    // ── 博途真实配色 ──
    private static readonly Color RailColor = Color.FromRgb(0x00, 0x00, 0x00);      // 左母线：黑色
    private static readonly Color WireColor = Color.FromRgb(0x00, 0x00, 0x00);      // 连线：黑色
    private static readonly Color SymbolColor = Color.FromRgb(0x00, 0x00, 0x00);    // 触点/线圈符号：黑色
    private static readonly Color AddressColor = Color.FromRgb(0x00, 0x80, 0x80);    // %M100.0 地址：蓝绿
    private static readonly Color TagColor = Color.FromRgb(0x00, 0x00, 0x00);      // "Tag_1"：黑色
    private static readonly Color NetBarColor = Color.FromRgb(0xDD, 0xDD, 0xDD);    // 网络标题栏灰
    private static readonly Color BgColor = Color.FromRgb(0xFF, 0xFF, 0xFF);      // 背景：纯白

    private static readonly Brush RailB = new SolidColorBrush(RailColor);
    private static readonly Brush WireB = new SolidColorBrush(WireColor);
    private static readonly Brush SymbolB = new SolidColorBrush(SymbolColor);
    private static readonly Brush AddressB = new SolidColorBrush(AddressColor);
    private static readonly Brush TagB = new SolidColorBrush(TagColor);
    private static readonly Brush NetBarB = new SolidColorBrush(NetBarColor);
    private static readonly Brush BgB = new SolidColorBrush(BgColor);

    // ──────────────────────────────────────────────
    //  入口
    // ──────────────────────────────────────────────

    public static UIElement? Render(string xml)
    {
        try
        {
            var doc = TiaOpennessWpf.Services.SafeXml.Parse(xml);
            var networks = doc.Descendants().Where(e => LocalName(e) == "Network").ToList();
            var flgNets = doc.Descendants().Where(e => LocalName(e) == "FlgNet").ToList();

            var outerPanel = new StackPanel
            {
                Background = BgB,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            int idx = 1;
            bool any = false;

            foreach (var net in networks)
            {
                var flg = net.Descendants().FirstOrDefault(e => LocalName(e) == "FlgNet");
                outerPanel.Children.Add(BuildNetworkBlock(net, flg, idx++));
                any = true;
            }

            if (networks.Count == 0)
            {
                foreach (var flg in flgNets)
                {
                    outerPanel.Children.Add(BuildNetworkBlock(null, flg, idx++));
                    any = true;
                }
            }

            if (!any)
                return EmptyMessage("（未找到可渲染的梯形图数据）");

            var rootScroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = outerPanel,
            };
            return rootScroller;
        }
        catch (Exception ex)
        {
            return EmptyMessage("梯形图解析失败: " + ex.Message);
        }
    }

    private static UIElement EmptyMessage(string text)
        => new TextBlock
        {
            Text = text,
            Foreground = Brushes.Gray,
            Margin = new Thickness(16),
            Background = BgB,
        };

    // ──────────────────────────────────────────────
    //  网络块（标题栏 + 画布）
    // ──────────────────────────────────────────────

    private static Border BuildNetworkBlock(XElement? net, XElement? flg, int idx)
    {
        var container = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 1) 标题栏：程序段 X:
        var titleText = net?.Descendants().FirstOrDefault(e => LocalName(e) == "NetworkName")?.Value?.Trim();
        var titleBar = new Border
        {
            Background = NetBarB,
            Padding = new Thickness(10, 4, 10, 4),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        titleBar.Child = new TextBlock
        {
            Text = $"程序段 {idx}:  {titleText}",
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(titleBar);
        Grid.SetRow(titleBar, 0);

        // 2) 注释行
        var comment = net?.Descendants().FirstOrDefault(e => LocalName(e) == "Comment")?.Value?.Trim()
            ?? "注释";
        var commentRow = new Border
        {
            Background = Brushes.White,
            Padding = new Thickness(10, 2, 10, 2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        commentRow.Child = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(comment) ? "注释" : comment,
            FontSize = 11,
            Foreground = Brushes.Gray,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(commentRow);
        Grid.SetRow(commentRow, 1);

        // 3) 画布区域
        if (flg == null)
        {
            var empty = new TextBlock
            {
                Text = "（无可渲染的梯形图源）",
                Foreground = Brushes.Gray,
                Margin = new Thickness(16, 12, 16, 12),
            };
            grid.Children.Add(empty);
            Grid.SetRow(empty, 2);
        }
        else
        {
            var canvasWrapper = RenderFlgNet(flg);
            grid.Children.Add(canvasWrapper);
            Grid.SetRow(canvasWrapper, 2);
        }

        container.Child = grid;
        return container;
    }

    // ──────────────────────────────────────────────
    //  FlgNet → Canvas
    // ──────────────────────────────────────────────

    private static UIElement RenderFlgNet(XElement flg)
    {
        var parts = flg.Descendants().Where(e => LocalName(e) == "Part").ToList();
        var accesses = flg.Descendants().Where(e => LocalName(e) == "Access").ToList();
        var wires = flg.Descendants().Where(e => LocalName(e) == "Wire").ToList();

        // 1) Part 基本信息
        var partInfo = new Dictionary<int, PartInfo>();
        foreach (var p in parts)
        {
            var uid = GetUid(p);
            if (!uid.HasValue) continue;
            var type = Attr(p, "Name") ?? "Box";
            bool negated = p.Elements().Any(e => LocalName(e) == "Negated");
            partInfo[uid.Value] = new PartInfo(uid.Value, type, null, null, negated);
        }

        // 2) Access 变量信息（同时提取地址和符号名）
        var accessInfo = new Dictionary<int, AccessInfo>();
        foreach (var a in accesses)
        {
            var uid = GetUid(a);
            if (!uid.HasValue) continue;

            string? address = null;
            string? tag = null;

            var symbol = a.Descendants().FirstOrDefault(e => LocalName(e) == "Symbol");
            if (symbol != null)
            {
                var comp = symbol.Descendants().FirstOrDefault(e => LocalName(e) == "Component");
                tag = comp != null ? Attr(comp, "Name") : null;

                var addr = comp?.Descendants().FirstOrDefault(e => LocalName(e) == "Address");
                if (addr != null)
                    address = FormatAddress(addr);
            }

            if (string.IsNullOrEmpty(address))
            {
                var constant = a.Descendants().FirstOrDefault(e => LocalName(e) == "Constant");
                if (constant != null)
                {
                    var addr = constant.Descendants().FirstOrDefault(e => LocalName(e) == "Address");
                    if (addr != null)
                        address = FormatAddress(addr);
                }
            }

            if (string.IsNullOrEmpty(tag))
            {
                var comp = a.Descendants().FirstOrDefault(e => LocalName(e) == "Component");
                tag = comp != null ? Attr(comp, "Name") : null;
            }

            accessInfo[uid.Value] = new AccessInfo(uid.Value, address, tag);
        }

        // 3) 解析连线：建立原始邻接、绑定 Access、收集母线连接
        var outAdj = new Dictionary<int, List<int>>();
        var inAdj = new Dictionary<int, List<int>>();
        var railWires = new List<XElement>();

        foreach (var w in wires)
        {
            var children = w.Elements().ToList();
            bool hasRail = children.Any(e => LocalName(e) == "Powerrail");
            var nameCons = new List<int>();
            foreach (var e in children.Where(e => LocalName(e) == "NameCon"))
            {
                var uid = GetUid(e);
                if (uid.HasValue) nameCons.Add(uid.Value);
            }
            var identCons = new List<int>();
            foreach (var e in children.Where(e => LocalName(e) == "IdentCon"))
            {
                var uid = GetUid(e);
                if (uid.HasValue) identCons.Add(uid.Value);
            }

            if (hasRail)
            {
                railWires.Add(w);
                continue;
            }

            var endpoints = nameCons.Concat(identCons).ToList();
            if (endpoints.Count < 2) continue;
            int a = endpoints[0], b = endpoints[1];

            if (partInfo.ContainsKey(a) && partInfo.ContainsKey(b))
            {
                GetOrAdd(outAdj, a).Add(b);
                GetOrAdd(inAdj, b).Add(a);
            }
            else if (partInfo.ContainsKey(b) && accessInfo.TryGetValue(a, out var ai))
            {
                partInfo[b].BindAccess(ai);
            }
            else if (partInfo.ContainsKey(a) && accessInfo.TryGetValue(b, out ai))
            {
                partInfo[a].BindAccess(ai);
            }
        }

        // 4) 识别 O / A / ON 等节点（并联/串联汇合点），保留用于后续布线
        var junctions = new HashSet<int>();
        foreach (var kv in partInfo)
            if (IsJunctionPart(kv.Value.Type))
                junctions.Add(kv.Key);

        var junctionInputs = new Dictionary<int, List<int>>();
        var junctionOutput = new Dictionary<int, int>();
        foreach (var w in wires)
        {
            var children = w.Elements().ToList();
            var nameCons = children.Where(e => LocalName(e) == "NameCon").ToList();
            var jCon = nameCons.FirstOrDefault(e =>
            {
                var uid = GetUid(e);
                return uid.HasValue && junctions.Contains(uid.Value);
            });
            if (jCon == null) continue;
            var juOpt = GetUid(jCon);
            if (!juOpt.HasValue) continue;
            var ju = juOpt.Value;
            var jPin = (Attr(jCon, "Name") ?? "").ToLowerInvariant();
            var other = nameCons.FirstOrDefault(e =>
            {
                var uid = GetUid(e);
                return uid.HasValue && uid.Value != ju;
            });
            if (other == null) continue;
            var ouOpt = GetUid(other);
            if (!ouOpt.HasValue) continue;
            var ou = ouOpt.Value;
            if (!partInfo.ContainsKey(ou)) continue;
            if (jPin.StartsWith("in"))
            {
                if (!junctionInputs.ContainsKey(ju)) junctionInputs[ju] = new List<int>();
                junctionInputs[ju].Add(ou);
            }
            else if (jPin == "out")
            {
                junctionOutput[ju] = ou;
            }
        }

        // 5) 构建压缩图：去掉 O/A/ON 节点，把输入直接连到输出
        var compOut = new Dictionary<int, List<int>>();
        var compIn = new Dictionary<int, List<int>>();
        var junctionEdges = new List<(int input, int output, int junction)>();

        foreach (var kv in outAdj)
        {
            var n = kv.Key;
            if (junctions.Contains(n)) continue;
            foreach (var o in kv.Value)
            {
                if (junctions.Contains(o)) continue;
                GetOrAdd(compOut, n).Add(o);
                GetOrAdd(compIn, o).Add(n);
            }
        }

        foreach (var j in junctions)
        {
            if (!junctionInputs.ContainsKey(j) || !junctionOutput.ContainsKey(j)) continue;
            var output = junctionOutput[j];
            if (!partInfo.ContainsKey(output)) continue;
            foreach (var input in junctionInputs[j])
            {
                if (!partInfo.ContainsKey(input)) continue;
                if (!GetOrAdd(compOut, input).Contains(output))
                    GetOrAdd(compOut, input).Add(output);
                if (!GetOrAdd(compIn, output).Contains(input))
                    GetOrAdd(compIn, output).Add(input);
                junctionEdges.Add((input, output, j));
            }
        }

        // 6) 处理母线：如果母线连着 O 节点，要透传到其输入端
        var railInput = new HashSet<int>();
        foreach (var w in railWires)
        {
            var children = w.Elements().ToList();
            var nameCons = children.Where(e => LocalName(e) == "NameCon").ToList();
            foreach (var nc in nameCons)
            {
                var uid = GetUid(nc);
                if (!uid.HasValue) continue;
                if (junctions.Contains(uid.Value))
                {
                    if (junctionInputs.ContainsKey(uid.Value))
                        foreach (var t in junctionInputs[uid.Value])
                            railInput.Add(t);
                }
                else if (partInfo.ContainsKey(uid.Value))
                {
                    railInput.Add(uid.Value);
                }
            }
        }

        // 7) 在压缩图上拓扑排序分层布局
        var sources = partInfo.Keys
            .Where(k => !junctions.Contains(k))
            .Where(k => !compIn.ContainsKey(k) || railInput.Contains(k))
            .ToList();
        if (sources.Count == 0 && partInfo.Count > 0)
            sources = partInfo.Keys.Where(k => !junctions.Contains(k)).Take(1).ToList();

        var col = new Dictionary<int, int>();
        var q = new Queue<int>();
        foreach (var s in sources)
            if (!col.ContainsKey(s)) { col[s] = 0; q.Enqueue(s); }
        while (q.Count > 0)
        {
            var n = q.Dequeue();
            var c = col[n];
            foreach (var o in GetOrAdd(compOut, n))
                if (!col.ContainsKey(o)) { col[o] = c + 1; q.Enqueue(o); }
        }
        foreach (var k in partInfo.Keys)
            if (!junctions.Contains(k) && !col.ContainsKey(k)) col[k] = 1;

        var byCol = partInfo.Keys
            .Where(k => !junctions.Contains(k))
            .GroupBy(k => col[k])
            .OrderBy(g => g.Key)
            .ToList();
        var maxCol = byCol.Count == 0 ? 0 : byCol.Max(g => g.Key);
        var pos = new Dictionary<int, (double x, double y)>();
        int rowCount = 0;

        foreach (var g in byCol)
        {
            int row = 0;
            foreach (var k in g)
            {
                double x = LeftRailX + 24 + col[k] * ColWidth + ColWidth / 2.0;
                double y = 24 + row * RowHeight + RowHeight / 2.0;
                pos[k] = (x, y);
                row++;
            }
            rowCount = Math.Max(rowCount, row);
        }

        // 8) 画布
        double canvasW = LeftRailX + 24 + (maxCol + 1) * ColWidth + RailRightMargin;
        double canvasH = 24 + Math.Max(1, rowCount) * RowHeight + 24;

        var canvas = new Canvas
        {
            Width = canvasW,
            Height = canvasH,
            Background = BgB,
        };

        // 9) 左母线（黑色粗线）
        canvas.Children.Add(new Line
        {
            X1 = LeftRailX, Y1 = 20,
            X2 = LeftRailX, Y2 = canvasH - 20,
            Stroke = RailB, StrokeThickness = 3,
        });

        // 10) 从母线到第一列元素的连线
        foreach (var s in railInput)
        {
            if (!pos.ContainsKey(s)) continue;
            DrawHorizontalWire(canvas, LeftRailX, pos[s].x - GetPartHalfW(partInfo[s]), pos[s].y);
        }

        // 11) 列内/跨列连线（压缩图）：O 节点的支线用 L 型线汇入主线
        var drawnEdges = new HashSet<(int a, int b)>();
        foreach (var kv in compOut)
        {
            var a = kv.Key;
            if (!pos.ContainsKey(a)) continue;
            foreach (var b in kv.Value)
            {
                if (!pos.ContainsKey(b)) continue;
                if (drawnEdges.Contains((a, b))) continue;
                drawnEdges.Add((a, b));

                double ax = pos[a].x + GetPartHalfW(partInfo[a]);
                double bx = pos[b].x - GetPartHalfW(partInfo[b]);
                bool isJunctionEdge = junctionEdges.Any(e => e.input == a && e.output == b);

                if (Math.Abs(pos[a].y - pos[b].y) < 0.5)
                {
                    DrawHorizontalWire(canvas, ax, bx, pos[a].y);
                }
                else if (isJunctionEdge)
                {
                    // 支线汇入主线：先横向到汇合点，再纵向到主线
                    double mergeX = (ax + bx) / 2;
                    DrawLShapedWire(canvas, ax, pos[a].y, mergeX, pos[a].y, mergeX, pos[b].y, mergeX, pos[b].y);
                }
                else
                {
                    double midX = (ax + bx) / 2;
                    DrawLShapedWire(canvas, ax, pos[a].y, midX, pos[a].y, midX, pos[b].y, bx, pos[b].y);
                }
            }
        }

        // 12) 右母线 + 最后一列连接到右母线
        var lastCol = partInfo.Keys
            .Where(k => !junctions.Contains(k))
            .Select(k => col[k])
            .DefaultIfEmpty(0)
            .Max();
        var lastColParts = pos.Where(kv => col[kv.Key] == lastCol).ToList();

        double rightRailX = LeftRailX + 24 + (maxCol + 1) * ColWidth + ContactW / 2;
        if (lastColParts.Any(kv => partInfo.TryGetValue(kv.Key, out var pi) && pi.IsCoil))
            rightRailX = LeftRailX + 24 + (maxCol + 1) * ColWidth + CoilW;
        rightRailX = Math.Max(rightRailX, canvasW - 30);

        canvasW = Math.Max(canvasW, rightRailX + 12);
        canvas.Width = canvasW;

        canvas.Children.Add(new Line
        {
            X1 = rightRailX, Y1 = 20,
            X2 = rightRailX, Y2 = canvasH - 20,
            Stroke = RailB, StrokeThickness = 3,
        });

        foreach (var kv in lastColParts)
        {
            var (px, py) = kv.Value;
            var info = partInfo[kv.Key];
            double fromX = px + GetPartHalfW(info);
            DrawHorizontalWire(canvas, fromX, rightRailX, py);
        }

        // 13) 绘制符号（不画 O/A/ON 等逻辑节点）
        foreach (var kv in partInfo)
        {
            var info = kv.Value;
            if (info.IsJunction) continue;
            if (!pos.ContainsKey(info.Uid)) continue;
            var (x, y) = pos[info.Uid];
            DrawSymbol(canvas, info, x, y);
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = BgB,
        };
        scroller.PreviewMouseWheel += (s, e) =>
        {
            // 把滚轮事件冒泡给父级 ScrollViewer，避免内层吃掉滚动
            if (e.Handled) return;
            e.Handled = true;
            var args = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = s,
            };
            var parent = VisualTreeHelper.GetParent((DependencyObject)s!) as UIElement;
            parent?.RaiseEvent(args);
        };
        scroller.Content = canvas;
        return scroller;
    }

    // ──────────────────────────────────────────────
    //  连线绘制
    // ──────────────────────────────────────────────

    private static void DrawHorizontalWire(Canvas canvas, double x1, double x2, double y)
    {
        canvas.Children.Add(new Line
        {
            X1 = x1, Y1 = y, X2 = x2, Y2 = y,
            Stroke = WireB, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
        });
    }

    private static void DrawLShapedWire(Canvas canvas,
        double x1, double y1, double x2, double y2,
        double x3, double y3, double x4, double y4)
    {
        var poly = new Polyline
        {
            Stroke = WireB,
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
            StrokeLineJoin = PenLineJoin.Miter,
        };
        poly.Points.Add(new Point(x1, y1));
        poly.Points.Add(new Point(x2, y2));
        poly.Points.Add(new Point(x3, y3));
        poly.Points.Add(new Point(x4, y4));
        canvas.Children.Add(poly);
    }

    // ──────────────────────────────────────────────
    //  符号绘制
    // ──────────────────────────────────────────────

    private static void DrawSymbol(Canvas canvas, PartInfo info, double cx, double cy)
    {
        var type = info.Type.ToLowerInvariant();
        if (type.Contains("contact"))
            DrawContact(canvas, cx, cy, type, info);
        else if (type.Contains("coil"))
            DrawCoil(canvas, cx, cy, info);
        else
            DrawBox(canvas, cx, cy, info);
    }

    private static void DrawContact(Canvas canvas, double cx, double cy, string type, PartInfo info)
    {
        bool nc = info.IsNegated || type.Contains("negated") || type.Contains("closed") || type == "nc";
        double halfW = ContactW / 2;
        double halfH = ContactH / 2;

        // 左竖线
        canvas.Children.Add(new Line
        {
            X1 = cx - halfW, Y1 = cy - halfH,
            X2 = cx - halfW, Y2 = cy + halfH,
            Stroke = SymbolB, StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
        });

        // 右竖线
        canvas.Children.Add(new Line
        {
            X1 = cx + halfW, Y1 = cy - halfH,
            X2 = cx + halfW, Y2 = cy + halfH,
            Stroke = SymbolB, StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Flat,
            StrokeEndLineCap = PenLineCap.Flat,
        });

        // 常闭触点：黑色斜杠 /（左竖线底部 → 右竖线顶部）
        if (nc)
        {
            canvas.Children.Add(new Line
            {
                X1 = cx - halfW, Y1 = cy + halfH,
                X2 = cx + halfW, Y2 = cy - halfH,
                Stroke = SymbolB, StrokeThickness = 1.5,
            });
        }

        // 标签：地址在上方，Tag 在下方
        DrawLabels(canvas, info, cx, cy - halfH - LabelGap, cy + halfH + LabelGap);
    }

    private static void DrawCoil(Canvas canvas, double cx, double cy, PartInfo info)
    {
        double hw = CoilW;
        double hh = CoilH;

        // 左弧 (
        var leftArc = new PathFigure { StartPoint = new Point(cx - hw, cy - hh) };
        leftArc.Segments.Add(new ArcSegment(
            new Point(cx - hw, cy + hh),
            new Size(hw * 0.5, hh),
            0, false, SweepDirection.Counterclockwise, true));

        // 右弧 )
        var rightArc = new PathFigure { StartPoint = new Point(cx + hw, cy - hh) };
        rightArc.Segments.Add(new ArcSegment(
            new Point(cx + hw, cy + hh),
            new Size(hw * 0.5, hh),
            0, false, SweepDirection.Clockwise, true));

        var geo = new PathGeometry();
        geo.Figures.Add(leftArc);
        geo.Figures.Add(rightArc);

        canvas.Children.Add(new Path
        {
            Data = geo,
            Stroke = SymbolB,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
        });

        DrawLabels(canvas, info, cx, cy - hh - LabelGap - 2, cy + hh + LabelGap + 2);
    }

    private static void DrawBox(Canvas canvas, double cx, double cy, PartInfo info)
    {
        double bw = BoxW;
        double bh = BoxH;

        var box = new Border
        {
            Width = bw,
            Height = bh,
            BorderBrush = SymbolB,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(2),
            Background = Brushes.White,
        };

        var label = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(info.DisplayName) ? info.Type : info.DisplayName,
            FontSize = 10,
            FontWeight = FontWeights.Normal,
            Foreground = SymbolB,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei"),
        };
        box.Child = label;

        Canvas.SetLeft(box, cx - bw / 2);
        Canvas.SetTop(box, cy - bh / 2);
        canvas.Children.Add(box);
    }

    // ──────────────────────────────────────────────
    //  标签绘制（地址 + Tag）
    // ──────────────────────────────────────────────

    private static void DrawLabels(Canvas canvas, PartInfo info, double cx, double topY, double bottomY)
    {
        // 地址（上方）
        if (!string.IsNullOrWhiteSpace(info.Address))
        {
            var tb = new TextBlock
            {
                Text = info.Address,
                FontSize = 10,
                Foreground = AddressB,
                FontFamily = new FontFamily("Consolas, Segoe UI, Microsoft YaHei"),
                TextAlignment = TextAlignment.Center,
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(tb, cx - tb.DesiredSize.Width / 2);
            Canvas.SetTop(tb, topY - tb.DesiredSize.Height);
            canvas.Children.Add(tb);
        }

        // Tag（下方）
        if (!string.IsNullOrWhiteSpace(info.TagName))
        {
            var tb = new TextBlock
            {
                Text = "\"" + info.TagName + "\"",
                FontSize = 10,
                Foreground = TagB,
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei"),
                TextAlignment = TextAlignment.Center,
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(tb, cx - tb.DesiredSize.Width / 2);
            Canvas.SetTop(tb, bottomY);
            canvas.Children.Add(tb);
        }
    }

    // ──────────────────────────────────────────────
    //  辅助
    // ──────────────────────────────────────────────

    private static List<int> GetOrAdd(Dictionary<int, List<int>> d, int k)
    {
        if (!d.TryGetValue(k, out var v)) { v = new List<int>(); d[k] = v; }
        return v;
    }

    private static int? GetUid(XElement e)
    {
        var u = Attr(e, "UId");
        return u != null && int.TryParse(u, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static bool IsJunctionPart(string type)
    {
        var t = type.ToLowerInvariant();
        return t == "o" || t == "a" || t == "on" || t == "and" || t == "or";
    }

    private static string? FormatAddress(XElement addr)
    {
        var area = Attr(addr, "Area") ?? "";
        if (int.TryParse(Attr(addr, "Byte"), out var byteAddr) &&
            int.TryParse(Attr(addr, "Bit"), out var bitAddr))
            return $"%{area}{byteAddr}.{bitAddr}";
        if (int.TryParse(Attr(addr, "Byte"), out byteAddr))
            return $"%{area}{byteAddr}";
        return null;
    }

    static double GetPartHalfW(PartInfo info)
    {
        if (info.IsJunction) return 0;
        var t = info.Type.ToLowerInvariant();
        if (t.Contains("contact")) return ContactW / 2;
        if (t.Contains("coil")) return CoilW;
        return BoxW / 2;
    }

    private static string? Attr(XElement e, string localName)
        => e.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    private static string LocalName(XElement e) => e.Name.LocalName;

    private sealed class PartInfo
    {
        public int Uid;
        public string Type;
        public string? Address;
        public string? TagName;
        public string? DisplayName;
        public bool IsNegated;

        public bool IsCoil => Type.ToLowerInvariant().Contains("coil");
        public bool IsJunction => IsJunctionPart(Type);

        public PartInfo(int uid, string type, string? address, string? tagName, bool negated = false)
        {
            Uid = uid; Type = type; Address = address; TagName = tagName; IsNegated = negated;
            DisplayName = !string.IsNullOrWhiteSpace(tagName) ? tagName : address;
        }

        public void BindAccess(AccessInfo access)
        {
            if (!string.IsNullOrWhiteSpace(access.Address)) Address = access.Address;
            if (!string.IsNullOrWhiteSpace(access.TagName)) TagName = access.TagName;
            DisplayName = !string.IsNullOrWhiteSpace(TagName) ? TagName : Address;
        }
    }

    private sealed class AccessInfo
    {
        public int Uid;
        public string? Address;
        public string? TagName;
        public AccessInfo(int uid, string? address, string? tagName)
        { Uid = uid; Address = address; TagName = tagName; }
    }
}
