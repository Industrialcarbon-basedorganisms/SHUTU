using System.Diagnostics;
using S7.Net;
using Serilog;
using PlcHmi.Framework.Runtime;

namespace PlcHmi.Net.Plc;

/// <summary>
/// 基于 S7netplus 的 PLC 服务实现。
/// 设计要点：
///  1) 读写双通道：两个独立 Plc 连接，避免读写互相阻塞（高吞吐写入不拖累轮询读取）。
///  2) 事件驱动轮询：后台循环按 PollIntervalMs 读 DB 块，触发 DataReceived 事件供订阅。
///  3) 指数退避重连：通信异常自动重连，间隔 1s→2→4→…→30s 封顶，永不放弃。
///  4) 优雅取消：CancellationToken 贯穿，断开时干净退出。
/// 可靠性（修复要点）：
///  5) 首次连接失败不致命：ConnectAsync 捕获 OpenChannels 异常，交给 PollLoop 重连，
///     现场 PLC 未上电时服务器仍可启动（与设计文档「永不放弃」一致）。
///  6) 重连与读写解耦：用 _connectionLock 串行化「打开/关闭通道」与「使用通道句柄」。
///     读写方法在锁内捕获本地句柄引用，避免重连把 _writer/_reader 置 null 时的竞态。
///  7) 防多 PollLoop：_loopRunning 标志守卫，ConnectAsync 可重入。
/// </summary>
public sealed class S7PlcService : IPlcService
{
    private readonly PlcConnectionOptions _options;
    private readonly ILogger _logger;
    // S7 大端编解码器（写路径用它把 double/string 编码为大端字节）。
    private readonly IPlcValueCodec _codec = S7BigEndianCodec.Instance;

    private S7.Net.Plc? _reader;            // 专用读连接（轮询）
    private S7.Net.Plc? _writer;            // 专用写连接
    private CancellationTokenSource? _loopCts;
    private Task? _pollLoopTask;
    private readonly SemaphoreSlim _writeLock = new(1, 1);       // 写连接串行化（多写者互斥）
    private readonly SemaphoreSlim _connectionLock = new(1, 1);  // 通道句柄切换与读写互斥
    private int _loopRunning;   // 0=空闲，1=PollLoop 在跑（Interlocked 守卫，防多循环）

    private int _reconnectAttempt;
    private int _disposed;

    public S7PlcService(PlcConnectionOptions options, ILogger logger)
    {
        _options = options;
        _logger = logger.ForContext<S7PlcService>();
    }

    public bool IsConnected
    {
        get
        {
            if (_disposed == 1) return false;
            // 读连接在线即视为整体在线（轮询路径）
            var r = _reader;
            return r is not null && r.IsConnected;
        }
    }

