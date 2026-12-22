using WaferInspector.GrpcService;

int port = args.Length > 0 && int.TryParse(args[0], out int custom) ? custom : 18762;
await using var host = await GrpcStageHost.StartAsync(port);
Console.WriteLine($"WaferInspector gRPC 设备通信服务已启动：{host.Address}");
Console.WriteLine("输入 D 注入下一次断线故障，T 注入超时延迟，Q 退出。");

while (Console.ReadLine()?.Trim().ToUpperInvariant() is string cmd)
{
    if (cmd == "Q") break;
    if (cmd is "D" or "T")
    {
        host.FailNext(cmd == "T");
        Console.WriteLine(cmd == "T" ? "已注入：下次请求超时延迟。" : "已注入：下次请求模拟断线。");
    }
}
