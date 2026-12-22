using System.Diagnostics;
using Serilog;
namespace WaferInspector.Automation;

// 以点为暂停边界，停止则立即取消等待；中断后不复用未确认的位置。
public sealed class ScanRunner(IStage stage, Journal journal, Inspection inspection)
{
    private TaskCompletionSource? _resume;
    private int _running;
    public event Action<Result>? Measured;
    public event Action<RunPerformance>? PerformanceUpdated;
    public RunPerformance? LastPerformance { get; private set; }
    public bool Paused => _resume != null;
    public void Pause() => _resume ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Resume()
    {
        var gate = _resume;
        _resume = null;
        gate?.TrySetResult();
    }

    public async Task<string> RunAsync(Settings cfg, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0) throw new InvalidOperationException("已有批次运行。");
        string id = "";
        string state = "故障";
        long runStart = Stopwatch.GetTimestamp();
        double pausedTotalMs = 0;
        double sumMoveMs = 0, sumCaptureMs = 0, sumPointMs = 0;
        double minPointMs = double.MaxValue, maxPointMs = 0;
        int completed = 0;
        LastPerformance = null;

        try
        {
            cfg.Validate();
            var status = await stage.SendAsync("STATUS", token);
            if (!status.Homed) throw new InvalidOperationException("启动前必须回零。");
            id = journal.Begin(cfg);
            journal.Event(id, "BatchStart", cfg.Recipe.LotId);
            Log.Information("开始运行 {RunId}", id);

            int totalPoints = cfg.Count;
            foreach (var site in cfg.Route())
            {
                token.ThrowIfCancellationRequested();
                if (_resume is { } gate)
                {
                    long pauseStart = Stopwatch.GetTimestamp();
                    await gate.Task.WaitAsync(token);
                    pausedTotalMs += Stopwatch.GetElapsedTime(pauseStart).TotalMilliseconds;
                }

                long pointStart = Stopwatch.GetTimestamp();
                Log.Information("运行 {RunId} 点位 {PointId}", id, site.Number);

                long moveStart = Stopwatch.GetTimestamp();
                var f = await stage.SendAsync("MOVE", token, site.X, site.Y, cfg.Recipe.SpeedMmPerSec);
                double moveMs = Stopwatch.GetElapsedTime(moveStart).TotalMilliseconds;
                if (!f.Homed || Math.Abs(f.X - site.X) > 0.001 || Math.Abs(f.Y - site.Y) > 0.001)
                    throw new IOException("位置反馈异常，已禁止拍照。");

                long capStart = Stopwatch.GetTimestamp();
                var captured = await inspection.CaptureAsync(site, cfg, token);
                double captureMs = Stopwatch.GetElapsedTime(capStart).TotalMilliseconds;
                token.ThrowIfCancellationRequested();

                long persistStart = Stopwatch.GetTimestamp();
                double totalPointMs = Stopwatch.GetElapsedTime(pointStart).TotalMilliseconds;
                var result = captured with
                {
                    MoveMs = Math.Round(moveMs, 2),
                    CaptureMs = Math.Round(captureMs, 2),
                    TotalMs = Math.Round(totalPointMs, 2)
                };
                journal.Add(id, result);
                double persistMs = Stopwatch.GetElapsedTime(persistStart).TotalMilliseconds;

                completed++;
                sumMoveMs += moveMs;
                sumCaptureMs += captureMs;
                sumPointMs += totalPointMs;
                if (totalPointMs < minPointMs) minPointMs = totalPointMs;
                if (totalPointMs > maxPointMs) maxPointMs = totalPointMs;

                double wallElapsedMs = Stopwatch.GetElapsedTime(runStart).TotalMilliseconds;
                double activeElapsedMs = Math.Max(0.1, wallElapsedMs - pausedTotalMs);
                double avgPointMs = sumPointMs / completed;
                double throughputPpm = completed / (activeElapsedMs / 60000.0);
                double etaSec = (totalPoints - completed) * avgPointMs / 1000.0;

                var perf = new RunPerformance(
                    completed,
                    totalPoints,
                    Math.Round(activeElapsedMs, 1),
                    Math.Round(wallElapsedMs, 1),
                    Math.Round(moveMs, 2),
                    Math.Round(captureMs, 2),
                    Math.Round(persistMs, 2),
                    Math.Round(totalPointMs, 2),
                    Math.Round(sumMoveMs / completed, 2),
                    Math.Round(sumCaptureMs / completed, 2),
                    Math.Round(avgPointMs, 2),
                    Math.Round(minPointMs, 2),
                    Math.Round(maxPointMs, 2),
                    Math.Round(throughputPpm, 1),
                    Math.Round(etaSec, 1));
                LastPerformance = perf;

                Measured?.Invoke(result);
                PerformanceUpdated?.Invoke(perf);
            }
            state = "完成";
            return id;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            state = "已停止";
            throw;
        }
        catch (Exception e)
        {
            journal.Event(id, "Alarm", e.Message);
            Log.Error(e, "运行失败 {RunId}", id);
            throw;
        }
        finally
        {
            Resume();
            Interlocked.Exchange(ref _running, 0);
            if (id != "")
            {
                double activeMs = Math.Max(0, Stopwatch.GetElapsedTime(runStart).TotalMilliseconds - pausedTotalMs);
                double avgPt = completed > 0 ? sumPointMs / completed : 0;
                journal.End(id, state, activeMs, avgPt);
            }
        }
    }
}
