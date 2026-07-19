using System.Collections.Generic;
using System.Windows;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 协作与集成 页面视图模型：集中呈现 TIA Portal 的协作/集成类能力——
/// UMAC 用户权限、多用户（Multiuser）项目、版本控制接口（VCI，含同步）、
/// OPC UA 服务器配置、SiVArc 画面自动生成。
/// 相比早期“只读/探测”版本，本页已补齐配置层：可创建/删除/改密/激活 UMAC 用户与角色，
/// 可创建 OPC UA 用户、启停 OPC UA 接口，可连接多用户服务器列出项目。
/// </summary>
public sealed class CollaborationViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private string _workspaceName = string.Empty;
    private string _vciAction = "export";
    private bool _isBusy;

    // UMAC 用户
    private string _userName = string.Empty;
    private string _userPassword = string.Empty;
    private string _userComment = string.Empty;
    private bool _userActive;

    // UMAC 角色
    private string _roleName = string.Empty;
    private string _roleComment = string.Empty;

    // OPC UA 用户 / 接口
    private string _opcUaUserName = string.Empty;
    private string _opcUaPassword = string.Empty;
    private string _interfaceName = string.Empty;
    private bool _interfaceEnabled = true;

    // 多用户服务器
    private string _multiuserAlias = string.Empty;
    private string _multiuserProtocol = "V1";
    private string _multiuserHost = string.Empty;
    private string _multiuserPort = "30000";

    private string _results =
        "本页汇总协作/集成类能力（已补齐配置层）。逐项点按按钮执行；灰色提示表示当前 TIA 版本/项目未启用该能力。";

    public CollaborationViewModel() : this(App.MainVm) { }

    public CollaborationViewModel(MainViewModel main)
    {
        _main = main;
        ListUmacCmd = new RelayCommand(() => ListUmacAsync(), () => !IsBusy);
        CreateUserCmd = new RelayCommand(() => CreateUserAsync(), () => !IsBusy);
        DeleteUserCmd = new RelayCommand(() => DeleteUserAsync(), () => !IsBusy);
        SetPasswordCmd = new RelayCommand(() => SetPasswordAsync(), () => !IsBusy);
        ActivateCmd = new RelayCommand(() => ActivateAsync(), () => !IsBusy);
        CreateRoleCmd = new RelayCommand(() => CreateRoleAsync(), () => !IsBusy);
        DeleteRoleCmd = new RelayCommand(() => DeleteRoleAsync(), () => !IsBusy);
        OpcUaCmd = new RelayCommand(() => OpcUaAsync(), () => !IsBusy);
        CreateOpcUaUserCmd = new RelayCommand(() => CreateOpcUaUserAsync(), () => !IsBusy);
        SetInterfaceCmd = new RelayCommand(() => SetInterfaceAsync(), () => !IsBusy);
        ListVciCmd = new RelayCommand(() => ListVciAsync(), () => !IsBusy);
        VciSyncCmd = new RelayCommand(() => VciSyncAsync(), () => !IsBusy);
        ListMultiuserCmd = new RelayCommand(() => ListMultiuserAsync(), () => !IsBusy);
        ConnectServerCmd = new RelayCommand(() => ConnectServerAsync(), () => !IsBusy);
        SivarcCmd = new RelayCommand(() => SivarcAsync(), () => !IsBusy);
        LanguagesCmd = new RelayCommand(() => LanguagesAsync(), () => !IsBusy);
        ArchiveCmd = new RelayCommand(() => ArchiveAsync(), () => !IsBusy);
    }

    public string Results
    {
        get => _results;
        set => Set(ref _results, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!Set(ref _isBusy, value)) return;
            ListUmacCmd.RaiseCanExecuteChanged();
            CreateUserCmd.RaiseCanExecuteChanged();
            DeleteUserCmd.RaiseCanExecuteChanged();
            SetPasswordCmd.RaiseCanExecuteChanged();
            ActivateCmd.RaiseCanExecuteChanged();
            CreateRoleCmd.RaiseCanExecuteChanged();
            DeleteRoleCmd.RaiseCanExecuteChanged();
            OpcUaCmd.RaiseCanExecuteChanged();
            CreateOpcUaUserCmd.RaiseCanExecuteChanged();
            SetInterfaceCmd.RaiseCanExecuteChanged();
            ListVciCmd.RaiseCanExecuteChanged();
            VciSyncCmd.RaiseCanExecuteChanged();
            ListMultiuserCmd.RaiseCanExecuteChanged();
            ConnectServerCmd.RaiseCanExecuteChanged();
            SivarcCmd.RaiseCanExecuteChanged();
            LanguagesCmd.RaiseCanExecuteChanged();
            ArchiveCmd.RaiseCanExecuteChanged();
        }
    }

    // UMAC 用户字段
    public string UserName { get => _userName; set => Set(ref _userName, value); }
    public string UserPassword { get => _userPassword; set => Set(ref _userPassword, value); }
    public string UserComment { get => _userComment; set => Set(ref _userComment, value); }
    public bool UserActive { get => _userActive; set => Set(ref _userActive, value); }

    // UMAC 角色字段
    public string RoleName { get => _roleName; set => Set(ref _roleName, value); }
    public string RoleComment { get => _roleComment; set => Set(ref _roleComment, value); }

    // OPC UA 字段
    public string OpcUaUserName { get => _opcUaUserName; set => Set(ref _opcUaUserName, value); }
    public string OpcUaPassword { get => _opcUaPassword; set => Set(ref _opcUaPassword, value); }
    public string InterfaceName { get => _interfaceName; set => Set(ref _interfaceName, value); }
    public bool InterfaceEnabled { get => _interfaceEnabled; set => Set(ref _interfaceEnabled, value); }

    // 多用户服务器字段
    public string MultiuserAlias { get => _multiuserAlias; set => Set(ref _multiuserAlias, value); }
    public string MultiuserProtocol { get => _multiuserProtocol; set => Set(ref _multiuserProtocol, value); }
    public string MultiuserHost { get => _multiuserHost; set => Set(ref _multiuserHost, value); }
    public string MultiuserPort { get => _multiuserPort; set => Set(ref _multiuserPort, value); }

    // VCI
    public string WorkspaceName { get => _workspaceName; set => Set(ref _workspaceName, value); }
    public string VciAction
    {
        get => _vciAction;
        set => Set(ref _vciAction, value);
    }

    // 命令
    public RelayCommand ListUmacCmd { get; }
    public RelayCommand CreateUserCmd { get; }
    public RelayCommand DeleteUserCmd { get; }
    public RelayCommand SetPasswordCmd { get; }
    public RelayCommand ActivateCmd { get; }
    public RelayCommand CreateRoleCmd { get; }
    public RelayCommand DeleteRoleCmd { get; }
    public RelayCommand OpcUaCmd { get; }
    public RelayCommand CreateOpcUaUserCmd { get; }
    public RelayCommand SetInterfaceCmd { get; }
    public RelayCommand ListVciCmd { get; }
    public RelayCommand VciSyncCmd { get; }
    public RelayCommand ListMultiuserCmd { get; }
    public RelayCommand ConnectServerCmd { get; }
    public RelayCommand SivarcCmd { get; }
    public RelayCommand LanguagesCmd { get; }
    public RelayCommand ArchiveCmd { get; }

    private async Task ListUmacAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_umac", new(), "列出 UMAC 用户/用户组/角色");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task CreateUserAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(UserPassword))
        { Results = "请填写用户名与密码。"; return; }
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["userName"] = UserName.Trim(),
                ["password"] = UserPassword,
                ["comment"] = UserComment,
                ["active"] = _userActive
            };
            var (text, _) = await _main.RunAsync("tia_create_umac_user", args, "创建 UMAC 用户");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task DeleteUserAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(UserName)) { Results = "请填写要删除的用户名。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_delete_umac_user",
                new() { ["userName"] = UserName.Trim() }, "删除 UMAC 用户");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task SetPasswordAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(UserPassword))
        { Results = "请填写用户名与新密码。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_set_umac_user_password",
                new() { ["userName"] = UserName.Trim(), ["password"] = UserPassword }, "重置 UMAC 用户密码");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task ActivateAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(UserName)) { Results = "请填写用户名。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_activate_umac_user",
                new() { ["userName"] = UserName.Trim(), ["active"] = _userActive },
                _userActive ? "激活 UMAC 用户" : "停用 UMAC 用户");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task CreateRoleAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(RoleName)) { Results = "请填写角色名。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_create_umac_role",
                new() { ["roleName"] = RoleName.Trim(), ["comment"] = RoleComment }, "创建自定义角色");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task DeleteRoleAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(RoleName)) { Results = "请填写要删除的角色名。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_delete_umac_role",
                new() { ["roleName"] = RoleName.Trim() }, "删除自定义角色");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task OpcUaAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_get_opcua_config", new(), "读取 OPC UA 配置");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task CreateOpcUaUserAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(OpcUaUserName) || string.IsNullOrWhiteSpace(OpcUaPassword))
        { Results = "请填写 OPC UA 用户名与密码。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_create_opcua_user",
                new() { ["userName"] = OpcUaUserName.Trim(), ["password"] = OpcUaPassword }, "创建 OPC UA 用户");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task SetInterfaceAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(InterfaceName)) { Results = "请填写接口名（取自 OPC UA 配置）。"; return; }
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_set_opcua_interface_enabled",
                new() { ["interfaceName"] = InterfaceName.Trim(), ["enabled"] = _interfaceEnabled },
                _interfaceEnabled ? "启用 OPC UA 接口" : "停用 OPC UA 接口");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task ListVciAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_vci_workspaces", new(), "列出 VCI 工作区");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task VciSyncAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(WorkspaceName))
                args["workspaceName"] = WorkspaceName.Trim();
            bool import = string.Equals(VciAction, "import", System.StringComparison.OrdinalIgnoreCase);
            args["action"] = import ? "import" : "export";
            var (text, _) = await _main.RunAsync("tia_vci_sync",
                args, "VCI 同步（" + (import ? "导入" : "导出") + "）");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task ListMultiuserAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_multiuser_projects", new(), "列出多用户项目");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task ConnectServerAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(MultiuserHost)) { Results = "请填写多用户服务器主机名/IP。"; return; }
        if (!int.TryParse(MultiuserPort, out int port)) { Results = "端口必须为整数。"; return; }
        IsBusy = true;
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["alias"] = MultiuserAlias,
                ["protocol"] = MultiuserProtocol,
                ["host"] = MultiuserHost.Trim(),
                ["port"] = port
            };
            var (text, _) = await _main.RunAsync("tia_connect_multiuser_server", args, "连接多用户服务器");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task SivarcAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_get_sivarc_info", new(), "探测 SiVArc");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task LanguagesAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_list_languages", new(), "列出项目语言");
            Results = text;
        }
        finally { IsBusy = false; }
    }

    private async Task ArchiveAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (text, _) = await _main.RunAsync("tia_archive_project", new(), "归档项目");
            Results = text;
        }
        finally { IsBusy = false; }
    }
}
