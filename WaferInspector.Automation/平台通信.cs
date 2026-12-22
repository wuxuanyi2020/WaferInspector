using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Serilog;
namespace WaferInspector.Automation;

public record Request(long Id, string Command, double X = 0, double Y = 0, double Speed = 50);
public record Feedback(long Id, bool Homed, double X, double Y, string? Error = null);
public interface IStage : IDisposable
{
    Task<Feedback> SendAsync(string command, CancellationToken token, double x = 0, double y = 0, double speed = 50);
}

// 使用本机 TCP 的逐行 JSON 协议，一次只允许一条在途命令。
public sealed class TcpStage(int port, int timeoutMs = 3500) : IStage
{
    private readonly SemaphoreSlim _gate = new(1);
    private TcpClient? _client;
    private StreamReader? _reader;
    private long _id;

    public async Task<Feedback> SendAsync(string command, CancellationToken token, double x = 0, double y = 0, double speed = 50)
    {
        await _gate.WaitAsync(token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeoutMs);
        var ct = deadline.Token;
        var msg = new Request(++_id, command, x, y, speed);
        try
        {
            if (_client == null)
            {
                _client = new TcpClient { NoDelay = true };
                await _client.ConnectAsync(IPAddress.Loopback, port, ct);
                _reader = new StreamReader(_client.GetStream(), Encoding.UTF8);
            }
            Log.Information("请求 {RequestId} {Command} X={X} Y={Y}", msg.Id, command, x, y);
            var data = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg) + "\n");
            await _client.GetStream().WriteAsync(data, ct);
            string line = await _reader!.ReadLineAsync(ct) ?? throw new IOException("平台连接中断。");
            var reply = JsonSerializer.Deserialize<Feedback>(line) ?? throw new InvalidDataException("缺少反馈。");
            if (reply.Id != msg.Id) throw new IOException("应答编号不匹配。");
            if (reply.Error != null) throw new IOException(reply.Error);
            Log.Information("反馈 {RequestId} X={X} Y={Y}", reply.Id, reply.X, reply.Y);
            return reply;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Reset();
            throw new TimeoutException($"指令 {command} #{msg.Id} 超时，已丢弃连接，禁止盲目重发。");
        }
        catch { Reset(); throw; }
        finally { _gate.Release(); }
    }
    private void Reset()
    {
        _reader?.Dispose();
        _client?.Dispose();
        _reader = null;
        _client = null;
    }
    public void Dispose() { Reset(); _gate.Dispose(); }
}

// 每次新会话必须重新回零。只有到位后才返回 MOVE 的反馈。
public sealed class PlatformServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _exit = new();
    private readonly Task _server;
    private int _fault;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public void FailNext(bool delay) => Interlocked.Exchange(ref _fault, delay ? 2 : 1);
    public PlatformServer(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _server = Task.Run(() => ListenAsync(_exit.Token));
    }
    private async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(token);
                await ServeAsync(client, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or JsonException or SocketException)
            { Log.Warning("平台会话结束 {Message}", e.Message); }
        }
    }
    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        bool homed = false;
        double x = 0, y = 0;
        while (await reader.ReadLineAsync(token) is string line)
        {
            var q = JsonSerializer.Deserialize<Request>(line);
            if (q == null) return;
            var fault = Interlocked.Exchange(ref _fault, 0);
            if (fault == 1) return;
            if (fault == 2) await Task.Delay(4200, token);
            string? error = null;
            switch (q.Command)
            {
                case "HOME":
                    await Task.Delay(60, token);
                    homed = true; x = y = 0;
                    break;
                case "MOVE":
                    if (!homed) error = "轴未回零。";
                    else if (q.X is < 0 or > 300 || q.Y is < 0 or > 300 || q.Speed is < 1 or > 100)
                        error = "坐标或速度越界。";
                    else
                    {
                        // 并行双轴的虚拟耗时按较远轴计算，演示上限为一秒。
                        double travel = Math.Max(Math.Abs(x - q.X), Math.Abs(y - q.Y));
                        await Task.Delay((int)Math.Clamp(1000 * travel / q.Speed, 15, 1000), token);
                        x = q.X; y = q.Y;
                    }
                    break;
                case "STATUS": case "STOP": break;
                default: error = "不支持的命令。"; break;
            }
            var response = new Feedback(q.Id, homed, x, y, error);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response) + "\n"), token);
        }
    }
    public async ValueTask DisposeAsync()
    {
        await _exit.CancelAsync();
        _listener.Stop();
        await _server;
        _exit.Dispose();
    }
}

