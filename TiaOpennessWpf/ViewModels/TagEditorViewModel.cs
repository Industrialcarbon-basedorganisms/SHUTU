using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using ClosedXML.Excel;
using Microsoft.Win32;
using TiaOpennessWpf.Services;
using TiaOpennessWpf.Views;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 变量表离线编辑器视图模型：导入 XML/CSV/Excel → 表格编辑 → 导出 XML/CSV/Excel → 写入 TIA。
/// 编辑全程离线；写入 TIA 需要 MCP 连接。
/// </summary>
public sealed class TagEditorViewModel : ViewModelBase
{
    private string _tableName = "";
    private string _statusText = "请导入 TIA Portal 导出的变量表 XML，或从 CSV/Excel 批量导入";
    private bool _hasData;
    private TagRow? _selectedRow;
    private string _findText = "";
    private string _replaceText = "";

    public TagEditorViewModel() : this(App.MainVm) { }

    public TagEditorViewModel(MainViewModel main)
    {
        _main = main;
        ImportCmd = new RelayCommand(Import);
        ImportCsvCmd = new RelayCommand(ImportCsv);
        ImportExcelCmd = new RelayCommand(ImportExcel);
        ExportCmd = new RelayCommand(Export, () => HasData);
        AddRowCmd = new RelayCommand(AddRow, () => HasData);
        DeleteRowCmd = new RelayCommand(DeleteRow, () => HasData && SelectedRow != null);
        ValidateCmd = new RelayCommand(Validate, () => HasData);
        FindReplaceCmd = new RelayCommand(FindReplace, () => HasData);
        ExcelExportCmd = new RelayCommand(ExportExcel, () => HasData);
        WriteToTiaCmd = new RelayCommand(WriteToTiaAsync, () => HasData);
    }

    private readonly MainViewModel _main;

    // ── 属性 ──

