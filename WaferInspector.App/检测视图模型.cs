using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScottPlot;
using Serilog;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WaferInspector.Automation;
using WaferInspector.Core;
using WaferInspector.GrpcService;
using Color = ScottPlot.Color;
namespace WaferInspector.App;

public partial class MainWindow : Window
{
    static readonly string CjkFont = ScottPlot.Fonts.Detect("晶圆检测实时曲线亮点耗时良率对比门限");
    readonly PanelModel model = new();

    static MainWindow()
    {
        if (!string.IsNullOrWhiteSpace(CjkFont)) ScottPlot.Fonts.Default = CjkFont;
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        model.LiveChartsUpdated += RenderLiveCharts;
        model.CompareChartUpdated += RenderCompareChart;
        model.AnalyticsChartUpdated += RenderAnalyticsChart;

        ConfigurePlotFont(PixelPlot.Plot);
        ConfigurePlotFont(TimingPlot.Plot);
        ConfigurePlotFont(ComparePlot.Plot);
        ConfigurePlotFont(YieldTrendPlot.Plot);

        RenderLiveCharts();
        RenderCompareChart();
        RenderAnalyticsChart();

        Closing += async (_, e) =>
        {
            if (model.Busy)
            {
                e.Cancel = true;
                model.Cancel();
                if (model.Closing) return;
                model.Closing = true;
                while (model.Busy) await Task.Delay(40);
                Close();
            }
        };
        Closed += (_, _) =>
        {
            model.LiveChartsUpdated -= RenderLiveCharts;
            model.CompareChartUpdated -= RenderCompareChart;
            model.AnalyticsChartUpdated -= RenderAnalyticsChart;
            model.Dispose();
        };
    }

    private static void ConfigurePlotFont(Plot plot)
    {
        if (!string.IsNullOrWhiteSpace(CjkFont)) plot.Font.Set(CjkFont);
        plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
        plot.DataBackground.Color = Color.FromHex("#F9FBFD");
    }

    private static void FinalizePlotText(Plot plot)
    {
        if (!string.IsNullOrWhiteSpace(CjkFont)) plot.Font.Set(CjkFont);
        plot.Font.Automatic();
    }

