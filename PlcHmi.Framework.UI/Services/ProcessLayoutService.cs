using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using PlcHmi.Framework.UI.Models;

namespace PlcHmi.Framework.UI.Services;

/// <summary>
/// 工艺流程图布局持久化服务（扩展版）。
/// 保存设备坐标/名称、自定义管道、画布背景色。
/// 路径：%LOCALAPPDATA%\PostFermentation\process-layout.json
/// </summary>
public static class ProcessLayoutService
{
    private const string AppFolderName = "PostFermentation";
    private const string LayoutFileName = "process-layout.json";

    /// <summary>
    /// 最近一次保存失败的错误信息（null 表示无错误或保存成功）。
    /// 上层 UI 可读取此字段向用户展示具体原因。
    /// </summary>
    public static string? LastError { get; private set; }

    /// <summary>
    /// 布局目录。
    /// 优先检查可执行文件旁是否存在 process-layout.json（Portable / 绿色版模式），
    /// 存在则使用该目录；否则回退到 %LOCALAPPDATA%\PostFermentation。
    /// </summary>
    private static readonly string LayoutDir = ResolveLayoutDir();

    private static readonly string LayoutFile = Path.Combine(LayoutDir, LayoutFileName);

    private static string ResolveLayoutDir()
    {
        // Portable 模式：可执行文件旁边有布局文件 → 直接使用该目录
        var exeDir = AppContext.BaseDirectory;
        var portableFile = Path.Combine(exeDir, LayoutFileName);
        if (File.Exists(portableFile))
            return exeDir;

        // 标准模式：%LOCALAPPDATA%\PostFermentation
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName);
    }

    // ===== 旧版兼容（仅节点坐标）=====

    public static bool Save(IReadOnlyList<ProcessNodeItem> nodes)
        => SaveFullLayout(nodes, null, "#F3F3F3");

    // ===== 新版：完整布局 =====

    public static bool SaveFullLayout(
        IReadOnlyList<ProcessNodeItem> nodes,
        IReadOnlyList<ProcessPipeItem>? pipes,
        string background)
    {
        try
        {
            Directory.CreateDirectory(LayoutDir);

            var nodesDict = new Dictionary<string, object>();
            foreach (var node in nodes)
            {
                nodesDict[node.DeviceKey] = new
                {
                    x = node.CanvasX,
                    y = node.CanvasY,
                    w = node.Width,
                    h = node.Height,
                    name = node.DisplayName,
                    color = node.CategoryColor ?? "",
                    nodeType = node.NodeType ?? "",
                    metrics = node.Metrics.Select(m => new { label = m.Label, varName = m.Var?.Name ?? "" }).ToList()
                };
            }

            // 保存全部管道（含预定义和自定义）；JSON 数组保持顺序，无需显式 index
            var allPipes = new List<object>();
            if (pipes is not null)
            {
                foreach (var p in pipes)
                {
                    // 序列化拐点为 [ [x1,y1], [x2,y2], ... ]
                    var wpArray = p.Waypoints.Count > 0
                        ? p.Waypoints.Select(w => new[] { w.X, w.Y }).ToList<object>()
                        : new List<object>();

                    allPipes.Add(new
                    {
                        fromKey = p.FromKey,
                        toKey = p.ToKey,
                        startX = p.StartX,
                        startY = p.StartY,
                        endX = p.EndX,
                        endY = p.EndY,
                        label = p.Label,
                        material = p.Material.ToString(),
                        isDashed = p.IsDashed,
                        showArrow = p.ShowArrow,
                        showArrowAtStart = p.ShowArrowAtStart,
                        waypoints = wpArray
                    });
                }
            }

            var data = new
            {
                version = 2,
                background,
                nodes = nodesDict,
                pipes = allPipes
            };

            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            if (File.Exists(LayoutFile))
            {
                var tmp = LayoutFile + ".tmp";
                File.WriteAllText(tmp, json);
                File.Replace(tmp, LayoutFile, destinationBackupFileName: null);
            }
            else
            {
                // 首次保存：文件不存在，直接写入
                File.WriteAllText(LayoutFile, json);
            }
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局保存失败（IO）: {ex}");
            LastError = ex.Message;
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局保存失败（权限）: {ex}");
            LastError = ex.Message;
            return false;
        }
        catch (System.Text.Json.JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局保存失败（序列化）: {ex}");
            LastError = ex.Message;
            return false;
        }
        return true;
    }

    public static FullLayoutData? LoadFullLayout()
    {
        try
        {
            if (!File.Exists(LayoutFile)) return null;

            var json = File.ReadAllText(LayoutFile);
            using var doc = JsonDocument.Parse(json);

            var result = new FullLayoutData
            {
                Background = doc.RootElement.TryGetProperty("background", out var bgEl)
                    ? bgEl.GetString() ?? "#F3F3F3"
                    : "#F3F3F3"
            };

            // 节点
            if (doc.RootElement.TryGetProperty("nodes", out var nodesEl))
            {
                foreach (var prop in nodesEl.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("x", out var xEl) &&
                        prop.Value.TryGetProperty("y", out var yEl))
                    {
                        var name = prop.Value.TryGetProperty("name", out var nameEl)
                            ? nameEl.GetString() : null;
                        double? w = prop.Value.TryGetProperty("w", out var wEl) ? wEl.GetDouble() : null;
                        double? h = prop.Value.TryGetProperty("h", out var hEl) ? hEl.GetDouble() : null;
                        var color = prop.Value.TryGetProperty("color", out var colorEl)
                            ? colorEl.GetString() ?? "" : "";
                        var nodeType = prop.Value.TryGetProperty("nodeType", out var ntEl)
                            ? ntEl.GetString() ?? "" : "";
                        var metrics = new List<MetricLayoutInfo>();
                        if (prop.Value.TryGetProperty("metrics", out var metricsEl) && metricsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var m in metricsEl.EnumerateArray())
                            {
                                metrics.Add(new MetricLayoutInfo
                                {
                                    Label = m.TryGetProperty("label", out var lblEl) ? lblEl.GetString() ?? "" : "",
                                    VarName = m.TryGetProperty("varName", out var vnEl) ? vnEl.GetString() ?? "" : "",
                                });
                            }
                        }
                        result.Nodes[prop.Name] = new NodeLayoutInfo(
                            xEl.GetDouble(), yEl.GetDouble(), name, w, h, color, nodeType, metrics);
                    }
                }
            }

            // 管道（全部）
            var pipesProp = doc.RootElement.TryGetProperty("pipes", out var pipesElV3)
                ? pipesElV3
                : (doc.RootElement.TryGetProperty("customPipes", out var pipesElV2) ? pipesElV2 : default);
            if (pipesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pipesProp.EnumerateArray())
                {
                    var materialStr = item.TryGetProperty("material", out var matEl)
                        ? matEl.GetString() : "Liquid";
                    var material = Enum.TryParse<PipeMaterial>(materialStr, ignoreCase: true, out var pm)
                        ? pm
                        : PipeMaterial.Liquid;

                    result.CustomPipes.Add(new PipeLayoutData
                    {
                        FromKey = item.TryGetProperty("fromKey", out var fkEl) && fkEl.ValueKind == JsonValueKind.String
                            ? fkEl.GetString() : null,
                        StartX = item.TryGetProperty("startX", out var sxEl) ? sxEl.GetDouble() : 0,
                        StartY = item.TryGetProperty("startY", out var syEl) ? syEl.GetDouble() : 0,
                        ToKey = item.TryGetProperty("toKey", out var tkEl) && tkEl.ValueKind == JsonValueKind.String
                            ? tkEl.GetString() : null,
                        EndX = item.TryGetProperty("endX", out var exEl) ? exEl.GetDouble() : 0,
                        EndY = item.TryGetProperty("endY", out var eyEl) ? eyEl.GetDouble() : 0,
                        Label = item.TryGetProperty("label", out var lblEl)
                            ? lblEl.GetString() ?? "" : "",
                        Material = material,
                        IsDashed = item.TryGetProperty("isDashed", out var dashEl) && dashEl.GetBoolean(),
                        ShowArrow = item.TryGetProperty("showArrow", out var arrowEl) && arrowEl.GetBoolean(),
                        ShowArrowAtStart = item.TryGetProperty("showArrowAtStart", out var arrowStartEl) && arrowStartEl.GetBoolean(),
                        Waypoints = WaypointLoader.Load(item)
                    });
                }
            }

            return result;
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局文件 JSON 解析失败: {ex}");
            return null;
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局文件读取失败: {ex}");
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            System.Diagnostics.Debug.WriteLine($"布局文件访问被拒绝: {ex}");
            return null;
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(LayoutFile)) File.Delete(LayoutFile);
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = $"清空布局文件失败: {ex.Message}";
            Trace.TraceError($"[ProcessLayoutService] Clear 失败: {ex}");
        }
    }

    /// <summary>读取当前布局文件的 JSON 内容（用于 TCP 推送给客户端）。</summary>
    public static string GetLayoutJson()
    {
        try
        {
            if (!File.Exists(LayoutFile)) return "{}";
            return File.ReadAllText(LayoutFile);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"[ProcessLayoutService] GetLayoutJson 失败: {ex}");
            return "{}";
        }
    }

    /// <summary>把布局 JSON 写入本地文件（客户端收到推送后调用）。</summary>
    public static void WriteLayoutJson(string json)
    {
        Directory.CreateDirectory(LayoutDir);
        // 写入前先校验 JSON 合法，防止畸形/损坏 JSON（TCP 推送的客户端输入不可完全信任）覆盖本地布局
        try { using var _ = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new FormatException("收到的布局 JSON 不合法：" + ex.Message, ex); }
        // 写入前先备份，防止畸形/损坏 JSON 覆盖导致本地布局丢失（TCP 推送的客户端输入不可完全信任）
        if (File.Exists(LayoutFile))
            File.Copy(LayoutFile, LayoutFile + ".bak", overwrite: true);
        File.WriteAllText(LayoutFile, json);
    }

    // ===== 导出/导入（跨机器拷贝） =====

    /// <summary>
    /// 导出当前本地布局到指定文件路径。
    /// 导出的文件可拷给另一台机器的客户端/服务器导入，实现布局统一。
    /// </summary>
    public static void ExportToFile(string targetPath)
    {
        // 先确保本地布局是最新的（读取已有文件即可）
        if (!File.Exists(LayoutFile))
            throw new FileNotFoundException("当前没有已保存的布局，请先在编辑模式下「保存布局」再导出。");

        File.Copy(LayoutFile, targetPath, overwrite: true);
    }

    /// <summary>
    /// 从指定文件路径导入布局，覆盖当前本地布局文件。
    /// 导入后需调用 ViewModel.Reload() 刷新页面。
    /// </summary>
    public static void ImportFromFile(string sourcePath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("导入文件不存在：" + sourcePath);

        // 导入前校验 JSON 结构合法，避免损坏/错误文件直接覆盖当前布局
        try { using var _ = JsonDocument.Parse(File.ReadAllText(sourcePath)); }
        catch (JsonException ex) { throw new FormatException("导入文件不是合法的 JSON 布局文件：" + ex.Message, ex); }

        Directory.CreateDirectory(LayoutDir);
        File.Copy(sourcePath, LayoutFile, overwrite: true);
    }
}

