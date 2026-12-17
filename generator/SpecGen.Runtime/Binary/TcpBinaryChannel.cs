using System.Net.Sockets;
using System.Text;

namespace SpecGen.Runtime;

/// <summary>TCP 바이너리 채널 옵션.</summary>
public sealed class TcpBinaryChannelOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; }
    /// <summary>재연결 대기 시간 — 연결 끊김 후 이 간격으로 재시도한다 (update_1.md §2 자동 재연결).</summary>
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>수신 버퍼 크기.</summary>
    public int ReadBufferSize { get; init; } = 4096;
}

/// <summary>
/// 스펙 binaryProtocol 기반 Raw TCP 채널 (update_1.md §2).
/// - 스티키패킷/파편화: BinaryFrameCodec.DecodeStream의 pending 버퍼로 재조립
/// - CHK 불일치·미정의 MSG_ID는 ErrorOccurred로 관측 후 해당 프레임만 폐기 (채널은 유지)
/// - 자동 재연결: 연결 끊김 시 ReconnectDelay 간격으로 재시도 (cancellation까지)
/// </summary>
public sealed class TcpBinaryChannel : IAsyncDisposable
{
    private readonly BinaryFrameCodec _codec;
    private readonly TcpBinaryChannelOptions _options;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;
    private TcpClient? _client;
    private byte[] _pending = [];

    public TcpBinaryChannel(BinaryFrameCodec codec, TcpBinaryChannelOptions options)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>완전히 디코드된 프레임.</summary>
    public event Action<DecodedFrame>? FrameReceived;

    /// <summary>CHK 불일치·미정의 MSG_ID 등 프로토콜 오류 — 프레임 단위로 격리된다.</summary>
    public event Action<Exception>? ProtocolError;

    /// <summary>연결 상태 변화 (true=연결됨).</summary>
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected => _client?.Connected ?? false;

    /// <summary>연결하고 수신 루프를 시작한다. 재연결은 백그라운드에서 계속 시도된다.</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>메시지를 스펙 프레임으로 인코딩해 전송한다.</summary>
    public async Task SendAsync(string messageName, IReadOnlyDictionary<string, object?> fieldValues, CancellationToken ct = default)
    {
        var frame = _codec.Encode(messageName, fieldValues);
        if (_client is not { Connected: true } || _client.Client is not { } socket)
            throw new RuntimeTransportException(RuntimeFailureKind.Transient, "TCP 채널이 연결되어 있지 않습니다");

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(frame, SocketFlags.None, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                ConnectionChanged?.Invoke(false);
                _client = new TcpClient();
                await _client.ConnectAsync(_options.Host, _options.Port, ct).ConfigureAwait(false);
                ConnectionChanged?.Invoke(true);

                var stream = _client.GetStream();
                var readBuffer = new byte[_options.ReadBufferSize];

                while (!ct.IsCancellationRequested && _client.Connected)
                {
                    var read = await stream.ReadAsync(readBuffer, ct).ConfigureAwait(false);
                    if (read == 0)
                        throw new SocketException((int)SocketError.ConnectionReset); // 정상 종료도 재연결 대상

                    foreach (var frame in _codec.DecodeStream(readBuffer.AsSpan(0, read), ref _pending))
                        FrameReceived?.Invoke(frame);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break; // 정상 종료
            }
            catch (Exception ex) when (ex is FrameChecksumException or UnknownMessageException or FrameSyncException)
            {
                ProtocolError?.Invoke(ex); // 프레임 단위 오류 — 채널 유지
            }
            catch (Exception ex)
            {
                ProtocolError?.Invoke(new RuntimeTransportException(RuntimeFailureKind.Transient, $"TCP 수신 오류: {ex.Message}", ex));
            }
            finally
            {
                ConnectionChanged?.Invoke(false);
                try { _client?.Dispose(); } catch { }
                _client = null;
            }

            if (ct.IsCancellationRequested) break;
            try { await Task.Delay(_options.ReconnectDelay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            _cts.Dispose();
        }
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.ConfigureAwait(false); } catch { }
        }
        _client?.Dispose();
        _sendLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
