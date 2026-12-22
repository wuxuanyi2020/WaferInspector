using System.Windows;
using System.IO;
namespace WaferInspector.App;

internal static class Entry
{
    // 验证模式使用独立数据目录，仅操作软件模拟器。
    public static string DataPath { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WaferInspector");
    [STAThread]
    public static int Main(string[] args)
    {
        bool verify = args.Contains("--verify");
        if (verify) DataPath = Directory.CreateTempSubdirectory("WaferInspector-verify-").FullName;
        var app = new Application();
        try
        {
            var window = new MainWindow();
            if (args.Contains("--smoke"))
            {
                window.Measure(new Size(1380, 880));
                window.Arrange(new Rect(0, 0, 1380, 880));
                window.UpdateLayout();
                window.Close();
                return 0;
            }
            if (verify)
            {
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        var vm = (PanelModel)window.DataContext;
                        // 1. 内置 TCP 扫描验证
                        await vm.ConnectCommand.ExecuteAsync(null);
                        await vm.HomeCommand.ExecuteAsync(null);
                        vm.Rows = "5"; vm.Cols = "5"; vm.Step = "0.1"; vm.Speed = "100";
                        await vm.StartCommand.ExecuteAsync(null);
                        if (vm.Runs.Count == 0 || vm.Runs[0].State != "完成" || vm.Progress != 100)
                            throw new InvalidOperationException(vm.Notice);
                        if (vm.LiveResults.Count != 25 || vm.PerfAvgPointText == "-- ms")
                            throw new InvalidOperationException("实时耗时或曲线数据未更新。");
                        vm.ReviewCommand.Execute(null);
                        if (vm.Cells.Count != 25 || vm.Cells.Count(c => c.Value?.Ok == false) != 3 || vm.Preview == null)
                            throw new InvalidOperationException("回看结果不一致。");

                        // 2. 内置 gRPC 扫描 + 批次对比 + SQL 统计验证
                        vm.SelectedTransportMode = PanelModel.ModeEmbeddedGrpc;
                        await vm.ConnectCommand.ExecuteAsync(null);
                        await vm.HomeCommand.ExecuteAsync(null);
                        vm.Threshold = "240";
                        await vm.StartCommand.ExecuteAsync(null);
                        if (vm.Runs.Count < 2 || vm.LotStats.Count == 0)
                            throw new InvalidOperationException("gRPC 扫描或 SQL 统计未生成。");
                        vm.CompareBaseRun = vm.Runs[1];
                        vm.CompareTargetRun = vm.Runs[0];
                        vm.CompareCommand.Execute(null);
                        if (vm.CurrentComparison == null || vm.CurrentComparison.ImprovedCount != 3)
                            throw new InvalidOperationException("批次对比结果不符合预期。");

                        window.Close();
                        app.Shutdown(0);
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine(e);
                        app.Shutdown(1);
                    }
                });
                return app.Run();
            }
            return app.Run(window);
        }
        catch (Exception ex)
        {
            if (verify || args.Contains("--smoke")) throw;
            MessageBox.Show(ex.Message, "启动失败");
            return 1;
        }
    }
}
