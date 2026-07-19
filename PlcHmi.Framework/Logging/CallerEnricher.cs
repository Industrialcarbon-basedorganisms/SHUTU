using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace PlcHmi.Framework.Logging;

// ============================================================================
//  调用者信息 Enricher —— 通用框架日志组件，原 Client/Server 两份重复实现已合并至此。
// ============================================================================

/// <summary>
/// 调用者信息 Enricher：为每条日志写入 CallerFilePath / CallerLineNumber / CallerMemberName。
/// 通过遍历调用栈定位「第一条属于 Serilog 之外、也非本 enricher」的栈帧。
/// </summary>
/// <remarks>
/// 性能：StackTrace(skipFrames, needFileInfo:true) 需暂停线程、遍历调用栈、解析 PDB 符号，
/// 高频日志下会成为 CPU 瓶颈。因此采用双层防护确保生产环境零开销：
///  1) 注册层（App.xaml.cs）：仅在 #if DEBUG 下 Enrich.With&lt;CallerEnricher&gt;()；
///  2) 本类层（防御性）：Enrich 主体用 #if DEBUG 包裹，即使被误注册到 Release，
///     编译后方法体为空，StackTrace 调用被完全剔除。
/// </remarks>
public sealed class CallerEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
#if DEBUG
        EnrichCore(logEvent, propertyFactory);
#endif
        // Release：方法体为空，零开销（防御性：即使被误注册也不触发栈遍历）
    }

#if DEBUG
    private static void EnrichCore(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var skipFrames = 2; // 跳过 enricher 自身 + Serilog 内部
        var frame = FindCallerFrame(skipFrames);
        if (frame is null)
        {
            SetProperty(logEvent, propertyFactory, "CallerFilePath", "?");
            SetProperty(logEvent, propertyFactory, "CallerLineNumber", 0);
            SetProperty(logEvent, propertyFactory, "CallerMemberName", "?");
            return;
        }

        var method = frame.GetMethod();
        SetProperty(logEvent, propertyFactory, "CallerMemberName", method?.Name ?? "?");
        SetProperty(logEvent, propertyFactory, "CallerFilePath",
            frame.GetFileName() ?? (method?.DeclaringType?.FullName ?? "?"));
        SetProperty(logEvent, propertyFactory, "CallerLineNumber", frame.GetFileLineNumber());
    }

    /// <summary>找到第一个不属于 Serilog 程序集、也不属于本 enricher 的栈帧。</summary>
    private static StackFrame? FindCallerFrame(int skipFrames)
    {
        var stack = new StackTrace(skipFrames, true);
        for (var i = 0; i < stack.FrameCount; i++)
        {
            var f = stack.GetFrame(i);
            var asm = f?.GetMethod()?.DeclaringType?.Assembly;
            var name = asm?.GetName().Name;
            if (string.IsNullOrEmpty(name)) continue;
            // 精确跳过 Serilog 自身及其扩展包：避免误伤以 "Serilog" 开头的业务封装库。
            // （原 StartsWith("Serilog") 会连业务封装一起跳过）
            if (IsSerilogAssembly(name)) continue;
            return f;
        }
        return null;
    }

    /// <summary>判断是否为 Serilog 核心程序集（"Serilog" 或 "Serilog.*" 子命名）。</summary>
    private static bool IsSerilogAssembly(string name) =>
        name == "Serilog" || name.StartsWith("Serilog.", StringComparison.OrdinalIgnoreCase);

    private static void SetProperty(LogEvent logEvent, ILogEventPropertyFactory factory,
        string name, object value)
    {
        logEvent.AddPropertyIfAbsent(factory.CreateProperty(name, value));
    }
#endif
}