    private void RenderLiveCharts()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RenderLiveCharts); return; }

        var points = model.LiveResults;
        int minPx = model.ShownMinPixels;

        // 1. 实时亮点数曲线 + NG 门限 + NG 点高亮
        var p1 = PixelPlot.Plot;
        p1.Clear();
        ConfigurePlotFont(p1);
        p1.XLabel("扫描点号");
        p1.YLabel("亮点数");
        if (points.Count > 0)
        {
            p1.Axes.Title.IsVisible = false;
            double[] xs = points.Select(r => (double)r.Site.Number).ToArray();
            double[] ys = points.Select(r => (double)r.Pixels).ToArray();
            var line = p1.Add.Scatter(xs, ys);
            line.Color = Color.FromHex("#007865");
            line.LineWidth = 2;
            line.MarkerSize = 5;
            line.LegendText = "亮点数";

            var ng = points.Where(r => !r.Ok).ToList();
            if (ng.Count > 0)
            {
                var ngPts = p1.Add.ScatterPoints(
                    ng.Select(r => (double)r.Site.Number).ToArray(),
                    ng.Select(r => (double)r.Pixels).ToArray());
                ngPts.Color = Color.FromHex("#E65100");
                ngPts.MarkerSize = 9;
                ngPts.LegendText = $"NG ({ng.Count})";
            }

            var thresh = p1.Add.HorizontalLine(minPx);
            thresh.Color = Color.FromHex("#D64545");
            thresh.LineWidth = 1.6f;
            thresh.LinePattern = LinePattern.Dashed;
            thresh.LegendText = $"门限 ({minPx})";
            p1.ShowLegend(Alignment.UpperRight);
            p1.Axes.AutoScale();
        }
        else
        {
            p1.Axes.Title.IsVisible = true;
            p1.Title("等待扫描或回看批次…", size: 12);
        }
        FinalizePlotText(p1);
        PixelPlot.Refresh();

        // 2. 实时单点运行耗时曲线（移动 / 拍照 / 总耗时）
        var p2 = TimingPlot.Plot;
        p2.Clear();
        ConfigurePlotFont(p2);
        p2.XLabel("扫描点号");
        p2.YLabel("耗时 (ms)");
        if (points.Count > 0)
        {
            p2.Axes.Title.IsVisible = false;
            double[] xs = points.Select(r => (double)r.Site.Number).ToArray();
            var tot = p2.Add.Scatter(xs, points.Select(r => r.TotalMs).ToArray());
            tot.Color = Color.FromHex("#122F43");
            tot.LineWidth = 2.2f;
            tot.MarkerSize = 4;
            tot.LegendText = "单点总耗时";

            var mov = p2.Add.Scatter(xs, points.Select(r => r.MoveMs).ToArray());
            mov.Color = Color.FromHex("#00897B");
            mov.LineWidth = 1.6f;
            mov.MarkerSize = 3;
            mov.LegendText = "移动耗时";

            var cap = p2.Add.Scatter(xs, points.Select(r => r.CaptureMs).ToArray());
            cap.Color = Color.FromHex("#F57C00");
            cap.LineWidth = 1.6f;
            cap.MarkerSize = 3;
            cap.LegendText = "拍照判定";

            p2.ShowLegend(Alignment.UpperRight);
            p2.Axes.AutoScale();
        }
        else
        {
            p2.Axes.Title.IsVisible = true;
            p2.Title("等待运行耗时采样…", size: 12);
        }
        FinalizePlotText(p2);
        TimingPlot.Refresh();
    }

    private void RenderCompareChart()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RenderCompareChart); return; }

        var plot = ComparePlot.Plot;
        plot.Clear();
        ConfigurePlotFont(plot);
        plot.XLabel("对齐点位序号");
        plot.YLabel("亮点数");

        var report = model.CurrentComparison;
        if (report != null && report.Points.Count > 0)
        {
            plot.Axes.Title.IsVisible = false;
            var xsA = new List<double>();
            var ysA = new List<double>();
            var xsB = new List<double>();
            var ysB = new List<double>();
            var diffX = new List<double>();
            var diffY = new List<double>();

            for (int i = 0; i < report.Points.Count; i++)
            {
                var p = report.Points[i];
                if (p.PixelsA is int pa) { xsA.Add(i + 1); ysA.Add(pa); }
                if (p.PixelsB is int pb) { xsB.Add(i + 1); ysB.Add(pb); }
                if (p.IsDifferent && (p.PixelsB ?? p.PixelsA) is int py) { diffX.Add(i + 1); diffY.Add(py); }
            }

            if (xsA.Count > 0)
            {
                var sA = plot.Add.Scatter(xsA.ToArray(), ysA.ToArray());
                sA.Color = Color.FromHex("#007865");
                sA.LineWidth = 2;
                sA.MarkerSize = 5;
                sA.LegendText = $"基准 A ({report.BaseA.Lot} · {report.BaseA.ShortId})";
            }
            if (xsB.Count > 0)
            {
                var sB = plot.Add.Scatter(xsB.ToArray(), ysB.ToArray());
                sB.Color = Color.FromHex("#2E6DA4");
                sB.LineWidth = 2;
                sB.LinePattern = LinePattern.Dashed;
                sB.MarkerSize = 5;
                sB.LegendText = $"对比 B ({report.TargetB.Lot} · {report.TargetB.ShortId})";
            }
            if (diffX.Count > 0)
            {
                var sDiff = plot.Add.ScatterPoints(diffX.ToArray(), diffY.ToArray());
                sDiff.Color = Color.FromHex("#E65100");
                sDiff.MarkerSize = 9;
                sDiff.LegendText = $"差异点 ({diffX.Count})";
            }
            plot.ShowLegend(Alignment.UpperRight);
            plot.Axes.AutoScale();
        }
        else
        {
            plot.Axes.Title.IsVisible = true;
            plot.Title("选择两个历史批次后点击“执行对比”", size: 12);
        }
        FinalizePlotText(plot);
        ComparePlot.Refresh();
    }

    private void RenderAnalyticsChart()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(RenderAnalyticsChart); return; }

        var plot = YieldTrendPlot.Plot;
        plot.Clear();
        ConfigurePlotFont(plot);
        plot.XLabel("历史批次序 (由旧到新)");
        plot.YLabel("良率 (%)");

        var stats = model.AllBatchStats.Where(s => s.MeasuredPoints > 0).Reverse().ToList();
        if (stats.Count > 0)
        {
            plot.Axes.Title.IsVisible = false;
            double[] xs = Enumerable.Range(1, stats.Count).Select(i => (double)i).ToArray();
            double[] yields = stats.Select(s => Math.Round(s.YieldRate * 100.0, 1)).ToArray();

            var s1 = plot.Add.Scatter(xs, yields);
            s1.Color = Color.FromHex("#007865");
            s1.LineWidth = 2.2f;
            s1.MarkerSize = 6;
            s1.LegendText = "批次良率 (%)";

            var avgLine = plot.Add.HorizontalLine(yields.Average());
            avgLine.Color = Color.FromHex("#2E6DA4");
            avgLine.LinePattern = LinePattern.Dotted;
            avgLine.LineWidth = 1.5f;
            avgLine.LegendText = $"均良率 {yields.Average():F1}%";

            plot.ShowLegend(Alignment.LowerRight);
            plot.Axes.AutoScale();
            plot.Axes.SetLimitsY(0, 105);
        }
        else
        {
            plot.Axes.Title.IsVisible = true;
            plot.Title("暂无历史检测数据", size: 12);
        }
        FinalizePlotText(plot);
        YieldTrendPlot.Refresh();
    }
}

