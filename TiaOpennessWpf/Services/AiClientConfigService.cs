using System.Collections.Generic;
using System.IO;

namespace TiaOpennessWpf.Services;

/// <summary>
/// AI 客户端 MCP 配置生成器：根据当前程序的 TiaOpennessMcp.exe 真实路径，
/// 为各 AI 客户端（Claude Desktop / Cursor / CodeBuddy / Qoder / 通义灵码 / ZCode）生成可直接使用的配置。
/// 核心价值：自动填好用户机器上的真实路径，避免手动改路径出错（MCP 配置最常见的失败原因）。
/// </summary>
public static class AiClientConfigService
{
    /// <summary>本地 MCP 服务器 exe 的真实路径（WPF exe 同级的 Server\TiaOpennessMcp.exe）。</summary>
    public static string McpExePath =>
        Path.Combine(System.AppContext.BaseDirectory, "Server", "TiaOpennessMcp.exe");

    /// <summary>本地 SSE 模式的默认地址（设置页可改端口）。</summary>
    public static string DefaultSseUrl => "http://127.0.0.1:5180/sse";

    /// <summary>本地 Streamable HTTP 模式的默认地址（MCP 2025-03-26 规范，POST /mcp）。</summary>
    public static string DefaultHttpUrl => "http://127.0.0.1:5180/mcp";

    /// <summary>MCP exe 路径是否真实存在（不存在说明未随 WPF 一起部署，配置也无法用）。</summary>
    public static bool IsMcpAvailable => File.Exists(McpExePath);

    /// <summary>所有支持的 AI 客户端（向导页展示用）。</summary>
    public static List<AiClientInfo> Clients => new()
    {
        new AiClientInfo
        {
            Key = "claude",
            Name = "Claude Desktop",
            Vendor = "Anthropic",
            Description = "Anthropic 出品的桌面 AI 助手，MCP 协议的发起者，支持最完善。",
            Transport = "stdio",
            SupportedTransports = new() { McpTransport.Stdio },
            ConfigLocation = "%APPDATA%\\Claude\\claude_desktop_config.json",
            LocationHint = "Windows：%APPDATA%\\Claude\\claude_desktop_config.json\n（在文件资源管理器地址栏粘贴 %APPDATA%\\Claude 回车即可跳转）",
            ConfigKind = AiConfigKind.FullJsonFile,
        },
        new AiClientInfo
        {
            Key = "cursor",
            Name = "Cursor",
            Vendor = "Anysphere",
            Description = "AI 原生代码编辑器，支持 stdio 与远程 URL（自动尝试 HTTP，后退 SSE）。",
            Transport = "stdio / SSE",
            SupportedTransports = new() { McpTransport.Stdio, McpTransport.Sse },
            ConfigLocation = "%USERPROFILE%\\.cursor\\mcp.json",
            LocationHint = "Windows：%USERPROFILE%\\.cursor\\mcp.json\n（或 Cursor 内 Settings → MCP 添加）",
            ConfigKind = AiConfigKind.FullJsonFile,
        },
        new AiClientInfo
        {
            Key = "codebuddy",
            Name = "CodeBuddy",
            Vendor = "腾讯",
            Description = "腾讯云代码助手 IDE 插件，支持 stdio 与 SSE。",
            Transport = "stdio / SSE",
            SupportedTransports = new() { McpTransport.Stdio, McpTransport.Sse },
            ConfigLocation = "IDE 内 CodeBuddy Settings → MCP 标签页",
            LocationHint = "IDE 侧栏对话面板右上角 → CodeBuddy Settings → MCP 标签页 → 添加",
            ConfigKind = AiConfigKind.JsonSnippet,
        },
        new AiClientInfo
        {
            Key = "qoder",
            Name = "Qoder",
            Vendor = "阿里",
            Description = "阿里出品的 AI 编程工具，通过 SSE 连接本地 MCP 服务器。",
            Transport = "SSE",
            SupportedTransports = new() { McpTransport.Sse },
            ConfigLocation = "Qoder 设置 → MCP",
            LocationHint = "Qoder 设置界面 → MCP → 添加 SSE 类型服务器",
            ConfigKind = AiConfigKind.FormFields,
        },
        new AiClientInfo
        {
            Key = "tongyi",
            Name = "通义灵码（千问）",
            Vendor = "阿里",
            Description = "阿里云智能编码助手（IDE 插件），支持 stdio 与 SSE。",
            Transport = "stdio / SSE",
            SupportedTransports = new() { McpTransport.Stdio, McpTransport.Sse },
            ConfigLocation = "通义灵码 个人设置 → MCP 服务",
            LocationHint = "IDE 内通义灵码面板 → 右上角头像 → 个人设置 → MCP 服务页面 → 添加",
            ConfigKind = AiConfigKind.JsonSnippet,
        },
        new AiClientInfo
        {
            Key = "zcode",
            Name = "ZCode",
            Vendor = "智谱 AI",
            Description = "智谱 GLM 官方适配的 AI 编程工具，支持 stdio / SSE / HTTP 三种 MCP 传输。",
            Transport = "stdio / SSE / HTTP",
            SupportedTransports = new() { McpTransport.Stdio, McpTransport.Sse, McpTransport.Http },
            ConfigLocation = "ZCode 设置 → MCP 服务器",
            LocationHint = "方式 1（推荐）：ZCode 设置 → MCP 服务器 → 新建，切换到「完整配置模式」粘贴下方片段\n" +
                           "方式 2：直接编辑配置文件\n" +
                           "  · 用户级：%USERPROFILE%\\.zcode\\cli\\config.json\n" +
                           "  · 工作区级：<项目>\\.zcode\\config.json\n" +
                           "（配置键 mcp.servers）",
            ConfigKind = AiConfigKind.JsonSnippet,
        },
    };

