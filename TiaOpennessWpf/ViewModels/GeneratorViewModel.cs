using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using TiaOpennessWpf.Models;
using TiaOpennessWpf.Services;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 程序生成 页面视图模型：把多张变量表、多个程序块组织成一个离线工程，
/// 可保存为 JSON 并在连接到 TIA Portal 后一键按序生成。
/// </summary>
public sealed class GeneratorViewModel : ViewModelBase, Prism.Regions.INavigationAware
{
    private readonly MainViewModel _main;

    private readonly ObservableCollection<GenTagTable> _tagTables = new();
    private readonly ObservableCollection<GenBlock> _blocks = new();
    private GenTagTable? _selectedTable;
    private GenBlock? _selectedBlock;
    private object? _selectedItem;
    private string _filePath = string.Empty;
    private bool _busy;

    public GeneratorViewModel() : this(App.MainVm) { }

    public GeneratorViewModel(MainViewModel main)
    {
        _main = main;
        NewCmd = new RelayCommand(NewProject);
        OpenCmd = new RelayCommand(OpenProject);
        SaveCmd = new RelayCommand(SaveProject);
        GenerateCmd = new RelayCommand(GenerateAsync, () => _main.IsConnected && !IsBusy);
        AddTableCmd = new RelayCommand(AddTable);
        RemoveTableCmd = new RelayCommand(RemoveTable, () => SelectedTable != null);
        AddBlockCmd = new RelayCommand(AddBlock);
        RemoveBlockCmd = new RelayCommand(RemoveBlock, () => SelectedBlock != null);
        AddTagRowCmd = new RelayCommand(AddTagRow, () => SelectedTable != null);
        AddMemberCmd = new RelayCommand(AddMember, () => SelectedBlock?.Kind == BlockKind.DB);
        LoadSourceCmd = new RelayCommand(LoadBlockSource, () => SelectedBlock != null);
        ClearSourceCmd = new RelayCommand(ClearBlockSource, () => SelectedBlock != null);

        // 连接状态变化时刷新"生成"按钮可用性与连接提示。（命名方法以便 Dispose 时退订）
        _main.PropertyChanged += OnMainPropertyChanged;
        // 工程规模变化（增删变量表/块）时刷新概览文字。
        _tagTables.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
        _blocks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsConnected))
        {
            GenerateCmd.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(NeedsConnection));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _main.PropertyChanged -= OnMainPropertyChanged;
        }
        base.Dispose(disposing);
    }

    // ── INavigationAware：导航单例，避免重复订阅累积泄漏。 ──
    public void OnNavigatedTo(Prism.Regions.NavigationContext navigationContext) { }
    public bool IsNavigationTarget(Prism.Regions.NavigationContext navigationContext) => true;
    public void OnNavigatedFrom(Prism.Regions.NavigationContext navigationContext) { }

    public ObservableCollection<GenTagTable> TagTables => _tagTables;
    public ObservableCollection<GenBlock> Blocks => _blocks;

    public GenTagTable? SelectedTable
    {
        get => _selectedTable;
        set
        {
            if (Set(ref _selectedTable, value))
            {
                SelectedItem = value;
                RemoveTableCmd.RaiseCanExecuteChanged();
                AddTagRowCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public GenBlock? SelectedBlock
    {
        get => _selectedBlock;
        set
        {
            if (Set(ref _selectedBlock, value))
            {
                SelectedItem = value;
                RemoveBlockCmd.RaiseCanExecuteChanged();
                AddMemberCmd.RaiseCanExecuteChanged();
                LoadSourceCmd.RaiseCanExecuteChanged();
                ClearSourceCmd.RaiseCanExecuteChanged();
            }
        }
    }

    public object? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (Set(ref _selectedItem, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    public bool HasSelection => _selectedItem != null;
    public bool IsIdle => !HasSelection;

    /// <summary>尚未连接 TIA Portal 时为真，用于页头提示。</summary>
    public bool NeedsConnection => !_main.IsConnected;

    /// <summary>工程规模概览，便于用户一眼掌握已编排条目数。</summary>
    public string Summary => $"已编排 {_tagTables.Count} 个变量表、{_blocks.Count} 个程序块";

    public string FilePath { get => _filePath; set => Set(ref _filePath, value); }
    public bool IsBusy
    {
        get => _busy;
        set
        {
            if (Set(ref _busy, value))
                GenerateCmd.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand NewCmd { get; }
    public RelayCommand OpenCmd { get; }
    public RelayCommand SaveCmd { get; }
    public RelayCommand GenerateCmd { get; }
    public RelayCommand AddTableCmd { get; }
    public RelayCommand RemoveTableCmd { get; }
    public RelayCommand AddBlockCmd { get; }
    public RelayCommand RemoveBlockCmd { get; }
    public RelayCommand AddTagRowCmd { get; }
    public RelayCommand AddMemberCmd { get; }
    public RelayCommand LoadSourceCmd { get; }
    public RelayCommand ClearSourceCmd { get; }

    // ---------------------------------------------------------------------
    // 工程文件
    // ---------------------------------------------------------------------

    private void NewProject()
    {
        _tagTables.Clear();
        _blocks.Clear();
        SelectedTable = null;
        SelectedBlock = null;
        FilePath = string.Empty;
        _main.AppendLog("[生成器] 已新建空白工程");
    }

    private void OpenProject()
    {
        var dlg = new OpenFileDialog
        {
            Title = "打开程序生成工程",
            Filter = "TIA 生成工程|*.tiaopen.json|JSON 文件|*.json|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var json = File.ReadAllText(dlg.FileName);
            var proj = JsonSerializer.Deserialize<GenerationProject>(json);
            if (proj == null) return;
            _tagTables.Clear();
            _blocks.Clear();
            foreach (var t in proj.TagTables) _tagTables.Add(t);
            foreach (var b in proj.Blocks) _blocks.Add(b);
            FilePath = dlg.FileName;
            _main.AppendLog($"[生成器] 已打开工程：{dlg.FileName}（{_tagTables.Count} 个变量表，{_blocks.Count} 个块）");
        }
        catch (Exception ex)
        {
            _main.AppendLog("! 打开工程失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
    }

    private void SaveProject()
    {
        string path = FilePath;
        if (string.IsNullOrEmpty(path))
        {
            var dlg = new SaveFileDialog
            {
                Title = "保存程序生成工程",
                Filter = "TIA 生成工程|*.tiaopen.json|JSON 文件|*.json",
                FileName = "MyTiaProject.tiaopen.json",
                DefaultExt = "tiaopen.json",
            };
            if (dlg.ShowDialog() != true) return;
            path = dlg.FileName;
        }
        try
        {
            var proj = new GenerationProject
            {
                PlcName = _main.SelectedPlc ?? string.Empty,
                TagTables = _tagTables.ToList(),
                Blocks = _blocks.ToList(),
            };
            var json = JsonSerializer.Serialize(proj, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            FilePath = path;
            _main.AppendLog($"[生成器] 已保存工程：{path}");
        }
        catch (Exception ex)
        {
            _main.AppendLog("! 保存工程失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
    }

    // ---------------------------------------------------------------------
    // 编辑条目
    // ---------------------------------------------------------------------

    private void AddTable()
    {
        var t = new GenTagTable { Name = $"Tag_table_{_tagTables.Count + 1}" };
        _tagTables.Add(t);
        SelectedTable = t;
    }

    private void RemoveTable()
    {
        if (SelectedTable != null)
        {
            _tagTables.Remove(SelectedTable);
            SelectedTable = null;
        }
    }

    private void AddBlock()
    {
        var b = new GenBlock { Name = $"Block_{_blocks.Count + 1}" };
        _blocks.Add(b);
        SelectedBlock = b;
    }

    private void RemoveBlock()
    {
        if (SelectedBlock != null)
        {
            _blocks.Remove(SelectedBlock);
            SelectedBlock = null;
        }
    }

    private void AddTagRow() => SelectedTable?.Tags.Add(new GenTag());

    private void AddMember()
    {
        if (SelectedBlock?.Kind == BlockKind.DB)
            SelectedBlock.Members.Add(new GenDbMember());
    }

    /// <summary>从本地文件载入程序块源码（SCL/XML）。本页不编写程序，仅做载入与批量下发。</summary>
    private void LoadBlockSource()
    {
        if (SelectedBlock == null) return;
        var dlg = new OpenFileDialog
        {
            Title = "载入程序块源文件（SCL / Openness XML）",
            Filter = "SCL 源|*.scl;*.awl|XML 源|*.xml|文本文件|*.txt|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            SelectedBlock.Source = File.ReadAllText(dlg.FileName);
            _main.AppendLog($"[生成器] 已载入源文件：{dlg.FileName}（块 {SelectedBlock.Name}）");
        }
        catch (Exception ex)
        {
            _main.AppendLog("! 载入源文件失败: " + MainViewModel.FriendlyExceptionMessage(ex));
        }
    }

    private void ClearBlockSource()
    {
        if (SelectedBlock != null)
            SelectedBlock.Source = string.Empty;
    }

    // ---------------------------------------------------------------------
    // 一键生成（按序调用现有 MCP 工具）
    // ---------------------------------------------------------------------

    private async Task GenerateAsync()
    {
        if (!_main.IsConnected)
        {
            _main.Notify.Warning("请先连接 TIA Portal 后再生成");
            return;
        }
        if (_tagTables.Count == 0 && _blocks.Count == 0)
        {
            _main.Notify.Warning("工程为空，无可生成内容");
            return;
        }

        IsBusy = true;
        int success = 0, failed = 0;
        var failures = new List<string>();
        try
        {
            _main.Notify.Info("正在生成到 TIA Portal…");

            foreach (var table in _tagTables)
            {
                if (string.IsNullOrWhiteSpace(table.Name)) continue;
                var (_, te) = await _main.RunAsync("tia_create_tag_table",
                    new() { ["tableName"] = table.Name }, "生成 变量表 " + table.Name);
                if (te) { failed++; failures.Add("变量表 " + table.Name); }
                else success++;

                foreach (var tag in table.Tags)
                {
                    if (string.IsNullOrWhiteSpace(tag.Name) || string.IsNullOrWhiteSpace(tag.DataType))
                        continue;
                    var (_, ve) = await _main.RunAsync("tia_create_tag",
                        new()
                        {
                            ["tableName"] = table.Name,
                            ["tagName"] = tag.Name,
                            ["dataType"] = tag.DataType,
                            ["address"] = (object?)tag.Address ?? "",
                            ["defaultValue"] = (object?)tag.DefaultValue ?? "",
                            ["comment"] = (object?)tag.Comment ?? "",
                        }, "生成 变量 " + tag.Name);
                    if (ve) { failed++; failures.Add("变量 " + tag.Name); }
                    else success++;
                }
            }

            foreach (var block in _blocks)
            {
                if (string.IsNullOrWhiteSpace(block.Name)) continue;
                var (_, be) = block.Kind switch
                {
                    BlockKind.FB => await _main.RunAsync("tia_create_function_block", BlockArgs(block), "生成 FB " + block.Name),
                    BlockKind.FC => await _main.RunAsync("tia_create_function", BlockArgs(block), "生成 FC " + block.Name),
                    BlockKind.OB => await _main.RunAsync("tia_create_organization_block", BlockArgs(block), "生成 OB " + block.Name),
                    BlockKind.DB => await _main.RunAsync("tia_create_data_block",
                        new() { ["name"] = block.Name, ["number"] = (object?)block.Number, ["optimized"] = true, ["members"] = DbMembers(block) },
                        "生成 DB " + block.Name),
                    BlockKind.XmlImport => await _main.RunAsync("tia_import_block_xml", new() { ["xml"] = block.Source }, "导入 XML 块 " + block.Name),
                    _ => (string.Empty, true),
                };
                if (be) { failed++; failures.Add(block.Kind + " " + block.Name); }
                else success++;
            }

            // ── 汇总反馈：始终让用户清楚成功/失败数量，避免“静默失败” ──
            _main.AppendLog($"[生成器] 生成完成：成功 {success} 项，失败 {failed} 项。");
            if (failed == 0)
                _main.Notify.Success($"生成完成：{success} 项全部成功");
            else
            {
                _main.Notify.Warning($"生成完成：成功 {success} 项，失败 {failed} 项，请查看日志");
                _main.AlarmText = "生成部分失败，请查看日志";
                foreach (var f in failures)
                    _main.AppendLog("   ! 失败：" + f);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static List<Dictionary<string, object?>> DbMembers(GenBlock b) =>
        b.Members
            .Where(m => !string.IsNullOrWhiteSpace(m.Name) && !string.IsNullOrWhiteSpace(m.Datatype))
            .Select(m => new Dictionary<string, object?>
            {
                ["Name"] = m.Name,
                ["Datatype"] = m.Datatype,
                ["DefaultValue"] = (object?)m.DefaultValue ?? "",
                ["Comment"] = (object?)m.Comment ?? "",
            }).ToList();

    private static Dictionary<string, object?> BlockArgs(GenBlock b) => new()
    {
        ["name"] = b.Name,
        ["number"] = (object?)b.Number,
        ["sclSource"] = b.Source ?? "",
        ["title"] = b.Title ?? "",
        ["comment"] = b.Comment ?? "",
        ["author"] = b.Author ?? "",
    };
}