public record Cell(string Label, string Color, Result? Value);

public partial class PanelModel : ObservableObject, IDisposable
{
    public const string ModeEmbeddedTcp = "内置 TCP 模拟器";
    public const string ModeExternalTcp = "独立 TCP :18761";
    public const string ModeEmbeddedGrpc = "内置 gRPC 服务";
    public const string ModeExternalGrpc = "独立 gRPC :18762";

    static readonly string Root = Entry.DataPath;
    readonly Journal _journal = new(Root);
    PlatformServer? _tcpServer;
    GrpcStageHost? _grpcHost;
    IStage? _stage;
    ScanRunner? _scan;
    CancellationTokenSource? _cancel;
    CancellationTokenSource? _telemetryCts;
    bool _ready;
    int _ok, _total;
    Settings? _shown;

    public bool Busy { get; private set; }
    public bool Closing { get; set; }
    public bool CanConfigure => !Busy;
    public bool CanEditEndpoint => !Busy && SelectedTransportMode is ModeExternalTcp or ModeExternalGrpc;
    public string[] TransportModes { get; } = [ModeEmbeddedTcp, ModeExternalTcp, ModeEmbeddedGrpc, ModeExternalGrpc];

    public List<Result> LiveResults { get; } = [];
    public int ShownMinPixels => _shown?.MinPixels ?? 12;
    public BatchComparisonReport? CurrentComparison { get; private set; }
    public List<BatchStatistics> AllBatchStats { get; private set; } = [];

    public event Action? LiveChartsUpdated;
    public event Action? CompareChartUpdated;
    public event Action? AnalyticsChartUpdated;

    public ObservableCollection<Cell> Cells { get; } = [];
    public ObservableCollection<string> Logs { get; } = [];

    [ObservableProperty] private string selectedTransportMode = ModeEmbeddedTcp;
    [ObservableProperty] private string serviceEndpoint = "127.0.0.1:18761";
    [ObservableProperty] private string telemetryText = "";
    [ObservableProperty] private string status = "未连接";
    [ObservableProperty] private string notice = "支持内置/独立 TCP 与 gRPC 设备通信：连接 → 回零 → 启动扫描。";
    [ObservableProperty] private string lot = "LOT-001";
    [ObservableProperty] private string rows = "5";
    [ObservableProperty] private string cols = "5";
    [ObservableProperty] private string speed = "50";
    [ObservableProperty] private string step = "10";
    [ObservableProperty] private string exposure = "2";
    [ObservableProperty] private string threshold = "180";
    [ObservableProperty] private string minPixels = "12";
    [ObservableProperty] private string summary = "等待开始";
    [ObservableProperty] private string pauseText = "暂停";
    [ObservableProperty] private string selectedInfo = "尚未取图";
    [ObservableProperty] private BitmapSource? preview;
    [ObservableProperty] private int gridColumns = 5;
    [ObservableProperty] private double progress;
    [ObservableProperty] private bool external;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private List<Batch> runs = [];
    [ObservableProperty] private List<string> events = [];
    [ObservableProperty] private Batch? selectedRun;

    // 实时耗时统计 KPI
    [ObservableProperty] private string perfElapsedText = "0.00 s";
    [ObservableProperty] private string perfAvgPointText = "-- ms";
    [ObservableProperty] private string perfSplitText = "-- / -- ms";
    [ObservableProperty] private string perfThroughputText = "-- 点/分";
    [ObservableProperty] private string perfEtaText = "--";

