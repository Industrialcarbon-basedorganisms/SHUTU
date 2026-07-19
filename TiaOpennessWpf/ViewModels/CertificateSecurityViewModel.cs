using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 证书与安全 页面视图模型（操作列表+弹窗模式）。
/// 手册 5.11.1.10 / 5.11.2.15 / 5.27。
/// </summary>
public sealed class CertificateSecurityViewModel : OperationListViewModelBase
{
    public CertificateSecurityViewModel() : this(App.MainVm) { }

    public CertificateSecurityViewModel(MainViewModel main) : base(main)
    {
        // 证书管理
        Operations.Add(new OperationItem
        {
            Title = "查看证书列表", Group = "证书管理", NeedDialog = false,
            Description = "列出所有 CPU 设备项上的证书（主题/ID/私钥/有效期）",
            BuildRequest = _ => ("tia_get_certificate_info", new(), "查看证书列表"),
        });
        Operations.Add(new OperationItem
        {
            Title = "导入证书", Group = "证书管理",
            Description = "导入证书文件(.cer/.pfx)到 CPU 设备项",
            BuildFields = () => new()
            {
                Txt("证书文件路径", "filePath", "如 C:\\certs\\mycert.pfx", required: true),
                Pwd("证书密码", "password", "含私钥的证书才需要"),
                Txt("设备名", "deviceName", "留空自动定位 CPU"),
            },
            BuildRequest = d => ("tia_import_certificate", new()
            {
                ["filePath"] = d.GetValueOrDefault("filePath"),
                ["password"] = N(d.GetValueOrDefault("password")),
                ["deviceName"] = N(d.GetValueOrDefault("deviceName")),
            }, "导入证书"),
        });
        Operations.Add(new OperationItem
        {
            Title = "导出证书", Group = "证书管理",
            Description = "导出指定证书到文件（需先用查看证书列表获取 ID）",
            BuildFields = () => new()
            {
                Txt("证书 ID", "certId", "数字，见查看证书列表", required: true),
                Cbo("导出格式", "format", new() { "cer", "der" }),
                Txt("导出路径", "targetPath", "留空用默认目录"),
                Txt("设备名", "deviceName", "留空自动定位 CPU"),
            },
            BuildRequest = d => ("tia_export_certificate", new()
            {
                ["certId"] = d.GetValueOrDefault("certId"),
                ["format"] = d.GetValueOrDefault("format") ?? "cer",
                ["targetPath"] = N(d.GetValueOrDefault("targetPath")),
                ["deviceName"] = N(d.GetValueOrDefault("deviceName")),
            }, "导出证书"),
        });
        Operations.Add(new OperationItem
        {
            Title = "删除证书", Group = "证书管理",
            Description = "删除指定证书（需先用查看证书列表获取 ID）",
            BuildFields = () => new()
            {
                Txt("证书 ID", "certId", "数字", required: true),
                Txt("设备名", "deviceName", "留空自动定位 CPU"),
            },
            BuildRequest = d => ("tia_delete_certificate", new()
            {
                ["certId"] = d.GetValueOrDefault("certId"),
                ["deviceName"] = N(d.GetValueOrDefault("deviceName")),
            }, "删除证书"),
        });

        // Safety
        Operations.Add(new OperationItem
        {
            Title = "查看 Safety 信息", Group = "Safety", NeedDialog = false,
            Description = "读取 Safety 离线程序密码状态与运行组",
            BuildRequest = _ => ("tia_get_safety_info", new(), "查看 Safety 信息"),
        });
        Operations.Add(new OperationItem
        {
            Title = "设置 Safety 密码", Group = "Safety",
            Description = "设置 Safety 安全离线程序密码",
            BuildFields = () => new() { Pwd("新密码", "newPassword") },
            BuildRequest = d => ("tia_set_safety_password", new()
            {
                ["newPassword"] = d.GetValueOrDefault("newPassword"),
            }, "设置 Safety 密码"),
        });
        Operations.Add(new OperationItem
        {
            Title = "撤销 Safety 密码", Group = "Safety",
            Description = "撤销 Safety 离线程序密码（需当前密码）",
            BuildFields = () => new() { Pwd("当前密码", "currentPassword") },
            BuildRequest = d => ("tia_revoke_safety_password", new()
            {
                ["currentPassword"] = d.GetValueOrDefault("currentPassword"),
            }, "撤销 Safety 密码"),
        });
        Operations.Add(new OperationItem
        {
            Title = "登录 Safety", Group = "Safety",
            Description = "登录到 Safety 离线程序（需当前密码）",
            BuildFields = () => new() { Pwd("当前密码", "currentPassword") },
            BuildRequest = d => ("tia_login_safety", new()
            {
                ["currentPassword"] = d.GetValueOrDefault("currentPassword"),
            }, "登录 Safety"),
        });
        Operations.Add(new OperationItem
        {
            Title = "登出 Safety", Group = "Safety", NeedDialog = false,
            Description = "登出 Safety 安全离线程序",
            BuildRequest = _ => ("tia_logoff_safety", new(), "登出 Safety"),
        });
        Operations.Add(new OperationItem
        {
            Title = "打印 Safety 输出", Group = "Safety",
            Description = "生成 Safety 安全程序打印输出（PDF/XPS）",
            BuildFields = () => new()
            {
                Cbo("打印设备", "printer", new() { "pdf", "xps" }),
                Cbo("打印选项", "option", new() { "all", "compact" }),
                Txt("输出路径", "targetPath", "留空用默认目录"),
                Txt("文档名称", "documentName", "可选"),
            },
            BuildRequest = d => ("tia_print_safety", new()
            {
                ["printer"] = d.GetValueOrDefault("printer") ?? "pdf",
                ["option"] = d.GetValueOrDefault("option") ?? "all",
                ["targetPath"] = N(d.GetValueOrDefault("targetPath")),
                ["documentName"] = N(d.GetValueOrDefault("documentName")),
            }, "打印 Safety 输出"),
        });

        // 通信安全
        Operations.Add(new OperationItem
        {
            Title = "TLS 配置", Group = "通信安全", NeedDialog = false,
            Description = "查看安全 S7 通信 TLS 配置",
            BuildRequest = _ => ("tia_get_tls_config", new(), "TLS 配置"),
        });
        Operations.Add(new OperationItem
        {
            Title = "Syslog 配置", Group = "通信安全", NeedDialog = false,
            Description = "查看 Syslog 组态",
            BuildRequest = _ => ("tia_get_syslog_config", new(), "Syslog 配置"),
        });
        Operations.Add(new OperationItem
        {
            Title = "PLC 访问级别", Group = "通信安全", NeedDialog = false,
            Description = "查看 PLC 的访问级别和保护信息",
            BuildRequest = _ => ("tia_get_plc_access_level", new(), "PLC 访问级别"),
        });
        Operations.Add(new OperationItem
        {
            Title = "设置块下载密码", Group = "通信安全",
            Description = "为后续下载绑定块保护密码",
            BuildFields = () => new()
            {
                Pwd("块保护密码", "password"),
                Txt("设备名", "deviceName", "留空自动定位 CPU"),
            },
            BuildRequest = d => ("tia_set_block_download_password", new()
            {
                ["password"] = d.GetValueOrDefault("password"),
                ["deviceName"] = N(d.GetValueOrDefault("deviceName")),
            }, "设置块下载密码"),
        });

        InitOperations();
    }

    public override List<string> GroupOrder => new() { "证书管理", "Safety", "通信安全" };

    protected override string InitialResult =>
        "证书与安全操作中心。点击上方按钮执行操作，需要参数的操作会弹出对话框。\n\n"
        + "· 证书管理：查看/导入/导出/删除证书（手册 5.11.2.15）\n"
        + "· Safety：密码设置/撤销/登录/登出/打印（手册 5.27）\n"
        + "· 通信安全：TLS / Syslog / 访问级别 / 块下载密码";
}
