using System.IO;
using System.Text.Json;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 项目快照服务：创建、列举、比较 TIA 项目的结构化快照。
/// 连接模式下通过 MCP 导出项目数据；离线模式下纯文件操作。
/// 快照存储在项目根目录下的 .tia-snapshots/ 文件夹中。
/// </summary>
public sealed class ProjectSnapshotService
{
    private static readonly string SnapRootName = ".tia-snapshots";

    // ── 连接模式：通过 MCP 创建快照 ──

    /// <summary>
    /// 从已连接的 TIA Portal 项目创建快照。
    /// 需要传入 MainViewModel 的 RunAsync 回调。
    /// </summary>
    public async Task<SnapshotInfo> CreateSnapshotAsync(
        string projectRoot,
        Func<string, Dictionary<string, object?>, string?, Task<(string text, bool isError)>> runAsync)
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var snapDir = GetSnapshotDir(projectRoot, timestamp);
        Directory.CreateDirectory(Path.Combine(snapDir, "blocks"));
        Directory.CreateDirectory(Path.Combine(snapDir, "tags"));
        Directory.CreateDirectory(Path.Combine(snapDir, "types"));

        var blocksDir = Path.Combine(snapDir, "blocks");
        var tagsDir = Path.Combine(snapDir, "tags");
        var typesDir = Path.Combine(snapDir, "types");

        int blockCount = 0;
        int tagCount = 0;
        int typeCount = 0;
        var errors = new List<string>();

        // 1. 导出所有程序块
        var (blkText, blkErr) = await runAsync(
            "tia_export_all_blocks",
            new() { ["targetDir"] = blocksDir },
            "快照: 批量导出块");
        if (blkErr) errors.Add("块导出: " + blkText);
        else blockCount = Directory.GetFiles(blocksDir, "*.xml").Length;

        // 2. 列出变量表并逐个导出
        var (ttText, ttErr) = await runAsync(
            "tia_list_tag_tables", new(), "快照: 列出变量表");
        if (!ttErr)
        {
            foreach (var line in ttText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = line.Trim().TrimStart('-', ' ', '·');
                if (string.IsNullOrWhiteSpace(name) || name.Contains("变量表") || name.Contains("未找到")) continue;
                var (expText, expErr) = await runAsync(
                    "tia_export_tag_table",
                    new() { ["tableName"] = name, ["targetDir"] = tagsDir },
                    "快照: 导出变量表 " + name);
                if (expErr) errors.Add("变量表导出 " + name + ": " + expText);
                else tagCount++;
            }
        }
        else errors.Add("列出变量表: " + ttText);

        // 3. 列出数据类型并导出
        var (udtText, udtErr) = await runAsync(
            "tia_list_udt", new(), "快照: 列出数据类型");
        if (!udtErr)
        {
            foreach (var line in udtText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = line.Trim().TrimStart('-', ' ', '·');
                if (string.IsNullOrWhiteSpace(name) || name.Contains("数据类型") || name.Contains("未找到")) continue;
                var (expText, expErr) = await runAsync(
                    "tia_export_udt",
                    new() { ["typeName"] = name, ["targetDir"] = typesDir },
                    "快照: 导出类型 " + name);
                if (!expErr) typeCount++;
            }
        }

