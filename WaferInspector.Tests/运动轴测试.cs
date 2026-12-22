using WaferInspector.Core;  // 引入设备和轴接口。

namespace WaferInspector.Tests;  // 轴和整机的自动化测试。

public class MotionAxisTests  // 每个用例创建独立轴，互不影响。
{  // 先单测轴，再测试与设备的配合。
    private static Recipe Sample() => new Recipe("X-01", 50, 1, 5, 10, 2);  // 一行五列，步距十毫米。

    [Fact]  // 初始零值不能代替回零。
    public void MoveBeforeHome_IsRejected()  // 未建立坐标系不得移动。
    {  // 从接口调用虚拟轴。
        IMotionAxis axis = new FakeAxis();  // 此时位置字段默认为零。
        Assert.False(axis.IsHomed);  // 原点仍不可信。
        Assert.Throws<InvalidOperationException>(() => axis.MoveTo(10));  // 必须拒绝。
        Assert.Equal(0, axis.Position);  // 失败后不能改变位置。
    }  // 结束回零保护测试。

    [Fact]  // 验证绝对定位、停止和再次回零。
    public void HomeThenMove_UsesAbsolutePosition()  // 两次移动到十毫米不能叠加。
    {  // 新建虚拟轴。
        var axis = new FakeAxis();  // 保留具体类型以读取模拟停止标志。
        axis.Home();  // 建立原点。
        axis.MoveTo(10);  // 首次到位。
        axis.MoveTo(10);  // 再次指定相同的绝对坐标。
        axis.Stop();  // 正常停止保持坐标。
        Assert.True(axis.IsStopped);  // 当前已静止。
        Assert.True(axis.IsHomed);  // 原点仍有效。
        Assert.Equal(10, axis.Position);  // 位置没有累加。
        axis.Home();  // 从十毫米重新回零。
        Assert.Equal(0, axis.Position);  // 位置恢复为零。
    }  // 结束绝对定位测试。

    [Theory]  // 覆盖行程和浮点数异常。
    [InlineData(-1)]  // 负方向越界。
    [InlineData(300.01)]  // 超出正向行程。
    [InlineData(double.NaN)]  // 非数值。
    [InlineData(double.PositiveInfinity)]  // 正无穷。
    public void InvalidTarget_PreservesPosition(double target)  // 失败不能伪造到位。
    {  // 先移动到行程上界。
        var axis = new FakeAxis();  // 行程零至三百毫米。
        axis.Home();  // 回零。
        axis.MoveTo(300);  // 上界本身允许到达。
        Assert.Throws<ArgumentOutOfRangeException>(() => axis.MoveTo(target));  // 非法指令被拒绝。
        Assert.Equal(300, axis.Position);  // 上一次有效坐标不变。
    }  // 结束越界测试。

    [Fact]  // 验证整机约束。
    public void Device_GuardsHomeStartAndScan()  // 连接、回零、启动的顺序不能颠倒。
    {  // 同时观察设备和外部轴。
        var axis = new FakeAxis();  // 创建一根具体轴。
        var device = new Device(axis);  // 把轴注入设备。
        Assert.Throws<InvalidOperationException>(device.Home);  // 断开时不能回零。
        device.Connect();  // 已连接仍不具备启动条件。
        Assert.Throws<InvalidOperationException>(() => device.Start(Sample()));  // 未回零拒绝启动。
        Assert.Null(device.ActiveRecipe);  // 启动失败没有加载配方。
        device.Home();  // 回零后仍需启动批次。
        Assert.Throws<InvalidOperationException>(() => device.ScanColumn(0));  // 就绪不等于运行中。
        device.Start(Sample());  // 开始扫描。
        Assert.Equal(new ScanPoint(2, 10, 0), device.ScanColumn(1));  // 第一行的第二点为十毫米。
        Assert.Throws<ArgumentOutOfRangeException>(() => device.ScanColumn(5));  // 五列的最大索引是四。
        Assert.Throws<InvalidOperationException>(device.Home);  // 运行中不能重置原点。
        device.Pause();  // 暂停保留坐标。
        Assert.Throws<InvalidOperationException>(() => device.ScanColumn(2));  // 暂停时不得扫描。
        Assert.Equal(10, axis.Position);  // 失败的指令均未移动轴。
    }  // 结束整机检查。

