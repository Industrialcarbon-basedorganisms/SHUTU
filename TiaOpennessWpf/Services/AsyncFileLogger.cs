using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TiaOpennessWpf.Services;

/// <summary>
/// 后台批量日志写入器：用生产者-消费者队列解耦「追加日志」与「落盘」，
/// 避免每次日志都同步执行 File.AppendAllText 阻塞调用线程（尤其 UI 线程）。
/// 调用方只需 <see cref="Enqueue"/>（非阻塞，瞬时返回）；后台单线程按批写入并 flush。
/// 单条大响应（如 MCP 返回 200 行）现在只产生一次磁盘写，而非 N 次。
/// 支持跨午夜自动切换到新日期的文件。
/// </summary>
public sealed class AsyncFileLogger : IDisposable
{
    private readonly BlockingCollection<string> _queue = new(new ConcurrentQueue<string>());
    private readonly Thread _worker;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _directory;
    private readonly string _filePrefix;
    private volatile bool _disposed;

    /// <param name="directory">日志文件所在目录。</param>
    /// <param name="filePrefix">文件名前缀（如 "operation_"），实际文件名为 前缀+yyyy-MM-dd+".log"。</param>
    public AsyncFileLogger(string directory, string filePrefix)
    {
        _directory = directory;
        _filePrefix = filePrefix;
        try { Directory.CreateDirectory(directory); } catch { }
        // 后台线程：进程退出时不阻塞。IsBackground=true 确保应用关闭时不会被挂起。
        _worker = new Thread(ConsumeLoop) { IsBackground = true, Name = "AsyncFileLogger" };
        _worker.Start();
    }

    /// <summary>当前日期对应的文件完整路径。</summary>
    private string CurrentFilePath() =>
        Path.Combine(_directory, _filePrefix + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log");

    /// <summary>非阻塞地把一行日志投递到写入队列。 Dispose 后直接丢弃。</summary>
    public void Enqueue(string line)
    {
        if (_disposed) return;
        // CompleteAdding/Dispose 与 Add 之间可能存在竞态，用 try/catch 防止退出阶段异常冒泡。
        try { _queue.Add(line); } catch (InvalidOperationException) { /* 队列已完成/已释放，丢弃 */ }
    }

    private void ConsumeLoop()
    {
        // 批量攒行：每轮从队列取一批一次性写入，减少磁盘 IO 次数与文件句柄开关。
        var batch = new List<string>(64);
        string currentPath = CurrentFilePath();
        StreamWriter? writer = null;
        try
        {
            OpenWriter(ref writer, currentPath);
            while (!_cts.IsCancellationRequested)
            {
                batch.Clear();
                // 使用 CancellationToken 版本的 TryTake：Dispose 时 Cancel() 能立刻唤醒阻塞中的 Take。
                if (_queue.TryTake(out var first, Timeout.Infinite, _cts.Token))
                {
                    batch.Add(first);
                    while (batch.Count < 256 && _queue.TryTake(out var more, 0))
                        batch.Add(more);
                }
                if (batch.Count == 0) continue;

                // 跨午夜检测：日期变化时关闭旧 writer、按新日期打开。
                var newPath = CurrentFilePath();
                if (newPath != currentPath)
                {
                    writer?.Flush();
                    writer?.Dispose();
                    currentPath = newPath;
                    OpenWriter(ref writer, currentPath);
                }

                for (int i = 0; i < batch.Count; i++)
                    writer.WriteLine(batch[i]);
                writer.Flush();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常关闭：CancellationToken 触发导致 TryTake 中断。
        }
        catch (Exception ex)
        {
            // 后台线程异常不能影响主进程；输出到 Trace 便于排障。
            Trace.TraceError($"[AsyncFileLogger] 写入异常: {ex}");
        }
        finally
        {
            // 尽可能把已取出的剩余批次写入磁盘再退出。
            try { writer?.Flush(); writer?.Dispose(); } catch { }
        }
    }

    private static void OpenWriter(ref StreamWriter? writer, string path)
    {
        // append=true，文件不存在则创建。用 UTF-8（无 BOM，与历史一致）。
        writer = new StreamWriter(path, append: true) { AutoFlush = false };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 先 Cancel 唤醒阻塞在 TryTake 的 worker 线程，再 CompletingAdding 通知不会有新数据。
        _cts.Cancel();
        _queue.CompleteAdding();
        // 给后台线程一点时间把已入队的尾包写完（最多 2 秒）。
        _worker.Join(2000);
        _cts.Dispose();
        _queue.Dispose();
    }
}
