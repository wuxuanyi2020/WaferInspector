using WaferInspector.Core;

namespace WaferInspector.Tests;

public class DeviceTests
{
    [Fact]
    public void NewDevice_IsDisconnected()
    {
        Device device = new Device();

        Assert.False(device.IsConnected);
    }

    [Fact]
    public void Connect_SetsIsConnectedToTrue()
    {
        Device device = new Device();

        device.Connect();

        Assert.True(device.IsConnected);
    }

    [Fact]
    public void Disconnect_SetsIsConnectedToFalse()
    {
        Device device = new Device();
        device.Connect();

        Assert.True(device.IsConnected);

        device.Disconnect();

        Assert.False(device.IsConnected);
    }
}