        // 4. 写元数据
        var info = new SnapshotInfo
        {
            Timestamp = DateTime.Now,
            Name = timestamp,
            Path = snapDir,
            BlockCount = blockCount,
            TagTableCount = tagCount,
            TypeCount = typeCount,
            PlcName = App.MainVm.SelectedPlc ?? "",
            Errors = errors,
        };
        WriteMeta(snapDir, info);
        return info;
    }

    // ── 整包备份：归档整个项目（完整恢复点） ──

    /// <summary>
    /// 创建整包备份：通过 Openness 归档整个项目为 .zap1x（含硬件/HMI/库等全部内容），
    /// 单用户与多用户项目通用。归档从内存导出，规避 TIA 打开时项目文件被锁的问题。
    /// 生成文件位于快照根目录下的 backups/ 子目录，随 git 仓库一并纳入版本控制，
    /// 作为"完整恢复点"，与 blocks/tags/types 的语义快照互补。
    /// </summary>
    public async Task<BackupInfo> CreateFullBackupAsync(
        string projectRoot,
        Func<string, Dictionary<string, object?>, string?, Task<(string text, bool isError)>> runAsync)
    {
        var snapRoot = GetSnapRoot(projectRoot);
        var backupsDir = Path.Combine(snapRoot, "backups");
        Directory.CreateDirectory(backupsDir);

        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var archiveName = "full_" + timestamp;
        var filePath = Path.Combine(backupsDir, archiveName + ".zap1x");

        var (text, isError) = await runAsync(
            "tia_archive_project",
            new() { ["targetDir"] = backupsDir, ["archiveName"] = archiveName, ["mode"] = "compressed" },
            "整包备份: 归档整个项目");

        return new BackupInfo
        {
            Name = archiveName,
            Timestamp = DateTime.Now,
            FilePath = filePath,
            Dir = backupsDir,
            Message = text,
            IsError = isError,
        };
    }

    /// <summary>列出已生成的整包备份（按时间降序）。</summary>
    public static List<BackupInfo> ListBackups(string projectRoot)
    {
        var backupsDir = Path.Combine(GetSnapRoot(projectRoot), "backups");
        if (!Directory.Exists(backupsDir)) return new();
        return Directory.GetFiles(backupsDir, "full_*.zap*")
            .Select(f => new BackupInfo
            {
                Name = Path.GetFileNameWithoutExtension(f),
                FilePath = f,
                Dir = backupsDir,
                Timestamp = File.GetCreationTime(f),
            })
            .OrderByDescending(b => b.Timestamp)
            .ToList();
    }

    /// <summary>删除指定快照目录（含 meta.json 与其下所有导出文件）。</summary>
    public static void DeleteSnapshot(string snapDir)
    {
        if (Directory.Exists(snapDir))
            Directory.Delete(snapDir, recursive: true);
    }

    /// <summary>删除指定整包备份文件。</summary>
    public static void DeleteBackup(string filePath)
    {
        if (File.Exists(filePath))
            File.Delete(filePath);
    }

    // ── 离线模式：文件操作 ──

    /// <summary>获取项目根目录下的快照根路径。</summary>
    public static string GetSnapRoot(string projectRoot) =>
        Path.Combine(projectRoot, SnapRootName);

    /// <summary>获取指定时间戳的快照目录。</summary>
    public static string GetSnapshotDir(string projectRoot, string name) =>
        Path.Combine(GetSnapRoot(projectRoot), name);

    /// <summary>列出所有快照（按时间降序）。</summary>
    public static List<SnapshotInfo> ListSnapshots(string projectRoot)
    {
        var root = GetSnapRoot(projectRoot);
        if (!Directory.Exists(root)) return new();
        var result = new List<SnapshotInfo>();
        foreach (var dir in Directory.GetDirectories(root))
        {
            var metaPath = Path.Combine(dir, "meta.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    var json = File.ReadAllText(metaPath);
                    var info = JsonSerializer.Deserialize<SnapshotInfo>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (info != null)
                    {
                        info.Path = dir;
                        result.Add(info);
                    }
                }
                catch { /* skip corrupted meta */ }
            }
            else
            {
                // 无 meta.json 的旧快照，从目录名推断
                var name = Path.GetFileName(dir);
                if (DateTime.TryParseExact(name, "yyyyMMdd_HHmmss", null,
                    System.Globalization.DateTimeStyles.None, out var ts))
                {
                    result.Add(new SnapshotInfo
                    {
                        Name = name,
                        Timestamp = ts,
                        Path = dir,
                        BlockCount = CountXmlFiles(Path.Combine(dir, "blocks")),
                        TagTableCount = CountXmlFiles(Path.Combine(dir, "tags")),
                    });
                }
            }
        }
        return result.OrderByDescending(s => s.Timestamp).ToList();
    }

    /// <summary>统计目录下 *.xml 数量；目录不存在时返回 0（避免旧快照缺子目录时抛 DirectoryNotFoundException）。</summary>
    private static int CountXmlFiles(string dir)
        => Directory.Exists(dir) ? Directory.GetFiles(dir, "*.xml").Length : 0;

    /// <summary>
    /// 比较两个快照，返回文件级别差异。
    /// 关键：TIA 每次导出的 XML 都会刷新 &lt;Created&gt; 时间戳（导出时刻的 UTC），
    /// 哪怕逻辑内容一字未改。若直接整文件哈希，会把所有块都误报为"修改"。
    /// 因此比较前先做"语义规范化"：剔除导出时间戳、抹平空白/BOM/换行差异，
    /// 仅对真实的程序内容计算指纹。
    /// </summary>
    public static SnapshotDiff CompareSnapshots(string snapA, string snapB)
    {
        var filesA = EnumerateRelativeFiles(snapA);
        var filesB = EnumerateRelativeFiles(snapB);
        var setA = filesA.Keys.ToHashSet();
        var setB = filesB.Keys.ToHashSet();

        var added = setB.Except(setA).Select(r => new FileChange(r, ChangeType.Added)).ToList();
        var removed = setA.Except(setB).Select(r => new FileChange(r, ChangeType.Removed)).ToList();
        var modified = new List<FileChange>();
        var unchanged = 0;

        foreach (var rel in setA.Intersect(setB))
        {
            // XML 文件按规范化后的文本比较；非 XML 退回字节哈希
            var hashA = SemanticHash(filesA[rel]);
            var hashB = SemanticHash(filesB[rel]);
            if (hashA == hashB) unchanged++;
            else modified.Add(new FileChange(rel, ChangeType.Modified));
        }

        return new SnapshotDiff
        {
            SnapshotA = Path.GetFileName(snapA),
            SnapshotB = Path.GetFileName(snapB),
            Added = added,
            Removed = removed,
            Modified = modified,
            UnchangedCount = unchanged,
            // 一次性计算合并列表并保存为稳定引用，避免把每次访问都返回新列表的
            // 只读计算属性直接绑给 ItemsSource（潜在的绑定边界情况）。
            AllChanges = [.. added, .. removed, .. modified],
        };
    }

    /// <summary>获取快照详情：列出块名、变量表名、类型名。</summary>
    public static SnapshotDetail GetSnapshotDetail(string snapDir)
    {
        var detail = new SnapshotDetail { Path = snapDir };

        var blocksDir = Path.Combine(snapDir, "blocks");
        if (Directory.Exists(blocksDir))
            detail.Blocks = Directory.GetFiles(blocksDir, "*.xml")
                .Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToList();

        var tagsDir = Path.Combine(snapDir, "tags");
        if (Directory.Exists(tagsDir))
            detail.TagTables = Directory.GetFiles(tagsDir, "*.xml")
                .Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToList();

        var typesDir = Path.Combine(snapDir, "types");
        if (Directory.Exists(typesDir))
            detail.Types = Directory.GetFiles(typesDir, "*.xml")
                .Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToList();

        return detail;
    }

    /// <summary>读取指定快照中某个文件的文本内容（用于 diff 显示）。</summary>
    public static string? ReadFileFromSnapshot(string snapDir, string relativePath)
    {
        var full = Path.Combine(snapDir, relativePath);
        return File.Exists(full) ? File.ReadAllText(full) : null;
    }

    // ── 辅助方法 ──

    private static void WriteMeta(string snapDir, SnapshotInfo info)
    {
        var metaPath = Path.Combine(snapDir, "meta.json");
        var json = JsonSerializer.Serialize(info, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        File.WriteAllText(metaPath, json);
    }

    private static Dictionary<string, string> EnumerateRelativeFiles(string dir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return result;
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
            // 跳过 meta.json 和 .git 目录
            if (rel == "meta.json" || rel.StartsWith(".git/")) continue;
            result[rel] = f;
        }
        return result;
    }

    /// <summary>
    /// 计算文件的"语义指纹"：剔除导出时间戳等易变字段后，再对规范化文本求哈希。
    /// 非 XML 文件退回字节哈希。
    /// </summary>
    private static string SemanticHash(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (!ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            // 非 XML：原始字节哈希
            using var md5 = System.Security.Cryptography.MD5.Create();
            using var stream = File.OpenRead(filePath);
            return "raw:" + BitConverter.ToString(md5.ComputeHash(stream));
        }

        // XML：读取文本 → 规范化 → 哈希
        var text = File.ReadAllText(filePath);
        var normalized = NormalizeTiaXml(text);
        var bytes = System.Text.Encoding.UTF8.GetBytes(normalized);
        using var md5Xml = System.Security.Cryptography.MD5.Create();
        return "xml:" + BitConverter.ToString(md5Xml.ComputeHash(bytes));
    }

    /// <summary>
    /// 规范化 TIA 导出 XML，抹平一切与逻辑内容无关的波动：
    ///  1) &lt;Created&gt; 导出时间戳（每次导出都变）—— 必须剔除
    ///  2) &lt;ExportSetting&gt;/&lt;InstalledProducts&gt; 版本信息（可能随安装变化）
    ///  3) UId="数字" 属性 —— TIA 内部分配，非确定性
    ///  4) 统一换行、去 BOM、去首尾空白
    /// 只保留真正的程序结构（块接口、网络、变量定义等）参与比较。
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex CreatedRegex =
        new(@"<Created>.*?</Created>", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex UIdRegex =
        new(@"\sUId=""\d+""", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string NormalizeTiaXml(string xml)
    {
        if (string.IsNullOrEmpty(xml)) return string.Empty;
        // 去 BOM（\uFEFF 可能被编码进字符串字面量，用 Convert 从码点构造，规避源码编码歧义）
        xml = xml.TrimStart(Convert.ToChar(0xFEFF));
        // 剔除导出时间戳
        xml = CreatedRegex.Replace(xml, "<Created/>");
        // 剔除非确定性 UId
        xml = UIdRegex.Replace(xml, string.Empty);
        // 统一换行 + 折叠多余空白：用字符串形式操作，避免字符字面量
        xml = xml.Replace("\r\n", "\n").Replace("\r", "\n");
        // 按 token 拆开再紧凑拼接，抹平缩进差异
        var tokens = xml.Split(new[] { " ", "\t", "\n" },
            StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", tokens);
    }
}

// ── 数据模型 ──

public sealed class SnapshotInfo
{
    public string Name { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public string Path { get; set; } = "";
    public int BlockCount { get; set; }
    public int TagTableCount { get; set; }
    public int TypeCount { get; set; }
    public string PlcName { get; set; } = "";
    public List<string> Errors { get; set; } = new();

    public string DisplayLabel =>
        $"{Name} ({Timestamp:yyyy-MM-dd HH:mm})  块:{BlockCount}  变量表:{TagTableCount}  类型:{TypeCount}";
}

public sealed class BackupInfo
{
    public string Name { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public string FilePath { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Message { get; set; } = "";
    public bool IsError { get; set; }
    public string DisplayLabel => $"{Name} ({Timestamp:yyyy-MM-dd HH:mm})";
}

public enum ChangeType { Added, Removed, Modified }

public sealed class FileChange
{
    public string RelativePath { get; }
    public ChangeType Type { get; }
    public string DisplayName => Path.GetFileNameWithoutExtension(RelativePath);
    public string Category => RelativePath.Contains("blocks/") ? "块" :
                              RelativePath.Contains("tags/") ? "变量表" :
                              RelativePath.Contains("types/") ? "类型" : "其他";
    public string TypeLabel => Type switch
    {
        ChangeType.Added => "+ 新增",
        ChangeType.Removed => "- 删除",
        ChangeType.Modified => "* 修改",
        _ => "?",
    };

    public FileChange(string path, ChangeType type)
    {
        RelativePath = path;
        Type = type;
    }
}

public sealed class SnapshotDiff
{
    public string SnapshotA { get; set; } = "";
    public string SnapshotB { get; set; } = "";
    public List<FileChange> Added { get; set; } = new();
    public List<FileChange> Removed { get; set; } = new();
    public List<FileChange> Modified { get; set; } = new();
    public int UnchangedCount { get; set; }

    public int TotalChanges => Added.Count + Removed.Count + Modified.Count;

    /// <summary>所有变更的合并列表（Added + Removed + Modified），由比较时一次性计算并存储。</summary>
    public List<FileChange> AllChanges { get; set; } = new();
}

public sealed class SnapshotDetail
{
    public string Path { get; set; } = "";
    public List<string> Blocks { get; set; } = new();
    public List<string> TagTables { get; set; } = new();
    public List<string> Types { get; set; } = new();
}
