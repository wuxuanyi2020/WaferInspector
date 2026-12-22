using Microsoft.Data.Sqlite;
using WaferInspector.Automation;
using WaferInspector.Core;
using WaferInspector.GrpcService;

namespace WaferInspector.Tests;

public class AdvancedFeatureTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("wafer-adv-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void RecipeCodec_JsonAndCsvRoundTrip()
    {
        var original = new Settings(new Recipe("LOT,01\"测试", 62.5, 4, 6, 8.5, 3.2), 175, 15);
        string jsonPath = Path.Combine(_dir, "r.json");
        string csvPath = Path.Combine(_dir, "r.csv");

        RecipeCodec.ExportJson(original, jsonPath);
        var fromJson = RecipeCodec.ImportFile(jsonPath);
        Assert.Equal(original.Recipe.LotId, fromJson.Recipe.LotId);
        Assert.Equal(original.Recipe.SpeedMmPerSec, fromJson.Recipe.SpeedMmPerSec);
        Assert.Equal(original.Recipe.Rows, fromJson.Recipe.Rows);
        Assert.Equal(original.Recipe.Columns, fromJson.Recipe.Columns);
        Assert.Equal(original.Threshold, fromJson.Threshold);
        Assert.Equal(original.MinPixels, fromJson.MinPixels);

        RecipeCodec.ExportCsv(original, csvPath);
        var fromCsv = RecipeCodec.ImportFile(csvPath);
        Assert.Equal(original.Recipe.LotId, fromCsv.Recipe.LotId);
        Assert.Equal(original.Recipe.StepMm, fromCsv.Recipe.StepMm);
        Assert.Equal(original.Recipe.ExposureMs, fromCsv.Recipe.ExposureMs);
        Assert.Equal(original.Threshold, fromCsv.Threshold);
        Assert.Equal(original.MinPixels, fromCsv.MinPixels);

        // 也兼容内部扁平 recipe.json 格式
        using var db = new Journal(_dir);
        db.Save(original);
        var fromInternal = RecipeCodec.ImportJson(Path.Combine(_dir, "recipe.json"));
        Assert.Equal(original.Recipe.LotId, fromInternal.Recipe.LotId);
    }

    [Fact]
    public void RecipeCodec_BatchCsvAndInvalidInput()
    {
        var r1 = new Settings(new Recipe("LOT-A", 40, 3, 3, 5, 1), 180, 10);
        var r2 = new Settings(new Recipe("LOT-B", 80, 5, 5, 10, 2), 190, 14);
        string batchCsv = Path.Combine(_dir, "batch.csv");
        RecipeCodec.ExportBatchCsv([r1, r2], batchCsv);

        var loaded = RecipeCodec.ImportBatchCsv(batchCsv);
        Assert.Equal(2, loaded.Count);
        Assert.Equal("LOT-A", loaded[0].Recipe.LotId);
        Assert.Equal("LOT-B", loaded[1].Recipe.LotId);

        string badCsv = Path.Combine(_dir, "bad.csv");
        File.WriteAllText(badCsv, "LotId,Rows\nX,5\n");
        Assert.Throws<InvalidDataException>(() => RecipeCodec.ImportCsv(badCsv));

        string badRangeCsv = Path.Combine(_dir, "bad_range.csv");
        File.WriteAllText(badRangeCsv, "LotId,SpeedMmPerSec,Rows,Columns,StepMm,ExposureMs,Threshold,MinPixels\nX,50,5,5,10,2,300,12\n");
        Assert.Throws<ArgumentException>(() => RecipeCodec.ImportCsv(badRangeCsv));
    }

    [Fact]
    public async Task TimingStats_RecordedAndExcludesPauseTime()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        await stage.SendAsync("HOME", default);

        var cfg = new Settings(new Recipe("TIME-01", 100, 3, 3, 0.1, 2));
        var runner = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        var snapshots = new List<RunPerformance>();
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        runner.PerformanceUpdated += snapshots.Add;
        runner.Measured += r =>
        {
            if (r.Site.Number == 3)
            {
                runner.Pause();
                paused.TrySetResult();
            }
        };

        var runTask = runner.RunAsync(cfg, default);
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(220);
        runner.Resume();
        string runId = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(9, snapshots.Count);
        var last = snapshots[^1];
        Assert.Equal(9, last.CompletedPoints);
        Assert.Equal(0, last.EstimatedRemainingSec);
        Assert.True(last.ThroughputPpm > 0);
        Assert.True(last.WallElapsedMs - last.ActiveElapsedMs >= 150, $"暂停耗时应被排除：Wall={last.WallElapsedMs}, Active={last.ActiveElapsedMs}");

        var points = db.Read(runId);
        Assert.All(points, p =>
        {
            Assert.True(p.MoveMs > 0);
            Assert.True(p.CaptureMs > 0);
            Assert.True(p.TotalMs >= p.MoveMs);
        });

        var stat = db.GetBatchStatistics(runId);
        Assert.NotNull(stat);
        Assert.True(stat!.ElapsedMs > 0);
        Assert.True(stat.AvgPointMs > 0);
        Assert.True(stat.MaxPointMs >= stat.AvgPointMs);
    }

    [Fact]
    public async Task SqlAnalyticsAndBatchComparison_SameAndMismatchedGrids()
    {
        await using var server = new PlatformServer();
        using var stage = new TcpStage(server.Port);
        using var db = new Journal(_dir);
        await stage.SendAsync("HOME", default);

        var runner = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        var cfgBase = new Settings(new Recipe("LOT-CMP", 100, 5, 5, 0.1, 1), Threshold: 180, MinPixels: 12);
        var cfgLoose = new Settings(new Recipe("LOT-CMP", 100, 5, 5, 0.1, 1), Threshold: 240, MinPixels: 12);
        var cfgSmall = new Settings(new Recipe("LOT-SMALL", 100, 3, 3, 0.1, 1), Threshold: 180, MinPixels: 12);

        string runBase = await runner.RunAsync(cfgBase, default);
        string runLoose = await runner.RunAsync(cfgLoose, default);
        string runSmall = await runner.RunAsync(cfgSmall, default);

        // 1. 同网格对比：阈值从 180 提到 240，原本 3 个 NG 全部改善为 OK
        var sameCmp = db.CompareBatches(runBase, runLoose);
        Assert.True(sameCmp.GridMatched);
        Assert.Equal(22, sameCmp.SameOk);
        Assert.Equal(0, sameCmp.SameNg);
        Assert.Equal(0, sameCmp.DegradedCount);
        Assert.Equal(3, sameCmp.ImprovedCount);
        Assert.Contains("灰度阈值 180 → 240", sameCmp.RecipeDiffSummary);

        string cmpCsv = Path.Combine(_dir, "compare.csv");
        db.ExportComparisonCsv(sameCmp, cmpCsv);
        Assert.Equal(26, File.ReadAllLines(cmpCsv).Length);

        // 2. 异网格对比（5×5 vs 3×3）：按物理坐标对齐，25 个坐标中 16 个仅在 A 存在
        var diffGridCmp = db.CompareBatches(runBase, runSmall);
        Assert.False(diffGridCmp.GridMatched);
        Assert.Equal(25, diffGridCmp.Points.Count);
        Assert.Equal(16, diffGridCmp.OnlyACount);
        Assert.Equal(0, diffGridCmp.OnlyBCount);
        Assert.Contains("网格 5×5 → 3×3", diffGridCmp.RecipeDiffSummary);

        // 3. SQL 按批号聚合统计
        var lotStats = db.GetLotStatistics();
        Assert.Equal(2, lotStats.Count);
        var cmpLot = Assert.Single(lotStats, l => l.Lot == "LOT-CMP");
        Assert.Equal(2, cmpLot.RunCount);
        Assert.Equal(2, cmpLot.CompletedRuns);
        Assert.Equal(50, cmpLot.TotalPoints);
        Assert.Equal(47, cmpLot.TotalOk);
        Assert.Equal(3, cmpLot.TotalNg);

        // 4. SQL 缺陷热点 Pareto
        var hotspots = db.GetDefectHotspots("LOT-CMP");
        Assert.Equal(3, hotspots.Count);
        Assert.Contains(hotspots, h => h.Row == 0 && h.Column == 2 && h.NgCount == 1);
    }

    [Fact]
    public void Journal_MigratesLegacySqliteSchema()
    {
        string legacyDir = Path.Combine(_dir, "legacy");
        Directory.CreateDirectory(legacyDir);
        string dbPath = Path.Combine(legacyDir, "inspect.db");

        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE runs(id TEXT PRIMARY KEY,lot TEXT,stamp TEXT,state TEXT,settings TEXT);
                CREATE TABLE points(run TEXT REFERENCES runs(id),num INTEGER,rowid0 INTEGER,col INTEGER,
                  x REAL,y REAL,pixels INTEGER,ok INTEGER,frame BLOB,PRIMARY KEY(run,num));
                CREATE TABLE events(id INTEGER PRIMARY KEY,stamp TEXT,run TEXT,kind TEXT,detail TEXT);
                """;
            cmd.ExecuteNonQuery();
        }

        using var migrated = new Journal(legacyDir);
        string id = migrated.Begin(new Settings(new Recipe("OLD-01", 50, 2, 2, 10, 1)));
        migrated.Add(id, new Result(new Site(1, 0, 0, 0, 0), 5, true, new byte[4096], 12.3, 4.5, 16.8));
        migrated.End(id, "完成", 16.8, 16.8);

        var stat = migrated.GetBatchStatistics(id);
        Assert.NotNull(stat);
        Assert.Equal(16.8, stat!.AvgPointMs, 1);
    }

    [Fact]
    public async Task GrpcStage_FullScanFaultsAndTelemetry()
    {
        await using var host = await GrpcStageHost.StartAsync(0);
        using var stage = new GrpcStage(host.Address, timeoutMs: 1200);
        using var db = new Journal(_dir);

        // 未回零拒绝移动
        await Assert.ThrowsAsync<IOException>(() => stage.SendAsync("MOVE", default, 10, 10, 50));

        // 回零并完成 5×5 完整扫描
        var home = await stage.SendAsync("HOME", default);
        Assert.True(home.Homed);

        var cfg = new Settings(new Recipe("GRPC-LOT", 100, 5, 5, 0.1, 1));
        var runner = new ScanRunner(stage, db, new Inspection(new SampleCamera()));
        string runId = await runner.RunAsync(cfg, default);

        var rows = db.Read(runId);
        Assert.Equal(25, rows.Count);
        Assert.Equal([3, 12, 22], rows.Where(r => !r.Ok).Select(r => r.Site.Number));

        // 服务端流式遥测
        using var streamCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var received = new List<StageTelemetry>();
        await foreach (var item in stage.StreamTelemetryAsync(60, streamCts.Token))
        {
            received.Add(item);
            if (received.Count >= 2) break;
        }
        Assert.True(received.Count >= 2);
        Assert.True(received[^1].CompletedCommands >= 26);

        // 模拟断线后会话重置为未回零
        await stage.InjectFaultAsync(delay: false);
        await Assert.ThrowsAsync<IOException>(() => stage.SendAsync("STATUS", default));
        var afterDrop = await stage.SendAsync("STATUS", default);
        Assert.False(afterDrop.Homed);

        // 模拟超时延迟触发 TimeoutException
        host.FailNext(delay: true);
        await Assert.ThrowsAsync<TimeoutException>(() => stage.SendAsync("STATUS", default));
    }
}
