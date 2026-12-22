using Grpc.Core;
using Grpc.Net.Client;
using Serilog;
using System.Runtime.CompilerServices;
using WaferInspector.Grpc;

namespace WaferInspector.Automation;

public record StageTelemetry(
    long TimestampMs,
    bool Homed,
    double X,
    double Y,
    string State,
    long CompletedCommands);

// 基于 HTTP/2 gRPC 的独立设备通信客户端，与 TcpStage 共用 IStage 抽象接口。
public sealed class GrpcStage : IStage
{
    private readonly string _address;
    private readonly int _timeoutMs;
    private readonly SemaphoreSlim _gate = new(1);
    private GrpcChannel? _channel;
    private StageService.StageServiceClient? _client;
    private string _sessionId = Guid.NewGuid().ToString("N");
    private long _id;

    public string Address => _address;

    public GrpcStage(string address, int timeoutMs = 3500)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        _address = address;
        _timeoutMs = timeoutMs;
    }

    public GrpcStage(int port, int timeoutMs = 3500)
        : this($"http://127.0.0.1:{port}", timeoutMs)
    {
    }

    private StageService.StageServiceClient EnsureClient()
    {
        if (_client == null)
        {
            _channel = GrpcChannel.ForAddress(_address);
            _client = new StageService.StageServiceClient(_channel);
            _sessionId = Guid.NewGuid().ToString("N");
        }
        return _client;
    }

    public async Task<Feedback> SendAsync(string command, CancellationToken token, double x = 0, double y = 0, double speed = 50)
    {
        await _gate.WaitAsync(token);
        long id = ++_id;
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(_timeoutMs);
        try
        {
            var client = EnsureClient();
            Log.Information("gRPC 请求 {RequestId} {Command} X={X} Y={Y}", id, command, x, y);

            StageReply reply = command switch
            {
                "STATUS" => await client.GetStatusAsync(
                    new StageCommandRequest { Id = id, SessionId = _sessionId },
                    deadline: deadline, cancellationToken: token),
                "HOME" => await client.HomeAsync(
                    new StageCommandRequest { Id = id, SessionId = _sessionId },
                    deadline: deadline, cancellationToken: token),
                "MOVE" => await client.MoveAsync(
                    new MoveRequest { Id = id, SessionId = _sessionId, X = x, Y = y, Speed = speed },
                    deadline: deadline, cancellationToken: token),
                "STOP" => await client.StopAsync(
                    new StageCommandRequest { Id = id, SessionId = _sessionId },
                    deadline: deadline, cancellationToken: token),
                _ => throw new IOException($"gRPC 不支持的命令：{command}")
            };

            if (reply.Id != id) throw new IOException("gRPC 应答编号不匹配。");
            if (!string.IsNullOrEmpty(reply.Error)) throw new IOException(reply.Error);

            Log.Information("gRPC 反馈 {RequestId} X={X} Y={Y} ServerMs={Ms}", reply.Id, reply.X, reply.Y, reply.ServerElapsedMs);
            return new Feedback(reply.Id, reply.Homed, reply.X, reply.Y, null);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.DeadlineExceeded)
        {
            Reset();
            throw new TimeoutException($"gRPC 指令 {command} #{id} 超时，已丢弃会话，禁止盲目重发。", ex);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && token.IsCancellationRequested)
        {
            Reset();
            throw new OperationCanceledException("gRPC 请求已取消。", ex, token);
        }
        catch (RpcException ex)
        {
            Reset();
            throw new IOException($"gRPC 通信异常 ({ex.StatusCode}): {ex.Status.Detail}", ex);
        }
        catch
        {
            Reset();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task InjectFaultAsync(bool delay, CancellationToken token = default)
    {
        var client = EnsureClient();
        await client.InjectFaultAsync(
            new FaultRequest { Delay = delay },
            deadline: DateTime.UtcNow.AddMilliseconds(_timeoutMs),
            cancellationToken: token);
    }

    public async IAsyncEnumerable<StageTelemetry> StreamTelemetryAsync(
        int intervalMs = 200,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        var client = EnsureClient();
        using var call = client.StreamTelemetry(
            new TelemetryRequest { IntervalMs = Math.Clamp(intervalMs, 50, 2000) },
            cancellationToken: token);

        await foreach (var item in call.ResponseStream.ReadAllAsync(token))
        {
            yield return new StageTelemetry(
                item.TimestampMs,
                item.Homed,
                item.X,
                item.Y,
                item.State,
                item.CompletedCommands);
        }
    }

    private void Reset()
    {
        _channel?.Dispose();
        _channel = null;
        _client = null;
    }

    public void Dispose()
    {
        Reset();
        _gate.Dispose();
    }
}
