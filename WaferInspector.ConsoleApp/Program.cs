using WaferInspector.Core;

Device device = new Device();
Console.WriteLine($"连接前：{device.IsConnected}");

// 在下一行打断点，按 F10 执行连接，或按 F11 进入方法内部。
device.Connect();

Console.WriteLine($"连接后：{device.IsConnected}");

device.Disconnect();

Console.WriteLine($"断开连接后：{device.IsConnected}");

Console.WriteLine($"设备名称：{device.DeviceName}");