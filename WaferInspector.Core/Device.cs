namespace WaferInspector.Core;

public class Device
{
    // 外部可以读取连接状态，只有 Device 类内部可以修改它。
    public bool IsConnected { get; private set; } = false;
    public string DeviceName { get; set; } = "晶圆检测仪";
    public void Connect()
    {
        // 第一天只模拟连接成功，不访问真实硬件。
        IsConnected = true;
    }
    public void Disconnect()
    {

        IsConnected = false;
    }
}