    // 历史批次对比
    [ObservableProperty] private Batch? compareBaseRun;
    [ObservableProperty] private Batch? compareTargetRun;
    [ObservableProperty] private bool showOnlyDifferences;
    [ObservableProperty] private string compareHeadline = "请选择基准批次 A 与对比批次 B 后点击“执行对比”。";
    [ObservableProperty] private string compareCountsText = "";
    [ObservableProperty] private string compareRecipeDiff = "";
    [ObservableProperty] private List<PointComparison> filteredComparisons = [];

    // SQL 统计分析
    [ObservableProperty] private string analyticsSummary = "暂无历史数据。";
    [ObservableProperty] private List<LotStatistics> lotStats = [];
    [ObservableProperty] private List<DefectHotspot> hotspots = [];

    public PanelModel()
    {
        Log.Logger = new LoggerConfiguration().WriteTo.File(Path.Combine(Root, "trace-.log"), rollingInterval: RollingInterval.Day, shared: true).CreateLogger();
        Load();
        Search();
    }

    private void Tell(string s)
    {
        Notice = s;
        Logs.Insert(0, $"{DateTime.Now:HH:mm:ss}  {s}");
        if (Logs.Count > 200) Logs.RemoveAt(200);
        Log.Information("{Action}", s);
    }

