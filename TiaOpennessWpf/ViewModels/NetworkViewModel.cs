using System.Collections.ObjectModel;

namespace TiaOpennessWpf.ViewModels;

/// <summary>
/// 网络与连接 页面视图模型（操作列表+弹窗模式）。
/// 手册 5.8 / 5.10。修复了旧版 PROFINET 设备名 bug（现在 deviceName 与 newName 分开）。
/// </summary>
public sealed class NetworkViewModel : OperationListViewModelBase
{
    public NetworkViewModel() : this(App.MainVm) { }

    public NetworkViewModel(MainViewModel main) : base(main)
    {
        // 纯查询（无参数）
        foreach (var (title, tool) in new (string, string)[]
        {
            ("网络连接列表", "tia_list_network_connections"),
            ("端口互连信息", "tia_list_port_interconnections"),
            ("CCDX 传输区域", "tia_list_ccdx_transfer_areas"),
            ("冗余模式信息", "tia_get_redundancy_info"),
            ("PROFINET 域设置", "tia_get_profinet_domain_settings"),
        })
        {
            var t = tool;
            Operations.Add(new OperationItem
            {
                Title = title, Group = "网络查询", NeedDialog = false,
                Description = "枚举整个项目的网络拓扑信息",
                BuildRequest = _ => (t, new(), title),
            });
        }

        // 需要设备名的查询
        Operations.Add(new OperationItem { Title = "设备项地址/HW标识符", Group = "设备查询",
            Description = "读取设备项的地址和硬件标识符",
            BuildFields = () => new() { Txt("设备名", "deviceName", "留空枚举所有设备") },
            BuildRequest = d => ("tia_get_device_item_addresses", new() { ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, "设备项地址") });
        Operations.Add(new OperationItem { Title = "模块通道", Group = "设备查询",
            Description = "枚举模块的通道信息",
            BuildFields = () => new() { Txt("设备名", "deviceName", "留空枚举所有设备") },
            BuildRequest = d => ("tia_list_module_channels", new() { ["deviceName"] = N(d.GetValueOrDefault("deviceName")) }, "模块通道") });

        // 写入操作（修复 bug：deviceName 和 newName 分开）
        Operations.Add(new OperationItem { Title = "设置 PROFINET 设备名", Group = "写入操作",
            Description = "修改 PROFINET 设备的名称",
            BuildFields = () => new() { Txt("当前设备名", "deviceName", "设备的当前名称", required: true), Txt("新设备名", "profinetName", "要设置的新名称", required: true) },
            BuildRequest = d => ("tia_set_profinet_device_name", new() { ["deviceName"] = d.GetValueOrDefault("deviceName"), ["profinetName"] = d.GetValueOrDefault("profinetName") }, "设置 PROFINET 设备名") });

        InitOperations();
    }

    public override List<string> GroupOrder => new() { "网络查询", "设备查询", "写入操作" };

    protected override string InitialResult =>
        "网络与连接操作中心。点击上方按钮执行操作。\n\n"
        + "· 网络查询：连接列表/端口互连/CCDX/冗余/域设置（手册 5.8）\n"
        + "· 设备查询：设备项地址/模块通道（手册 5.10）\n"
        + "· 写入操作：设置 PROFINET 设备名（手册 5.8.9）";
}
