using System.Diagnostics;
using System.Net;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WaferInspector.Grpc;

namespace WaferInspector.GrpcService;

// 管理双轴运动平台仿真状态与故障注入，每次新会话都必须重新回零。
public sealed class GrpcStageState
{
    private readonly SemaphoreSlim _gate = new(1);
    private string _activeSession = "";
    private bool _homed;
    private double _x;
    private double _y;
    private string _state = "Idle";
    private long _completedCommands;
    private int _fault; // 0 = 正常, 1 = 模拟断线, 2 = 模拟延迟超时

    public void FailNext(bool delay) => Interlocked.Exchange(ref _fault, delay ? 2 : 1);

    public (bool Homed, double X, double Y, string State, long Commands) Snapshot() =>
        (_homed, _x, _y, _state, Interlocked.Read(ref _completedCommands));

    public async Task<StageReply> ExecuteAsync(
        string command,
        long id,
        string sessionId,
        double targetX,
        double targetY,
        double speed,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        long start = Stopwatch.GetTimestamp();
        try
        {
            if (!string.IsNullOrEmpty(sessionId) && sessionId != _activeSession)
            {
                _activeSession = sessionId;
                _homed = false;
                _state = "NewSession";
            }

            int fault = Interlocked.Exchange(ref _fault, 0);
            if (fault == 1)
            {
                _homed = false;
                _activeSession = "";
                _state = "Fault";
                throw new RpcException(new Status(StatusCode.Unavailable, "gRPC 平台模拟断线。"));
            }
            if (fault == 2)
            {
                _state = "Delayed";
                await Task.Delay(4200, ct);
            }

            string error = "";
            switch (command)
            {
                case "HOME":
                    _state = "Homing";
                    await Task.Delay(60, ct);
                    _homed = true;
                    _x = 0;
                    _y = 0;
                    _state = "Ready";
                    break;
                case "MOVE":
                    if (!_homed) error = "轴未回零。";
                    else if (targetX is < 0 or > 300 || targetY is < 0 or > 300 || speed is < 1 or > 100)
                        error = "坐标或速度越界。";
                    else
                    {
                        _state = "Moving";
                        double travel = Math.Max(Math.Abs(_x - targetX), Math.Abs(_y - targetY));
                        await Task.Delay((int)Math.Clamp(1000 * travel / speed, 15, 1000), ct);
                        _x = targetX;
                        _y = targetY;
                        _state = "Ready";
                    }
                    break;
                case "STATUS":
                case "STOP":
                    _state = _homed ? "Ready" : "Idle";
                    break;
                default:
                    error = "不支持的命令。";
                    break;
            }

            Interlocked.Increment(ref _completedCommands);
            return new StageReply
            {
                Id = id,
                Homed = _homed,
                X = _x,
                Y = _y,
                Error = error,
                ServerElapsedMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2)
            };
        }
        finally
        {
            _gate.Release();
        }
    }
}

public sealed class StageGrpcServiceImpl(GrpcStageState state) : StageService.StageServiceBase
{
    public override Task<StageReply> GetStatus(StageCommandRequest request, ServerCallContext context) =>
        state.ExecuteAsync("STATUS", request.Id, request.SessionId, 0, 0, 50, context.CancellationToken);

    public override Task<StageReply> Home(StageCommandRequest request, ServerCallContext context) =>
        state.ExecuteAsync("HOME", request.Id, request.SessionId, 0, 0, 50, context.CancellationToken);

    public override Task<StageReply> Move(MoveRequest request, ServerCallContext context) =>
        state.ExecuteAsync("MOVE", request.Id, request.SessionId, request.X, request.Y, request.Speed, context.CancellationToken);

    public override Task<StageReply> Stop(StageCommandRequest request, ServerCallContext context) =>
        state.ExecuteAsync("STOP", request.Id, request.SessionId, 0, 0, 50, context.CancellationToken);

    public override Task<StageReply> InjectFault(FaultRequest request, ServerCallContext context)
    {
        state.FailNext(request.Delay);
        var snap = state.Snapshot();
        return Task.FromResult(new StageReply { Id = 0, Homed = snap.Homed, X = snap.X, Y = snap.Y, Error = "" });
    }

    public override async Task StreamTelemetry(
        TelemetryRequest request,
        IServerStreamWriter<TelemetryReply> responseStream,
        ServerCallContext context)
    {
        int interval = Math.Clamp(request.IntervalMs <= 0 ? 250 : request.IntervalMs, 50, 2000);
        while (!context.CancellationToken.IsCancellationRequested)
        {
            var snap = state.Snapshot();
            await responseStream.WriteAsync(new TelemetryReply
            {
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Homed = snap.Homed,
                X = snap.X,
                Y = snap.Y,
                State = snap.State,
                CompletedCommands = snap.Commands
            }, context.CancellationToken);
            await Task.Delay(interval, context.CancellationToken);
        }
    }
}

// 可嵌入桌面端/测试，也可作为独立进程运行的 HTTP/2 gRPC 设备通信宿主。
public sealed class GrpcStageHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly GrpcStageState _state;

    public int Port { get; }
    public string Address => $"http://127.0.0.1:{Port}";

    private GrpcStageHost(WebApplication app, GrpcStageState state, int port)
    {
        _app = app;
        _state = state;
        Port = port;
    }

    public void FailNext(bool delay) => _state.FailNext(delay);

    public static async Task<GrpcStageHost> StartAsync(int port = 0, CancellationToken ct = default)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
            });
        });

        var state = new GrpcStageState();
        builder.Services.AddSingleton(state);
        builder.Services.AddGrpc();

        var app = builder.Build();
        app.MapGrpcService<StageGrpcServiceImpl>();
        await app.StartAsync(ct);

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        int actualPort = port;
        if (addresses != null && addresses.Count > 0)
        {
            var uri = new Uri(addresses.First());
            actualPort = uri.Port;
        }

        return new GrpcStageHost(app, state, actualPort);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