    public event EventHandler<PlcConnectionEventArgs>? ConnectionChanged;
    public event EventHandler<PlcDataReceivedEventArgs>? DataReceived;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));

        // 建立新的取消令牌（支持 Disconnect 后重新 Connect）
        _loopCts?.Cancel();
        _loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _loopCts.Token;

        _logger.Information("正在连接 PLC {Ip}:{Port} (CPU={Cpu}, Rack={Rack}, Slot={Slot})",
            _options.IpAddress, _options.Port, _options.CpuType, _options.Rack, _options.Slot);

        // 首次打开通道：失败不致命，交给后台重连。这样现场 PLC 未上电时服务器仍能启动。
        try
        {
            await OpenChannelsAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "PLC 首次连接失败，将进入后台重连（服务器继续启动）");
            RaiseConnectionChanged(false, ex.Message);
        }

        // 启动轮询后台任务（幂等：已存在则不重复启动）
        if (Interlocked.CompareExchange(ref _loopRunning, 1, 0) == 0)
            _pollLoopTask = Task.Run(() => PollLoopAsync(token), token);
    }

    public async Task DisconnectAsync()
    {
        _loopCts?.Cancel();
        try { if (_pollLoopTask is not null) await _pollLoopTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* 预期 */ }
        catch (Exception ex) { _logger.Warning(ex, "轮询任务退出异常"); }
        Interlocked.Exchange(ref _loopRunning, 0);

        await CloseChannelsAsync().ConfigureAwait(false);
        RaiseConnectionChanged(false, "主动断开");
    }

    public async Task<byte[]> ReadBytesAsync(int dbNumber, int startByte, int count, CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));
        // 在通道锁内捕获本地句柄，避免重连置 null 的竞态
        await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var plc = _reader ?? throw new InvalidOperationException("PLC 未连接");
            return await plc.ReadBytesAsync(DataType.DataBlock, dbNumber, startByte, count, ct)
                .ConfigureAwait(false);
        }
        finally { _connectionLock.Release(); }
    }

    public async Task WriteNumberAsync(int dbNumber, int byteOffset, VariableType type, double value, CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));
        var size = _codec.SizeOf(type);
        if (size <= 0)
            throw new ArgumentException($"类型 {type} 不是可写的数值类型", nameof(type));

        // 用 codec 编码为大端字节后写入（S7netplus WriteAsync 接受 byte[]）
        var bytes = new byte[size];
        _codec.WriteNumber(type, bytes, value);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 双锁顺序固定（writeLock → connectionLock），避免死锁
            await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var plc = _writer ?? throw new InvalidOperationException("PLC 未连接");
                // S7netplus 0.20 的 byte[] 写重载无 CancellationToken 重载，用同步等待 + WriteTimeout 兜底
                ct.ThrowIfCancellationRequested();
                await plc.WriteAsync(DataType.DataBlock, dbNumber, byteOffset, bytes).ConfigureAwait(false);
            }
            finally { _connectionLock.Release(); }
        }
        finally { _writeLock.Release(); }
    }

    public async Task WriteStringAsync(int dbNumber, int byteOffset, VariableType type, ReadOnlyMemory<char> value, CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));
        // 按字符串类型选择缓冲区大小：WString 每字符 2 字节 + 4B 头，String 每字符 1 字节 + 2B 头。
        const int StringRegionMax = 256;
        const int WStringRegionMax = 512;   // 254 字符 × 2 + 4B 头
        var region = new byte[type == VariableType.WString ? WStringRegionMax : StringRegionMax];
        _codec.WriteString(type, region, value.Span);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var plc = _writer ?? throw new InvalidOperationException("PLC 未连接");
                ct.ThrowIfCancellationRequested();
                await plc.WriteAsync(DataType.DataBlock, dbNumber, byteOffset, region).ConfigureAwait(false);
            }
            finally { _connectionLock.Release(); }
        }
        finally { _writeLock.Release(); }
    }

    public async Task WriteBitAsync(int dbNumber, int startByte, int bit, bool value, CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var plc = _writer ?? throw new InvalidOperationException("PLC 未连接");
                await plc.WriteBitAsync(DataType.DataBlock, dbNumber, startByte, bit, value, ct)
                    .ConfigureAwait(false);
            }
            finally { _connectionLock.Release(); }
        }
        finally { _writeLock.Release(); }
    }

    public async Task WriteBitsAsync(int dbNumber, IReadOnlyList<(int byteOffset, int bit, bool value)> writes, CancellationToken ct = default)
    {
        if (_disposed == 1) throw new ObjectDisposedException(nameof(S7PlcService));
        if (writes is null || writes.Count == 0) return;
        // 单次写锁持有全部批量写，避免多次 WriteBitAsync 的反复锁竞争。
        // S7netplus 无原生批量位写，逐位写但共享一次锁获取；按 byteOffset 排序提升缓存局部性。
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var plc = _writer ?? throw new InvalidOperationException("PLC 未连接");
                foreach (var (byteOffset, bit, value) in writes)
                {
                    ct.ThrowIfCancellationRequested();
                    await plc.WriteBitAsync(DataType.DataBlock, dbNumber, byteOffset, bit, value, ct)
                        .ConfigureAwait(false);
                }
            }
            finally { _connectionLock.Release(); }
        }
        finally { _writeLock.Release(); }
    }

    // ---------- 内部：轮询 + 重连 ----------

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // 仅在锁内捕获本地句柄引用，释放锁后再做网络 IO。
                // 关键：读 IO（可能持续到 ReadTimeoutMs=3s）不持 connectionLock，
                // 否则会阻塞所有写（阀门/控制位下发），违反工业控制实时性要求。
                // 重连 CloseChannels 时旧句柄被 Close，正在读的会抛异常 → catch → 重连（自愈）。
                S7.Net.Plc? reader;
                await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
                try { reader = _reader; }
                finally { _connectionLock.Release(); }

                if (reader is null || !reader.IsConnected)
                {
                    await ReconnectAsync(ct).ConfigureAwait(false);
                    continue;
                }

                var sw = ValueStopwatch.StartNew();
                // 用本地句柄读（锁外）。若期间发生重连，reader 被关闭 → 抛异常 → catch 重连
                byte[] bytes = await reader.ReadBytesAsync(
                    DataType.DataBlock, _options.HmiDbNumber, 0, _options.HmiDbByteCount, ct)
                    .ConfigureAwait(false);

                _reconnectAttempt = 0; // 成功一次即重置退避
                DataReceived?.Invoke(this, new PlcDataReceivedEventArgs
                {
                    RawBytes = bytes,
                    DbNumber = _options.HmiDbNumber,
                });

                var elapsed = sw.GetElapsedTime().TotalMilliseconds;
                var delay = _options.PollIntervalMs - (int)elapsed;
                if (delay > 0) await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.Warning(ex, "PLC 读取异常，准备重连");
                RaiseConnectionChanged(false, ex.Message);
                await ReconnectAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ReconnectAsync(CancellationToken ct)
    {
        var backoff = CalculateBackoff(_reconnectAttempt++);
        _logger.Information("PLC 重连中（第 {Attempt} 次，{Backoff}ms 后）", _reconnectAttempt, backoff);
        try { await Task.Delay(backoff, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        try
        {
            await CloseChannelsAsync().ConfigureAwait(false);
            await OpenChannelsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning(ex, "PLC 重连失败");
            RaiseConnectionChanged(false, ex.Message);
        }
    }

    /// <summary>打开读写双通道。在 _connectionLock 内执行，确保句柄切换与读写互斥。</summary>
    private async Task OpenChannelsAsync(CancellationToken ct)
    {
        await _connectionLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 复式连接：先关旧的再建新的，避免句柄泄漏
            try { _reader?.Close(); } catch { }
            try { _writer?.Close(); } catch { }

            var reader = CreatePlc();
            var writer = CreatePlc();
            await reader.OpenAsync(ct).ConfigureAwait(false);
            await writer.OpenAsync(ct).ConfigureAwait(false);
            _reader = reader;
            _writer = writer;
            _logger.Information("PLC 连接成功（读写双通道已建立）");
            RaiseConnectionChanged(true, null);
        }
        finally { _connectionLock.Release(); }
    }

    /// <summary>关闭并清空读写通道句柄。在 _connectionLock 内执行，确保与读写互斥。</summary>
    private async Task CloseChannelsAsync()
    {
        await _connectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            try { _reader?.Close(); } catch { /* 忽略 */ }
            try { _writer?.Close(); } catch { /* 忽略 */ }
            _reader = null;
            _writer = null;
        }
        finally { _connectionLock.Release(); }
    }

    private S7.Net.Plc CreatePlc()
    {
        var plc = new S7.Net.Plc(_options.CpuType, _options.IpAddress, _options.Rack, _options.Slot)
        {
            ReadTimeout = _options.ReadTimeoutMs,
            WriteTimeout = _options.WriteTimeoutMs,
        };
        return plc;
    }

    private int CalculateBackoff(int attempt)
    {
        // 指数退避：base * 2^attempt，封顶 MaxMs
        var v = (long)_options.ReconnectBaseMs * (1L << Math.Min(attempt, 15));
        return (int)Math.Min(v, _options.ReconnectMaxMs);
    }

    private void RaiseConnectionChanged(bool connected, string? reason)
        => ConnectionChanged?.Invoke(this, new PlcConnectionEventArgs { IsConnected = connected, Reason = reason });

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await DisconnectAsync().ConfigureAwait(false);
        _writeLock.Dispose();
        _connectionLock.Dispose();
    }

    /// <summary>轻量计时器（避免 Stopwatch 分配）。</summary>
    private readonly struct ValueStopwatch
    {
        private readonly long _start;
        private ValueStopwatch(long start) => _start = start;
        public static ValueStopwatch StartNew() => new(Stopwatch.GetTimestamp());
        public TimeSpan GetElapsedTime() => TimeSpan.FromTicks(
            (long)((Stopwatch.GetTimestamp() - _start) * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
    }
}