    /// <summary>
    /// 生成指定客户端 + 传输方式的配置文本（JSON 片段或完整文件，取决于 ConfigKind）。
    /// </summary>
    /// <param name="key">客户端 Key（claude/cursor/codebuddy/qoder/tongyi/zcode）。</param>
    /// <param name="transport">传输方式。客户端不支持的传输会被忽略，回退到它支持的第一个。</param>
    public static string GenerateConfig(string key, McpTransport transport)
    {
        // 路径转义：JSON 字符串里反斜杠要双写
        var exe = McpExePath.Replace("\\", "\\\\");
        var sse = DefaultSseUrl;
        var http = DefaultHttpUrl;

        return (key, transport) switch
        {
            // ============ Claude Desktop：只支持 stdio ============
            ("claude", _) => StdioFullFile(exe),

            // ============ Cursor：stdio 全文件 / SSE（URL 自动推断，先 HTTP 后退 SSE） ============
            ("cursor", McpTransport.Stdio) => StdioFullFile(exe),
            ("cursor", _) => "{\n" +
                             "  \"mcpServers\": {\n" +
                             "    \"tia-openness\": {\n" +
                             "      \"url\": \"" + sse + "\"\n" +
                             "    }\n" +
                             "  }\n" +
                             "}",

            // ============ CodeBuddy / 通义灵码：stdio 片段 / SSE（需显式 type） ============
            ("codebuddy", McpTransport.Stdio) => StdioSnippet(exe),
            ("codebuddy", _) => SseSnippet(sse),
            ("tongyi", McpTransport.Stdio) => StdioSnippet(exe),
            ("tongyi", _) => SseSnippet(sse),

            // ============ ZCode：stdio / SSE / HTTP 三种（都需显式 type） ============
            ("zcode", McpTransport.Stdio) => StdioSnippet(exe),
            ("zcode", McpTransport.Sse) => SseSnippet(sse),
            ("zcode", McpTransport.Http) => "{\n" +
                                            "  \"tia-openness\": {\n" +
                                            "    \"type\": \"http\",\n" +
                                            "    \"url\": \"" + http + "\"\n" +
                                            "  }\n" +
                                            "}",

            // ============ Qoder：表单填 URL（始终 SSE） ============
            ("qoder", _) => "URL：" + sse + "\n" +
                            "类型：SSE\n" +
                            "（在 Qoder 设置 → MCP → 添加 SSE 服务器，把上面 URL 粘进去）",
            _ => ""
        };
    }

    /// <summary>完整 JSON 文件：mcpServers + 单条 stdio server（Claude Desktop / Cursor 用）。</summary>
    private static string StdioFullFile(string exe) => "{\n" +
        "  \"mcpServers\": {\n" +
        "    \"tia-openness\": {\n" +
        "      \"command\": \"" + exe + "\"\n" +
        "    }\n" +
        "  }\n" +
        "}";

    /// <summary>单条 stdio server 片段（在 UI 里粘到 mcpServers 下；CodeBuddy/通义灵码/ZCode 用）。</summary>
    private static string StdioSnippet(string exe) => "{\n" +
        "  \"tia-openness\": {\n" +
        "    \"command\": \"" + exe + "\"\n" +
        "  }\n" +
        "}";

    /// <summary>单条 SSE server 片段（CodeBuddy/通义灵码/ZCode 用，需显式 type:"sse"）。</summary>
    private static string SseSnippet(string sse) => "{\n" +
        "  \"tia-openness\": {\n" +
        "    \"type\": \"sse\",\n" +
        "    \"url\": \"" + sse + "\"\n" +
        "  }\n" +
        "}";

    /// <summary>远程传输（SSE/HTTP）时追加的提示文字，VM 拼到 LocationHint 后面。</summary>
    public static string RemoteHint =>
        "⚠ 使用前请在枢途「设置」页启动 HTTP/SSE 服务器（默认端口 5180，如改过端口请相应修改 URL）";
}

/// <summary>AI 客户端信息（向导页展示用）。</summary>
public sealed class AiClientInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Description { get; set; } = "";
    public string Transport { get; set; } = "";
    /// <summary>该客户端支持的 MCP 传输方式（决定向导页是否显示传输选择器、有哪些选项）。</summary>
    public List<McpTransport> SupportedTransports { get; set; } = new() { McpTransport.Stdio };
    public string ConfigLocation { get; set; } = "";
    public string LocationHint { get; set; } = "";
    public AiConfigKind ConfigKind { get; set; }
}

/// <summary>配置呈现方式：完整 JSON 文件 / 单 server JSON 片段 / 表单字段。</summary>
public enum AiConfigKind
{
    /// <summary>完整 JSON 文件（直接覆盖写入配置文件，如 Claude Desktop）。</summary>
    FullJsonFile,
    /// <summary>单个 server 的 JSON 片段（在 UI 里粘贴到已有 mcpServers 下）。</summary>
    JsonSnippet,
    /// <summary>表单字段（在 UI 里填 URL/类型等，如 Qoder）。</summary>
    FormFields,
}
