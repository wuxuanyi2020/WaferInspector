using WaferInspector.Automation;
using WaferInspector.Core;
using Microsoft.Data.Sqlite;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
namespace WaferInspector.Tests;

public class AutomationTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wafer-tests-").FullName;
    readonly Settings cfg = new(new Recipe("演示,001", 100, 5, 5, 0.1, 1));
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void SnakeOrder_HasUniquePositions()
    {
        var route = cfg.Route().ToList();
        Assert.Equal(25, route.Select(p => (p.Row, p.Column)).Distinct().Count());
        Assert.Equal([0, 1, 2, 3, 4, 4, 3, 2, 1, 0], route.Take(10).Select(p => p.Column));
    }

    [Fact]
    public void Recipe_RoundTripAndInvalidInput()
    {
        using var db = new Journal(_dir);
        db.Save(cfg);
        Assert.Equal(cfg.Recipe.StepMm, db.Load().Recipe.StepMm);
        Assert.Throws<ArgumentException>(() => db.Save(cfg with { Threshold = 256 }));
        Assert.Equal(180, db.Load().Threshold);
        File.WriteAllText(Path.Combine(_dir, "recipe.json"), "{");
        Assert.Throws<JsonException>(() => db.Load());
    }

    [Fact]
    public async Task TenBatches_TraceImagesAndCsv()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        var runner = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(cfg, default));
        await stage.SendAsync("HOME", default);
        for (int i = 0; i < 10; i++)
        {
            string run = await runner.RunAsync(cfg, default);
            var data = db.Read(run);
            Assert.Equal(25, data.Count);
            Assert.Equal([3, 12, 22], data.Where(r => !r.Ok).Select(r => r.Site.Number));
            Assert.All(data, r => Assert.Equal(4096, r.Image.Length));
            Assert.Throws<SqliteException>(() => db.Add(run, data[0]));
        }
        var batches = db.Find(cfg.Recipe.LotId);
        Assert.Equal(10, batches.Count);
        Assert.All(batches, b => Assert.Equal("完成", b.State));
        string file = Path.Combine(_dir, "results.csv");
        db.Export(batches[0], file);
        Assert.Equal(26, File.ReadAllLines(file).Length);
        Assert.Contains("\"演示,001\"", File.ReadAllText(file));
        using var reopened = new Journal(_dir);
        Assert.Equal(10, reopened.Find().Count);
        var events = reopened.Events();
        Assert.Equal(10, events.Count(s => s.Contains("BatchStart")));
        Assert.Equal(10, events.Count(s => s.Contains("BatchEnd")));
        Assert.Single(events, s => s.Contains("Alarm") && s.Contains("回零"));
    }

    [Fact]
    public async Task PauseResumeAndDuplicateStart()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        await stage.SendAsync("HOME", default);
        var scan = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        var hit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scan.Measured += r => { if (r.Site.Number == 8) { scan.Pause(); hit.TrySetResult(); } };
        var run = scan.RunAsync(cfg, default);
        await hit.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scan.RunAsync(cfg, default));
        Assert.False(run.IsCompleted);
        scan.Resume();
        var rows = db.Read(await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(Enumerable.Range(1, 25), rows.Select(r => r.Site.Number));
    }

    [Fact]
    public async Task CancelAtFiveStopsBeforeSix()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        using var cts = new CancellationTokenSource();
        await stage.SendAsync("HOME", default);
        var scan = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        scan.Measured += r => { if (r.Site.Number == 5) { scan.Pause(); cts.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.RunAsync(cfg, cts.Token));
        var batch = Assert.Single(db.Find());
        Assert.Equal("已停止", batch.State);
        Assert.Equal(5, db.Read(batch.Id).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommunicationFault_DiscardsConnection(bool delay)
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port, 350);
        await stage.SendAsync("HOME", default);
        server.FailNext(delay);
        if (delay) await Assert.ThrowsAsync<TimeoutException>(() => stage.SendAsync("STATUS", default));
        else
        {
            await Assert.ThrowsAnyAsync<IOException>(() => stage.SendAsync("STATUS", default));
            Assert.False((await stage.SendAsync("STATUS", default)).Homed);
        }
    }

    [Fact]
    public async Task SplitAndJoinedLinesArePairedById()
    {
        await using var server = new PlatformServer();
        using var socket = new TcpClient();
        await socket.ConnectAsync("127.0.0.1", server.Port);
        var stream = socket.GetStream();
        using var input = new StreamReader(stream);
        byte[] frames = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, 3).Select(i => JsonSerializer.Serialize(new Request(i, "STATUS")) + "\n")));
        await stream.WriteAsync(frames.AsMemory(0, 4));
        await stream.WriteAsync(frames.AsMemory(4));
        for (int i = 1; i <= 3; i++)
            Assert.Equal(i, JsonSerializer.Deserialize<Feedback>((await input.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!)!.Id);
    }

    sealed class BrokenCamera : ICamera
    {
        public Task<byte[]> CaptureAsync(Site site, double ms, CancellationToken token) => throw new IOException("模拟取图失败");
    }

    [Fact]
    public async Task CameraFailure_LightOffAndAlarmStored()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        await stage.SendAsync("HOME", default);
        var vision = new Inspection(new BrokenCamera());
        var scan = new ScanRunner(stage, db, vision);
        await Assert.ThrowsAsync<IOException>(() => scan.RunAsync(cfg, default));
        Assert.False(vision.LightOn);
        Assert.Equal("故障", Assert.Single(db.Find()).State);
        Assert.Contains(db.Events(), s => s.Contains("Alarm"));
    }
}