    public string TableName { get => _tableName; set => Set(ref _tableName, value); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public bool HasData
    {
        get => _hasData;
        set
        {
            if (!Set(ref _hasData, value)) return;
            // 以下命令的可用性均依赖 HasData，变化时必须同步刷新，否则按钮卡在灰态。
            ExportCmd.RaiseCanExecuteChanged();
            AddRowCmd.RaiseCanExecuteChanged();
            DeleteRowCmd.RaiseCanExecuteChanged();
            ValidateCmd.RaiseCanExecuteChanged();
            FindReplaceCmd.RaiseCanExecuteChanged();
            ExcelExportCmd.RaiseCanExecuteChanged();
            WriteToTiaCmd.RaiseCanExecuteChanged();
        }
    }
    public TagRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!Set(ref _selectedRow, value)) return;
            DeleteRowCmd.RaiseCanExecuteChanged();
        }
    }
    public string FindText { get => _findText; set => Set(ref _findText, value); }
    public string ReplaceText { get => _replaceText; set => Set(ref _replaceText, value); }

    public ObservableCollection<TagRow> Rows { get; } = new();

    // ── 命令 ──

    public RelayCommand ImportCmd { get; }
    public RelayCommand ImportCsvCmd { get; }
    public RelayCommand ImportExcelCmd { get; }
    public RelayCommand ExportCmd { get; }
    public RelayCommand AddRowCmd { get; }
    public RelayCommand DeleteRowCmd { get; }
    public RelayCommand ValidateCmd { get; }
    public RelayCommand FindReplaceCmd { get; }
    public RelayCommand ExcelExportCmd { get; }
    public RelayCommand WriteToTiaCmd { get; }

    // ── XML 导入（原有） ──

    private void Import()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择变量表 XML 文件",
            Filter = "TIA 变量表 XML|*.xml|所有文件|*.*",
            // 不设 InitialDirectory：.NET 10 的 OpenFileDialog 对 InitialDirectory 调用 Shell API 验证，
            // 中文路径或含 .. 的相对路径会触发 ArgumentException，直接用默认位置最安全。
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var data = TagTableXmlService.Import(dlg.FileName);
            Rows.Clear();
            foreach (var r in data.Rows) Rows.Add(r);
            TableName = data.TableName;
            HasData = true;
            StatusText = $"已导入变量表「{data.TableName}」: {data.Rows.Count} 个变量  |  来源: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            StatusText = "导入失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("导入失败:\n" + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
    }

    // ── CSV 批量导入 ──

    private void ImportCsv()
    {
        var dlg = new OpenFileDialog
        {
            Title = "从 CSV 导入变量",
            Filter = "CSV 文件|*.csv|所有文件|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var rows = CsvService.ReadCsv(dlg.FileName);
            if (rows.Count < 2)
            {
                StatusText = "CSV 文件为空或只有表头";
                return;
            }

            // 第一行是表头，用表头映射列索引
            var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
            int colName = FindCol(header, "名称", "name", "变量名", "tag");
            int colType = FindCol(header, "数据类型", "类型", "datatype", "type");
            int colAddr = FindCol(header, "地址", "address");
            int colComment = FindCol(header, "注释", "comment", "备注");
            int colDefault = FindCol(header, "初始值", "默认值", "default");

            if (colName < 0 || colType < 0)
            {
                StatusText = "CSV 表头缺少必需列（名称、数据类型）。检测到表头: " + string.Join(", ", header);
                _main.Notify.Warning("CSV 表头必须包含「名称」和「数据类型」列。\n\n检测到表头:\n" + string.Join(", ", header),
                    "导入失败");
                return;
            }

            int imported = 0;
            foreach (var row in rows.Skip(1))
            {
                if (row.Length == 0) continue;
                var name = colName < row.Length ? row[colName].Trim() : "";
                var type = colType < row.Length ? row[colType].Trim() : "";
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type)) continue;

                Rows.Add(new TagRow
                {
                    Name = name,
                    DataTypeName = type,
                    LogicalAddress = colAddr >= 0 && colAddr < row.Length ? row[colAddr].Trim() : "",
                    Comment = colComment >= 0 && colComment < row.Length ? row[colComment].Trim() : "",
                    DefaultValue = colDefault >= 0 && colDefault < row.Length ? row[colDefault].Trim() : "",
                });
                imported++;
            }

            if (string.IsNullOrWhiteSpace(TableName))
                TableName = Path.GetFileNameWithoutExtension(dlg.FileName);

            HasData = true;
            StatusText = $"CSV 导入完成: {imported} 个变量  |  来源: {Path.GetFileName(dlg.FileName)}";

            // 导入后预校验地址冲突
            var conflicts = TagTableXmlService.FindAddressConflicts(Rows.ToList());
            if (conflicts.Count > 0)
                _main.Notify.Warning($"导入完成（{imported} 个变量），但发现 {conflicts.Count} 处地址冲突:\n\n"
                    + string.Join("\n", conflicts.Take(10).Select(c => c.DisplayLabel)),
                    "地址冲突警告");
        }
        catch (Exception ex)
        {
            StatusText = "CSV 导入失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("CSV 导入失败:\n" + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
    }

    // ── Excel 批量导入 ──

    private void ImportExcel()
    {
        var dlg = new OpenFileDialog
        {
            Title = "从 Excel 导入变量",
            Filter = "Excel 文件|*.xlsx;*.xls",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            using var wb = new XLWorkbook(dlg.FileName);
            var ws = wb.Worksheets.First();
            var usedRows = ws.RowsUsed().ToList();
            if (usedRows.Count < 2)
            {
                StatusText = "Excel 文件为空或只有表头";
                return;
            }

            // 第一行是表头
            var headerRow = usedRows[0];
            var header = new List<string>();
            foreach (var cell in headerRow.CellsUsed())
                header.Add((cell.GetString() ?? "").Trim().ToLowerInvariant());

            int colName = FindCol(header, "名称", "name", "变量名", "tag");
            int colType = FindCol(header, "数据类型", "类型", "datatype", "type");
            int colAddr = FindCol(header, "地址", "address");
            int colComment = FindCol(header, "注释", "comment", "备注");
            int colDefault = FindCol(header, "初始值", "默认值", "default");

            if (colName < 0 || colType < 0)
            {
                StatusText = "Excel 表头缺少必需列（名称、数据类型）。检测到: " + string.Join(", ", header);
                _main.Notify.Warning("Excel 表头必须包含「名称」和「数据类型」列。\n\n检测到:\n" + string.Join(", ", header),
                    "导入失败");
                return;
            }

            int imported = 0;
            foreach (var row in usedRows.Skip(1))
            {
                var name = GetCellString(row.Cell(colName + 1));
                var type = GetCellString(row.Cell(colType + 1));
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type)) continue;

                Rows.Add(new TagRow
                {
                    Name = name.Trim(),
                    DataTypeName = type.Trim(),
                    LogicalAddress = colAddr >= 0 ? GetCellString(row.Cell(colAddr + 1)).Trim() : "",
                    Comment = colComment >= 0 ? GetCellString(row.Cell(colComment + 1)).Trim() : "",
                    DefaultValue = colDefault >= 0 ? GetCellString(row.Cell(colDefault + 1)).Trim() : "",
                });
                imported++;
            }

            if (string.IsNullOrWhiteSpace(TableName))
                TableName = Path.GetFileNameWithoutExtension(dlg.FileName);

            HasData = true;
            StatusText = $"Excel 导入完成: {imported} 个变量  |  来源: {Path.GetFileName(dlg.FileName)}";

            var conflicts = TagTableXmlService.FindAddressConflicts(Rows.ToList());
            if (conflicts.Count > 0)
                _main.Notify.Warning($"导入完成（{imported} 个变量），但发现 {conflicts.Count} 处地址冲突:\n\n"
                    + string.Join("\n", conflicts.Take(10).Select(c => c.DisplayLabel)),
                    "地址冲突警告");
        }
        catch (Exception ex)
        {
            StatusText = "Excel 导入失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("Excel 导入失败:\n" + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
    }

    /// <summary>写入 TIA：生成 XML → tia_import_tag_table 一次性批量导入。</summary>
    private async Task WriteToTiaAsync()
    {
        if (Rows.Count == 0) return;
        if (!_main.IsMcpRunning)
        {
            StatusText = "MCP 服务未启动 — 写入 TIA 需要连接。请先在右下角启动 MCP。";
            _main.Notify.Warning("写入 TIA 需要 MCP 连接。\n\n请先在右下角状态栏启动 MCP 服务。",
                "无法写入");
            return;
        }

        // 先校验地址冲突
        var conflicts = TagTableXmlService.FindAddressConflicts(Rows.ToList());
        if (conflicts.Count > 0)
        {
            var result = FluentMessageBox.Show(
                $"发现 {conflicts.Count} 处地址冲突，仍要继续写入吗？\n\n"
                + string.Join("\n", conflicts.Take(5).Select(c => c.DisplayLabel))
                + (conflicts.Count > 5 ? "\n..." : ""),
                "地址冲突确认", NotifySeverity.Warning, FluentMessageBox.Buttons.YesNo);
            if (result != MessageBoxResult.Yes) return;
        }

        StatusText = $"正在写入 TIA（{Rows.Count} 个变量）…";
        // 生成的临时 XML 仅用于 MCP 导入，导入完成后即删除，避免 %TEMP% 堆积。
        var tempDir = Path.Combine(Path.GetTempPath(), "TiaOpenness");
        // 文件名附加短 GUID，避免固定文件名在重复/并发写入或被外部占用时冲突。
        var tempXml = Path.Combine(tempDir, $"{TableName}_{System.Guid.NewGuid():N}.xml");
        try
        {
            // 1. 生成临时 XML
            Directory.CreateDirectory(tempDir);
            var data = new TagTableData { TableName = TableName, Rows = Rows.ToList() };
            TagTableXmlService.Export(data, tempXml);

            // 2. 先建变量表（如果不存在），再批量导入
            await _main.RunAsync("tia_create_tag_table",
                new() { ["tableName"] = TableName },
                "确保变量表存在: " + TableName);

            var (text, err) = await _main.RunAsync("tia_import_tag_table",
                new() { ["filePath"] = tempXml },
                $"批量写入 {Rows.Count} 个变量到 {TableName}");

            if (err)
                StatusText = "写入失败: " + text;
            else
                StatusText = $"✅ 写入成功: {Rows.Count} 个变量 → 变量表「{TableName}」";
        }
        catch (Exception ex)
        {
            StatusText = "写入异常: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("写入异常:\n" + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { /* 清理失败可忽略 */ }
        }
    }

    // ── 辅助方法 ──

    /// <summary>在表头列表中查找匹配的列索引（支持多个候选名）。</summary>
    private static int FindCol(List<string> header, params string[] candidates)
    {
        for (int i = 0; i < header.Count; i++)
        {
            foreach (var cand in candidates)
            {
                if (header[i].Equals(cand, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    /// <summary>ClosedXML 单元格安全读取字符串。</summary>
    private static string GetCellString(IXLCell cell)
    {
        try { return cell.IsEmpty() ? "" : cell.GetString(); }
        catch { return cell.Value.ToString() ?? ""; }
    }

    private void Export()
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出变量表 XML",
            Filter = "TIA 变量表 XML|*.xml",
            FileName = TableName + ".xml",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var data = new TagTableData { TableName = TableName, Rows = Rows.ToList() };
            TagTableXmlService.Export(data, dlg.FileName);
            StatusText = $"已导出: {dlg.FileName}  ({Rows.Count} 个变量)";
        }
        catch (Exception ex)
        {
            StatusText = "导出失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            FluentMessageBox.Show("导出失败:\n" + MainViewModel.FriendlyExceptionMessage(ex), severity: NotifySeverity.Error);
        }
    }

    private void AddRow()
    {
        var row = new TagRow { Name = "NewTag_" + (Rows.Count + 1), DataTypeName = "Bool", LogicalAddress = "%M0.0" };
        Rows.Add(row);
        SelectedRow = row;
        StatusText = $"已添加行 (当前 {Rows.Count} 行)";
    }

    private void DeleteRow()
    {
        if (SelectedRow == null) return;
        Rows.Remove(SelectedRow);
        StatusText = $"已删除行 (当前 {Rows.Count} 行)";
    }

    private void Validate()
    {
        var conflicts = TagTableXmlService.FindAddressConflicts(Rows.ToList());
        if (conflicts.Count == 0)
        {
            StatusText = "地址校验通过: 未发现冲突";
            _main.Notify.Success("地址校验通过，未发现重复地址。", "校验结果");
        }
        else
        {
            var msg = string.Join("\n", conflicts.Select(c => c.DisplayLabel));
            StatusText = $"发现 {conflicts.Count} 处地址冲突";
            _main.Notify.Warning("发现以下地址冲突:\n\n" + msg, "校验结果");
        }
    }

    private void FindReplace()
    {
        if (string.IsNullOrWhiteSpace(FindText))
        {
            StatusText = "请输入查找文本";
            return;
        }

        int count = 0;
        foreach (var row in Rows)
        {
            if (row.Name.Contains(FindText, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(ReplaceText))
                {
                    row.Name = row.Name.Replace(FindText, ReplaceText, StringComparison.OrdinalIgnoreCase);
                    count++;
                }
                else count++;
            }
            if (!string.IsNullOrEmpty(row.Comment) && row.Comment.Contains(FindText, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(ReplaceText))
                {
                    row.Comment = row.Comment.Replace(FindText, ReplaceText, StringComparison.OrdinalIgnoreCase);
                }
                count++;
            }
        }

        StatusText = string.IsNullOrEmpty(ReplaceText)
            ? $"查找「{FindText}」: 匹配 {count} 处"
            : $"替换「{FindText}」→「{ReplaceText}」: 替换 {count} 处";
    }

    /// <summary>
    /// 把「当前编辑中」的表格导出为交付格式（Excel/CSV），复用文档导出页同一套 DocExportService，
    /// 保证格式一致。与「文档导出」页的区别：本页导出的是内存中已编辑（可能未落盘）的内容；
    /// 批量交付（全部变量表 + 块清单 + 硬件清单）请到「文档导出」页。
    /// </summary>
    private void ExportExcel()
    {
        if (!HasData)
        {
            StatusText = "没有可导出的数据，请先导入或添加变量";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出当前表格（Excel / CSV）",
            Filter = "Excel 文件|*.xlsx|CSV 文件|*.csv",
            DefaultExt = ".xlsx",
            FileName = TableName + ".xlsx",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var data = new TagTableData { TableName = TableName, Rows = Rows.ToList() };
            if (dlg.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                DocExportService.ExportTagTableToExcel(data, dlg.FileName);
            else
                DocExportService.ExportTagTableToCsv(data, dlg.FileName);
            StatusText = $"已导出当前表格 ({data.Rows.Count} 个变量) → {Path.GetFileName(dlg.FileName)}";
            _main.Notify.Success($"已导出当前表格 ({data.Rows.Count} 个变量)", "导出成功");
        }
        catch (Exception ex)
        {
            StatusText = "导出失败: " + MainViewModel.FriendlyExceptionMessage(ex);
            _main.Notify.Error(MainViewModel.FriendlyExceptionMessage(ex), "导出失败");
        }
    }

    /// <summary>
    /// 对话框 InitialDirectory 安全化：
    /// 1) 规范化路径（Path.GetFullPath 去掉 ..），.NET 10 的 Shell API 不接受含 .. 的路径；
    /// 2) 验证目录存在，不存在则返回 null。
    /// 否则 OpenFileDialog 会抛 ArgumentException: "Value does not fall within the expected range"。
    /// </summary>
    private static string? SafeInitialDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { path = Path.GetFullPath(path); }
        catch { return null; }
        return Directory.Exists(path) ? path : null;
    }
}
