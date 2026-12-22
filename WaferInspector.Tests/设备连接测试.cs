using WaferInspector.Core;  // 引入待测试的设备类。

namespace WaferInspector.Tests;  // 把本文件归入测试项目的命名空间。

public class DeviceTests  // 集中验证设备的基本连接行为。
{  // 开始定义连接测试用例。
    [Fact]  // 标记一个无需传入参数的独立测试。
    public void NewDevice_IsDisconnected()  // 验证新设备默认没有连接。
    {  // 开始验证初始状态。
        Device device = new Device();  // 新建设备，不执行任何连接操作。

        Assert.False(device.IsConnected);  // 断言初始连接标志为假。
    }  // 结束初始状态测试。

    [Fact]  // 标记连接成功场景的独立测试。
    public void Connect_SetsIsConnectedToTrue()  // 验证连接操作会更新连接标志。
    {  // 开始验证连接过程。
        Device device = new Device();  // 为本次测试单独创建设备。

        device.Connect();  // 执行一次连接操作。

        Assert.True(device.IsConnected);  // 断言连接标志变为真。
    }  // 结束连接测试。

    [Fact]  // 标记断开连接场景的独立测试。
    public void Disconnect_SetsIsConnectedToFalse()  // 验证主动断开后连接标志会变为假。
    {  // 开始验证断开过程。
        Device device = new Device();  // 创建本次测试专用的设备。
        device.Connect();  // 先连接，避免从未连接状态直接测试断开。

        Assert.True(device.IsConnected);  // 确认断开操作之前设备确实已连接。

        device.Disconnect();  // 执行待验证的断开操作。

        Assert.False(device.IsConnected);  // 断言设备已不再连接。
    }  // 结束断开测试。
}  // 结束设备连接测试类。