    [Theory]  // 两种断连都需要重新回零。
    [InlineData(true)]  // 暂停期间发生通信故障。
    [InlineData(false)]  // 主动断开。
    public void Reconnect_RequiresHomeAgain(bool fault)  // 重连不能直接恢复定位。
    {  // 从已回零设备开始。
        var axis = new FakeAxis();  // 创建虚拟轴。
        var device = new Device(axis);  // 设备与测试共享轴实例。
        device.Connect();  // 连接。
        device.Home();  // 第一次回零。
        device.Start(Sample());  // 启动批次。
        device.ScanColumn(1);  // 移至十毫米。
        device.Pause();  // 暂停后断开连接。
        if (fault) device.SimulateConnectionLoss();  // 模拟故障。
        else device.Disconnect();  // 模拟主动断开。
        Assert.False(axis.IsHomed);  // 旧坐标不再可信。
        device.Connect();  // 重连只恢复就绪。
        Assert.Throws<InvalidOperationException>(device.Resume);  // 不能继续旧批次。
        Assert.Throws<InvalidOperationException>(() => device.Start(Sample()));  // 回零前不能启动。
        device.Home();  // 重新建立坐标系。
        device.Start(Sample());  // 允许新批次。
        Assert.Equal(0, axis.Position);  // 重新从原点开始。
    }  // 结束重连测试。

    [Fact]  // 用另一种实现验证多态。
    public void ScanService_UsesInjectedAxisFeedback()  // 结果应读取轴反馈，不直接复制目标。
    {  // 模拟另一种轴的读数具有微小偏差。
        var axis = new FeedbackAxis();  // 复用第三课控制台演示的反馈轴。
        axis.Home();  // 建立原点。
        var scanner = new ScanService(axis);  // 扫描服务不需要修改。
        var point = scanner.MoveToColumn(Sample(), 1);  // 命令为十毫米。
        Assert.Equal(10.01, point.Xmm, 6);  // 验证读取的是反馈值。
    }  // 结束接口替换测试。

    [Theory]  // 验证两种实现都能通过同一个设备完成扫描。
    [InlineData(false, 10.00)]  // 普通模拟轴的读数与目标一致。
    [InlineData(true, 10.01)]  // 第二种轴返回带偏差的读数。
    public void SameDeviceFlow_ReadsSelectedAxis(bool useFeedback, double expected)  // 只在组装时选择轴。
    {  // 实际设备和扫描服务无需区分轴类型。
        IMotionAxis axis = useFeedback ? new FeedbackAxis() : new FakeAxis();  // 用接口保存实际对象。
        var device = new Device(axis);  // 注入同一根轴。
        device.Connect();  // 设备已连接。
        Assert.Throws<InvalidOperationException>(() => device.Start(Sample()));  // 未回零不能启动。
        Assert.Null(device.ActiveRecipe);  // 确认启动失败没有加载配方。
        device.Home();  // 回零后再次尝试。
        Assert.True(axis.IsHomed);  // 证明外部引用观察到同一个对象的变化。
        device.Start(Sample());  // 加载有效配方。
        Assert.Equal(expected, device.ScanColumn(1).Xmm, 6);  // 核对两种轴的反馈。
        device.Stop();  // 停止检测。
        Assert.Equal(MachineState.Ready, device.State);  // 回到就绪状态。
    }  // 结束多态验证。

    [Fact]  // 验证失败指令和断连不会伪造新读数。
    public void FeedbackAxis_RejectsInvalidMoveAndResetsOnHome()  // 检查另一种实现的边界行为。
    {  // 使用接口操作反馈轴。
        IMotionAxis axis = new FeedbackAxis();  // 初始未回零。
        Assert.Throws<InvalidOperationException>(() => axis.MoveTo(10));  // 未回零时不能定位。
        axis.Home();  // 建立有效原点。
        axis.MoveTo(10);  // 得到首次反馈。
        Assert.Throws<ArgumentOutOfRangeException>(() => axis.MoveTo(301));  // 拒绝超出行程的目标。
        Assert.Equal(10.01, axis.Position, 6);  // 失败后保留上一次读数。
        axis.InvalidateHome();  // 模拟通信中断。
        Assert.False(axis.IsHomed);  // 原点不再有效。
        axis.Home();  // 重连后的回零动作。
        Assert.Equal(0, axis.Position);  // 重新回到原点。
    }  // 结束反馈测试。
}  // 结束运动轴测试。