    void Refresh()
    {
        OnPropertyChanged(nameof(CanConfigure));
        OnPropertyChanged(nameof(CanEditEndpoint));
        ConnectCommand.NotifyCanExecuteChanged();
        HomeCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ReviewCommand.NotifyCanExecuteChanged();
        DropCommand.NotifyCanExecuteChanged();
        DelayCommand.NotifyCanExecuteChanged();
        CompareCommand.NotifyCanExecuteChanged();
        ExportCompareCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedTransportModeChanged(string value)
    {
        StopTelemetry();
        _stage?.Dispose();
        _stage = null;
        _ready = false;
        External = value is ModeExternalTcp or ModeExternalGrpc;
        ServiceEndpoint = value switch
        {
            ModeExternalTcp => "127.0.0.1:18761",
            ModeExternalGrpc => "http://127.0.0.1:18762",
            ModeEmbeddedGrpc => "内置 gRPC (随机端口)",
            _ => "内置 TCP (随机端口)"
        };
        Status = "请重新连接";
        Refresh();
    }

    partial void OnExternalChanged(bool value)
    {
        if (value && SelectedTransportMode == ModeEmbeddedTcp)
            SelectedTransportMode = ModeExternalTcp;
        else if (!value && SelectedTransportMode == ModeExternalTcp)
            SelectedTransportMode = ModeEmbeddedTcp;
    }

    partial void OnShowOnlyDifferencesChanged(bool value) => ApplyComparisonFilter();

    Settings Parse()
    {
        var c = new Settings(
            new Recipe(Lot, double.Parse(Speed), int.Parse(Rows), int.Parse(Cols), double.Parse(Step), double.Parse(Exposure)),
            int.Parse(Threshold),
            int.Parse(MinPixels));
        c.Validate();
        return c;
    }

    void ApplySettingsToInputs(Settings cfg)
    {
        var r = cfg.Recipe;
        Lot = r.LotId;
        Rows = r.Rows.ToString();
        Cols = r.Columns.ToString();
        Step = r.StepMm.ToString();
        Speed = r.SpeedMmPerSec.ToString();
        Exposure = r.ExposureMs.ToString();
        Threshold = cfg.Threshold.ToString();
        MinPixels = cfg.MinPixels.ToString();
    }

    [RelayCommand]
    void Save()
    {
        try { _journal.Save(Parse()); Tell("配方已保存，下一批生效。"); }
        catch (Exception e) { Tell(e.Message); }
    }

    [RelayCommand]
    void Load()
    {
        try
        {
            var cfg = _journal.Load();
            ApplySettingsToInputs(cfg);
            if (_shown == null) ClearGrid(cfg);
            Tell("配方已载入。连接平台并回零后可启动。");
        }
        catch (Exception e) { Tell("读取失败，保留界面输入：" + e.Message); }
    }

    [RelayCommand]
    void ImportRecipe()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "配方文件 (*.json;*.csv)|*.json;*.csv|JSON 配方 (*.json)|*.json|CSV 配方 (*.csv)|*.csv"
        };
        if (picker.ShowDialog() != true) return;
        ImportRecipeFromPath(picker.FileName);
    }

    public void ImportRecipeFromPath(string filePath)
    {
        try
        {
            var cfg = RecipeCodec.ImportFile(filePath);
            ApplySettingsToInputs(cfg);
            if (!Busy) ClearGrid(cfg);
            Tell($"已导入配方 ({Path.GetExtension(filePath).ToUpperInvariant().TrimStart('.')})：{cfg.Recipe.LotId} ({cfg.Recipe.Rows}×{cfg.Recipe.Columns})");
        }
        catch (Exception e) { Tell("配方导入失败：" + e.Message); }
    }

    [RelayCommand]
    void ExportRecipe()
    {
        Settings cfg;
        try { cfg = Parse(); }
        catch (Exception e) { Tell("当前配方参数无效：" + e.Message); return; }

        var picker = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{SanitizeFileName(cfg.Recipe.LotId)}_recipe.json",
            Filter = "JSON 配方 (*.json)|*.json|CSV 配方 (*.csv)|*.csv"
        };
        if (picker.ShowDialog() != true) return;
        try
        {
            RecipeCodec.ExportFile(cfg, picker.FileName);
            Tell("配方已导出：" + picker.FileName);
        }
        catch (Exception e) { Tell("配方导出失败：" + e.Message); }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    void ClearGrid(Settings cfg)
    {
        _shown = cfg;
        GridColumns = cfg.Recipe.Columns;
        Cells.Clear();
        LiveResults.Clear();
        for (int i = 0; i < cfg.Count; i++) Cells.Add(new("·", "#E3EBF1", null));
        Preview = null;
        SelectedInfo = "选择已检测点";
        _total = _ok = 0;
        Progress = 0;
        Summary = $"{cfg.Recipe.LotId}  ·  0 / {cfg.Count}";
        ResetPerformanceKpis();
        LiveChartsUpdated?.Invoke();
    }

    void ResetPerformanceKpis()
    {
        PerfElapsedText = "0.00 s";
        PerfAvgPointText = "-- ms";
        PerfSplitText = "-- / -- ms";
        PerfThroughputText = "-- 点/分";
        PerfEtaText = "--";
    }

    void UpdatePerformanceKpis(RunPerformance perf)
    {
        PerfElapsedText = $"{perf.ActiveElapsedMs / 1000.0:F2} s";
        PerfAvgPointText = $"{perf.AvgPointMs:F1} ms";
        PerfSplitText = $"{perf.AvgMoveMs:F1} / {perf.AvgCaptureMs:F1} ms";
        PerfThroughputText = $"{perf.ThroughputPpm:F0} 点/分";
        PerfEtaText = $"{perf.MaxPointMs:F1}ms / 剩 {perf.EstimatedRemainingSec:F1}s";
    }

    void Add(Result r)
    {
        int index = r.Site.Row * GridColumns + r.Site.Column;
        Cells[index] = new(r.Site.Number.ToString(), r.Ok ? "#8CD9C3" : "#FF986C", r);
        LiveResults.Add(r);
        Select(Cells[index]);
        _total++;
        if (r.Ok) _ok++;
        Progress = 100d * _total / _shown!.Count;
        Summary = $"{_shown.Recipe.LotId}  ·  {_total}/{_shown.Count}   OK {_ok}   NG {_total - _ok}   良率 {(double)_ok / _total:P1}";
        LiveChartsUpdated?.Invoke();
    }

    [RelayCommand]
    void Select(Cell? cell)
    {
        if (cell?.Value is not { } r) return;
        Preview = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Gray8, null, r.Image, 64);
        SelectedInfo = $"#{r.Site.Number} {r.Verdict} · 亮点 {r.Pixels} · ({r.Site.X:F1}, {r.Site.Y:F1}) mm\n移动 {r.MoveMs:F1} ms · 拍照 {r.CaptureMs:F1} ms · 总 {r.TotalMs:F1} ms";
    }

    [RelayCommand]
    void Search()
    {
        try
        {
            Runs = _journal.Find(Filter);
            SelectedRun = Runs.FirstOrDefault();
            Events = _journal.Events();
            if (CompareBaseRun == null || Runs.All(r => r.Id != CompareBaseRun.Id))
                CompareBaseRun = Runs.Skip(1).FirstOrDefault() ?? Runs.FirstOrDefault();
            if (CompareTargetRun == null || Runs.All(r => r.Id != CompareTargetRun.Id))
                CompareTargetRun = Runs.FirstOrDefault();
            RefreshAnalytics();
        }
        catch (Exception e) { Tell(e.Message); }
    }

    [RelayCommand]
    void RefreshAnalytics()
    {
        try
        {
            AllBatchStats = _journal.GetAllBatchStatistics(Filter);
            LotStats = _journal.GetLotStatistics(Filter);
            Hotspots = _journal.GetDefectHotspots(Filter);

            int totalRuns = AllBatchStats.Count;
            int totalPoints = AllBatchStats.Sum(b => b.MeasuredPoints);
            int totalOk = AllBatchStats.Sum(b => b.OkCount);
            double overallYield = totalPoints == 0 ? 0 : (double)totalOk / totalPoints;
            var timed = AllBatchStats.Where(b => b.AvgPointMs > 0).ToList();
            double avgPt = timed.Count == 0 ? 0 : timed.Average(b => b.AvgPointMs);

            AnalyticsSummary = totalRuns == 0
                ? "暂无历史批次数据，请先运行检测。"
                : $"SQL 聚合总览：共 {totalRuns} 批次 / {LotStats.Count} 个批号 · 累计测点 {totalPoints} · 综合良率 {overallYield:P1} · 平均单点耗时 {avgPt:F1} ms";
            AnalyticsChartUpdated?.Invoke();
        }
        catch (Exception e) { Tell("统计刷新失败：" + e.Message); }
    }

    [RelayCommand(CanExecute = nameof(CanConfigure))]
    void Review()
    {
        if (SelectedRun is not { } batch) { Tell("请先选择记录。"); return; }
        try
        {
            ClearGrid(batch.Settings);
            var rows = _journal.Read(batch.Id);
            foreach (var r in rows) Add(r);

            var stat = _journal.GetBatchStatistics(batch.Id);
            if (stat != null && stat.MeasuredPoints > 0)
            {
                PerfElapsedText = stat.ElapsedMs > 0 ? $"{stat.ElapsedMs / 1000.0:F2} s" : "--";
                PerfAvgPointText = stat.AvgPointMs > 0 ? $"{stat.AvgPointMs:F1} ms" : "--";
                PerfSplitText = stat.AvgPointMs > 0 ? $"{stat.AvgMoveMs:F1} / {stat.AvgCaptureMs:F1} ms" : "-- / --";
                double ppm = stat.ElapsedMs > 0 ? stat.MeasuredPoints / (stat.ElapsedMs / 60000.0) : 0;
                PerfThroughputText = ppm > 0 ? $"{ppm:F0} 点/分" : "--";
                PerfEtaText = stat.MaxPointMs > 0 ? $"最慢 {stat.MaxPointMs:F1} ms" : "--";
            }
            Tell($"回看 {batch.Id[..6]} · {batch.State} · {batch.Settings.Recipe.SpeedMmPerSec} mm/s · 阈值 {batch.Settings.Threshold}");
        }
        catch (Exception e) { Tell(e.Message); }
    }

    [RelayCommand]
    void SetBase()
    {
        if (SelectedRun == null) { Tell("请先在历史列表中选择批次。"); return; }
        CompareBaseRun = SelectedRun;
        Tell($"已将 {SelectedRun.Lot} ({SelectedRun.Id[..6]}) 设为基准批次 A。");
    }

    [RelayCommand]
    void SetTarget()
    {
        if (SelectedRun == null) { Tell("请先在历史列表中选择批次。"); return; }
        CompareTargetRun = SelectedRun;
        Tell($"已将 {SelectedRun.Lot} ({SelectedRun.Id[..6]}) 设为对比批次 B。");
    }

    [RelayCommand]
    void Compare()
    {
        if (CompareBaseRun == null || CompareTargetRun == null)
        {
            Tell("请先选择基准批次 A 和对比批次 B。");
            return;
        }
        try
        {
            var report = _journal.CompareBatches(CompareBaseRun.Id, CompareTargetRun.Id);
            CurrentComparison = report;
            string gridNote = report.GridMatched ? "网格尺寸一致" : "网格尺寸不同（已按物理坐标全外连接对齐）";
            CompareHeadline = $"基准 A [{report.BaseA.Lot}·{report.BaseA.ShortId} 良率 {report.BaseA.YieldDisplay}]  vs  对比 B [{report.TargetB.Lot}·{report.TargetB.ShortId} 良率 {report.TargetB.YieldDisplay}]   |   Δ良率 {report.DeltaYieldRate:+0.0%;-0.0%;0.0%}   |   {gridNote}";
            CompareCountsText = $"一致 OK: {report.SameOk}   ·   一致 NG: {report.SameNg}   ·   退化 (OK→NG): {report.DegradedCount}   ·   改善 (NG→OK): {report.ImprovedCount}   ·   仅A: {report.OnlyACount}   ·   仅B: {report.OnlyBCount}   ·   Δ均耗时: {report.DeltaAvgPointMs:+0.0;-0.0;0.0} ms";
            CompareRecipeDiff = "配方差异：" + report.RecipeDiffSummary;
            ApplyComparisonFilter();
            CompareChartUpdated?.Invoke();
            ExportCompareCommand.NotifyCanExecuteChanged();
            Tell($"批次对比完成：共对齐 {report.Points.Count} 个物理坐标，差异点 {report.Points.Count(p => p.IsDifferent)} 个。");
        }
        catch (Exception e) { Tell("批次对比失败：" + e.Message); }
    }

    void ApplyComparisonFilter()
    {
        if (CurrentComparison == null) { FilteredComparisons = []; return; }
        FilteredComparisons = ShowOnlyDifferences
            ? CurrentComparison.Points.Where(p => p.IsDifferent).ToList()
            : CurrentComparison.Points;
    }

    bool CanExportCompare() => CurrentComparison != null;
    [RelayCommand(CanExecute = nameof(CanExportCompare))]
    void ExportCompare()
    {
        if (CurrentComparison == null) return;
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"compare_{CurrentComparison.BaseA.ShortId}_vs_{CurrentComparison.TargetB.ShortId}.csv",
            Filter = "CSV|*.csv"
        };
        if (picker.ShowDialog() == true)
        {
            try { _journal.ExportComparisonCsv(CurrentComparison, picker.FileName); Tell("已导出对比明细：" + picker.FileName); }
            catch (Exception e) { Tell(e.Message); }
        }
    }

    [RelayCommand]
    void Export()
    {
        if (SelectedRun is not { } batch) { Tell("没有选中的历史记录。"); return; }
        var picker = new Microsoft.Win32.SaveFileDialog { FileName = batch.Id + ".csv", Filter = "CSV|*.csv" };
        if (picker.ShowDialog() == true)
            try { _journal.Export(batch, picker.FileName); Tell("已导出：" + picker.FileName); }
            catch (Exception e) { Tell(e.Message); }
    }

    bool CanHome() => !Busy && _stage != null;
    bool CanStart() => CanHome() && _ready;
    bool CanControl() => _scan != null && Busy;
    bool CanFail() => _stage != null && SelectedTransportMode is ModeEmbeddedTcp or ModeEmbeddedGrpc or ModeExternalGrpc;

    [RelayCommand(CanExecute = nameof(CanConfigure))]
    async Task Connect()
    {
        _ready = false;
        StopTelemetry();
        _stage?.Dispose();
        _stage = null;
        await Execute(async t =>
        {
            switch (SelectedTransportMode)
            {
                case ModeEmbeddedTcp:
                    _tcpServer ??= new PlatformServer();
                    _stage = new TcpStage(_tcpServer.Port);
                    break;
                case ModeExternalTcp:
                    int tcpPort = ParseTcpPort(ServiceEndpoint, 18761);
                    _stage = new TcpStage(tcpPort);
                    break;
                case ModeEmbeddedGrpc:
                    _grpcHost ??= await GrpcStageHost.StartAsync(0, t);
                    _stage = new GrpcStage(_grpcHost.Address);
                    break;
                case ModeExternalGrpc:
                    string addr = ServiceEndpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? ServiceEndpoint.Trim()
                        : "http://" + ServiceEndpoint.Trim();
                    _stage = new GrpcStage(addr);
                    break;
            }

            var f = await _stage!.SendAsync("STATUS", t);
            Status = $"已连接 ({SelectedTransportMode}) · 待回零";
            Tell($"位置 ({f.X:F1}, {f.Y:F1})，请回零。");
            if (_stage is GrpcStage grpc) StartTelemetry(grpc);
        });
    }

    private static int ParseTcpPort(string endpoint, int fallback)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return fallback;
        string last = endpoint.Split(':').Last().Trim();
        return int.TryParse(last, out int p) && p is > 0 and <= 65535 ? p : fallback;
    }

    private void StartTelemetry(GrpcStage grpc)
    {
        StopTelemetry();
        _telemetryCts = new CancellationTokenSource();
        var token = _telemetryCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var t in grpc.StreamTelemetryAsync(300, token))
                {
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        TelemetryText = $"gRPC 遥测 · {t.State} · ({t.X:F1}, {t.Y:F1}) · 指令 {t.CompletedCommands}";
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch
            {
                Application.Current?.Dispatcher.InvokeAsync(() => TelemetryText = "gRPC 遥测已断开");
            }
        }, token);
    }

    private void StopTelemetry()
    {
        _telemetryCts?.Cancel();
        _telemetryCts?.Dispose();
        _telemetryCts = null;
        TelemetryText = "";
    }

    [RelayCommand(CanExecute = nameof(CanHome))]
    async Task Home() => await Execute(async t =>
    {
        var f = await _stage!.SendAsync("HOME", t);
        if (!f.Homed || f.X != 0 || f.Y != 0) throw new IOException("回零反馈错误。");
        _ready = true;
        Status = "就绪";
        Tell("双轴已回零。");
    });

    [RelayCommand(CanExecute = nameof(CanStart))]
    async Task Start()
    {
        Settings cfg;
        try { cfg = Parse(); } catch (Exception e) { Tell(e.Message); return; }
        ClearGrid(cfg);
        _scan = new ScanRunner(_stage!, _journal, new Inspection(new SampleCamera()));
        _scan.Measured += r =>
        {
            if (Application.Current?.Dispatcher.CheckAccess() == false)
                Application.Current.Dispatcher.Invoke(() => Add(r));
            else
                Add(r);
        };
        _scan.PerformanceUpdated += perf =>
        {
            if (Application.Current?.Dispatcher.CheckAccess() == false)
                Application.Current.Dispatcher.Invoke(() => UpdatePerformanceKpis(perf));
            else
                UpdatePerformanceKpis(perf);
        };
        await Execute(async t =>
        {
            Status = "扫描中";
            Tell($"启动 {cfg.Recipe.LotId} · {cfg.Recipe.SpeedMmPerSec} mm/s · {SelectedTransportMode}");
            await _scan.RunAsync(cfg, t);
            Status = "就绪";
            var p = _scan.LastPerformance;
            Tell(p == null
                ? "扫描完成，已保存历史记录。"
                : $"扫描完成：总耗时 {p.ActiveElapsedMs / 1000.0:F2}s，单点均耗 {p.AvgPointMs:F1}ms，节拍 {p.ThroughputPpm:F0} 点/分。");
        });
    }

    async Task Execute(Func<CancellationToken, Task> action)
    {
        Busy = true;
        _cancel = new();
        Refresh();
        try { await action(_cancel.Token); }
        catch (Exception e)
        {
            _ready = false;
            StopTelemetry();
            _stage?.Dispose();
            _stage = null;
            Status = e is OperationCanceledException ? "已停止" : "故障";
            Tell(Status + " · 请重新连接并回零。" + e.Message);
            if (_scan == null) try { _journal.Event("", "Alarm", e.Message); } catch (Exception db) { Tell(db.Message); }
        }
        finally
        {
            _scan = null;
            PauseText = "暂停";
            Busy = false;
            _cancel.Dispose();
            _cancel = null;
            Search();
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanControl))]
    void Pause()
    {
        if (_scan!.Paused) { _scan.Resume(); Status = "扫描中"; PauseText = "暂停"; }
        else { _scan.Pause(); Status = "点间暂停"; PauseText = "继续"; }
        Tell(Status);
    }

    public void Cancel() => _cancel?.Cancel();
    [RelayCommand(CanExecute = nameof(CanControl))] void Stop() => Cancel();

    [RelayCommand(CanExecute = nameof(CanFail))]
    async Task Drop()
    {
        if (SelectedTransportMode == ModeEmbeddedTcp && _tcpServer != null) _tcpServer.FailNext(false);
        else if (SelectedTransportMode == ModeEmbeddedGrpc && _grpcHost != null) _grpcHost.FailNext(false);
        else if (_stage is GrpcStage grpc) await grpc.InjectFaultAsync(false);
        Tell("下一条平台请求将模拟断线。");
    }

    [RelayCommand(CanExecute = nameof(CanFail))]
    async Task Delay()
    {
        if (SelectedTransportMode == ModeEmbeddedTcp && _tcpServer != null) _tcpServer.FailNext(true);
        else if (SelectedTransportMode == ModeEmbeddedGrpc && _grpcHost != null) _grpcHost.FailNext(true);
        else if (_stage is GrpcStage grpc) await grpc.InjectFaultAsync(true);
        Tell("下一条平台请求将模拟超时延迟。");
    }

    public void Dispose()
    {
        StopTelemetry();
        _stage?.Dispose();
        if (_tcpServer != null) Task.Run(async () => await _tcpServer.DisposeAsync()).GetAwaiter().GetResult();
        if (_grpcHost != null) Task.Run(async () => await _grpcHost.DisposeAsync()).GetAwaiter().GetResult();
        _journal.Dispose();
        Log.CloseAndFlush();
    }
}
