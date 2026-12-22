using WaferInspector.Automation; // 复用桌面程序内置的协议实现。
await using var server = new PlatformServer(18761); // 仅监听本机。
Console.WriteLine($"平台已启动 127.0.0.1:{server.Port}。输入 D 断线、T 延迟、Q 退出。");
while (Console.ReadLine()?.Trim().ToUpperInvariant() is string cmd)
{
    if (cmd == "Q") break;
    if (cmd is "D" or "T") server.FailNext(cmd == "T");
}
