using System.Collections.ObjectModel;
using System.Windows.Input;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 「新建块」对话框视图模型：在线创建 FB / FC / OB（贴 SCL 源码）或 DB（成员表格）。
/// 由 BlocksView 的「新建块」按钮弹出（BaseDialog 承载），创建成功后关闭并通知调用方刷新列表。
/// </summary>
public sealed class CreateBlockDialogViewModel : ViewModelBase
{
    private readonly MainViewModel _main;

    public CreateBlockDialogViewModel() : this(App.MainVm) { }

    public CreateBlockDialogViewModel(MainViewModel main)
    {
        _main = main;
        AddMemberCmd = new RelayCommand(AddMember, () => IsDb);
        RemoveMemberCmd = new RelayCommand<DbMember>(RemoveMember, _ => IsDb);
        CreateCmd = new RelayCommand(CreateAsync, () => !IsBusy && CanCreate);
        LoadTemplateCmd = new RelayCommand<string>(LoadTemplate);
    }

    // ── 块类型 ──
    public string[] BlockTypes { get; } = { "FB 功能块", "FC 功能", "OB 组织块", "DB 数据块" };
    private string _selectedBlockType = "FB 功能块";
    public string SelectedBlockType
    {
        get => _selectedBlockType;
        set
        {
            if (Set(ref _selectedBlockType, value))
            {
                OnPropertyChanged(nameof(IsDb));
                OnPropertyChanged(nameof(IsScl));
                OnPropertyChanged(nameof(CanCreate));
                CreateCmd.RaiseCanExecuteChanged();
                AddMemberCmd.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>当前是否为 DB（用成员表格）。</summary>
    public bool IsDb => SelectedBlockType == "DB 数据块";
    /// <summary>当前是否为 SCL 块（FB/FC/OB，贴源码）。</summary>
    public bool IsScl => !IsDb;

    // ── 块基本信息 ──
    private string _name = "";
    public string Name { get => _name; set { if (Set(ref _name, value)) { OnPropertyChanged(nameof(CanCreate)); CreateCmd.RaiseCanExecuteChanged(); } } }

    private int _number = 1;
    public int Number { get => _number; set => Set(ref _number, value); }

    private string _title = "";
    public string Title { get => _title; set => Set(ref _title, value); }

    private string _comment = "";
    public string Comment { get => _comment; set => Set(ref _comment, value); }

    private string _author = "";
    public string Author { get => _author; set => Set(ref _author, value); }

    // ── SCL 源码（FB/FC/OB）──
    private string _sclSource = "";
    public string SclSource { get => _sclSource; set { if (Set(ref _sclSource, value)) { OnPropertyChanged(nameof(CanCreate)); CreateCmd.RaiseCanExecuteChanged(); } } }

    // ── DB 成员表格 ──
    public ObservableCollection<DbMember> Members { get; } = new();
    private DbMember? _selectedMember;
    public DbMember? SelectedMember { get => _selectedMember; set => Set(ref _selectedMember, value); }

    // ── 状态 ──
    private bool _isBusy;
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }

    private string _errorText = "";
    public string ErrorText { get => _errorText; set => Set(ref _errorText, value); }

    /// <summary>创建成功后置 true，供对话框关闭判断（触发 PropertyChanged）。</summary>
    public bool Created
    {
        get => _created;
        private set { if (Set(ref _created, value)) { } }
    }
    private bool _created;

    /// <summary>是否具备创建条件（名称非空；SCL 块需源码非空）。</summary>
    public bool CanCreate =>
        !string.IsNullOrWhiteSpace(Name)
        && (IsDb || !string.IsNullOrWhiteSpace(SclSource));

    // ── 命令 ──
    public RelayCommand AddMemberCmd { get; }
    public RelayCommand<DbMember> RemoveMemberCmd { get; }
    public RelayCommand CreateCmd { get; }
    public RelayCommand<string> LoadTemplateCmd { get; }

    private void AddMember()
    {
        Members.Add(new DbMember { Name = "成员" + (Members.Count + 1), Datatype = "Int" });
    }

    private void RemoveMember(DbMember? m)
    {
        if (m != null) Members.Remove(m);
    }

    private void LoadTemplate(string? kind)
    {
        if (IsDb) return;
        // 提供最小可编译的 SCL 骨架，降低用户上手门槛。
        var n = string.IsNullOrWhiteSpace(Name) ? "Block_1" : Name;
        SclSource = SelectedBlockType switch
        {
            "FB 功能块" => $"FUNCTION_BLOCK \"{n}\"\nVAR_INPUT\n    // 输入参数\nEND_VAR\nVAR_OUTPUT\n    // 输出参数\nEND_VAR\nVAR\n    // 静态变量\nEND_VAR\nBEGIN\n    // 逻辑\nEND_FUNCTION_BLOCK",
            "FC 功能" => $"FUNCTION \"{n}\" : Void\nVAR_TEMP\n    // 临时变量\nEND_VAR\nBEGIN\n    // 逻辑\nEND_FUNCTION",
            "OB 组织块" => $"ORGANIZATION_BLOCK \"{n}\"\nVAR_TEMP\n    // 临时变量\nEND_VAR\nBEGIN\n    // 逻辑\nEND_ORGANIZATION_BLOCK",
            _ => SclSource
        };
    }

    private async void CreateAsync()
    {
        if (!CanCreate || IsBusy) return;
        // DB 至少要有一个成员（Openness 要求），否则提示。
        if (IsDb && Members.Count == 0)
        {
            ErrorText = "数据块至少需要一个成员。";
            return;
        }
        IsBusy = true;
        ErrorText = "";
        try
        {
            var name = Name.Trim();
            var tool = SelectedBlockType switch
            {
                "FB 功能块" => "tia_create_function_block",
                "FC 功能" => "tia_create_function",
                "OB 组织块" => "tia_create_organization_block",
                "DB 数据块" => "tia_create_data_block",
                _ => ""
            };
            Dictionary<string, object?> args;
            if (IsDb)
            {
                // 把成员表格转成 MCP 期望的数组结构（复用 GeneratorViewModel 的 DbMembers 约定）
                var members = new List<object>();
                foreach (var m in Members)
                {
                    members.Add(new Dictionary<string, object?>
                    {
                        ["name"] = m.Name ?? "",
                        ["dataType"] = m.Datatype ?? "Int",
                        ["defaultValue"] = m.DefaultValue ?? "",
                        ["comment"] = m.Comment ?? "",
                    });
                }
                args = new() { ["name"] = name, ["number"] = (object?)Number, ["optimized"] = true, ["members"] = members };
            }
            else
            {
                args = new()
                {
                    ["name"] = name,
                    ["number"] = (object?)Number,
                    ["sclSource"] = SclSource ?? "",
                    ["title"] = Title ?? "",
                    ["comment"] = Comment ?? "",
                    ["author"] = Author ?? "",
                };
            }

            var (text, err) = await _main.RunAsync(tool, args, "创建 " + SelectedBlockType + " " + name);
            if (err)
            {
                ErrorText = "创建失败: " + MainViewModel.FriendlyExceptionMessage(new Exception(text));
                return;
            }
            _main.Notify.Success($"已创建{name}（{SelectedBlockType}）。", "创建成功");
            Created = true;
        }
        catch (Exception ex)
        {
            ErrorText = "创建失败: " + MainViewModel.FriendlyExceptionMessage(ex);
        }
        finally { IsBusy = false; }
    }
}