public sealed class FullLayoutData
{
    public string Background { get; set; } = "#F3F3F3";
    public Dictionary<string, NodeLayoutInfo> Nodes { get; set; } = new();
    public List<PipeLayoutData> CustomPipes { get; set; } = new();
}

public sealed record NodeLayoutInfo(
    double X,
    double Y,
    string? Name,
    double? W = null,
    double? H = null,
    string Color = "",
    string NodeType = "",
    List<MetricLayoutInfo>? Metrics = null);

public sealed class MetricLayoutInfo
{
    public string Label { get; set; } = "";
    public string VarName { get; set; } = "";
}

public sealed class PipeLayoutData
{
    public string? FromKey { get; set; }
    public double StartX { get; set; }
    public double StartY { get; set; }
    public string? ToKey { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public string Label { get; set; } = "";
    public PipeMaterial Material { get; set; } = PipeMaterial.Liquid;
    public bool IsDashed { get; set; }
    public bool ShowArrow { get; set; }
    public bool ShowArrowAtStart { get; set; }

    /// <summary>折线拐点列表 [x, y]。</summary>
    public List<double[]> Waypoints { get; set; } = new();
}

/// <summary>
/// 辅助方法：从 JSON 元素中解析拐点数组。
/// 格式: "waypoints": [[x1,y1], [x2,y2], ...]
/// </summary>
internal static class WaypointLoader
{
    public static List<double[]> Load(JsonElement item)
    {
        var result = new List<double[]>();
        if (item.TryGetProperty("waypoints", out var wpEl) && wpEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var pt in wpEl.EnumerateArray())
            {
                if (pt.ValueKind == JsonValueKind.Array)
                {
                    var arr = pt.EnumerateArray().ToArray();
                    if (arr.Length >= 2)
                        result.Add(new[] { arr[0].GetDouble(), arr[1].GetDouble() });
                }
            }
        }
        return result;
    }
}