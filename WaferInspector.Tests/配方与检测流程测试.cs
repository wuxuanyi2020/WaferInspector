using WaferInspector.Core;  // 引入配方、设备及状态枚举。

namespace WaferInspector.Tests;  // 将检测用例归入测试命名空间。

public class InspectionTests  // 集中验证配方输入和设备运行规则。
{  // 开始定义检测流程测试。
    private static Recipe Sample() => new Recipe("LOT-001", 50, 5, 5, 10, 2);  // 每次调用都创建一份参数相同但对象独立的有效配方。

    [Fact]  // 标记正常创建配方的独立测试。
    public void ValidRecipe_PreservesSettings()  // 验证构造函数正确保存各项参数。
    {  // 开始核对配方内容。
        var recipe = Sample();  // 创建一份标准配方。
        Assert.Equal("LOT-001", recipe.LotId);  // 核对保存的批次号。
        Assert.Equal(50, recipe.SpeedMmPerSec);  // 核对速度为每秒五十毫米。
        Assert.Equal(25, recipe.Rows * recipe.Columns);  // 行数乘列数应得到二十五个点。
        Assert.Equal(10, recipe.StepMm);  // 核对相邻点间距为十毫米。
        Assert.Equal(2, recipe.ExposureMs);  // 核对相机曝光时间为两毫秒。
    }  // 结束正常配方测试。

    [Theory]  // 标记参数化测试，每组输入独立执行。
    [InlineData("")]  // 第一组传入空字符串。
    [InlineData("  ")]  // 第二组传入仅含空格的字符串。
    public void BlankLot_IsRejected(string lotId)  // 验证没有有效字符的批次号会被拒绝。
    {  // 开始执行当前批次号用例。
        Assert.Throws<ArgumentException>(() => new Recipe(lotId, 50, 5, 5, 10, 2));  // 把构造过程交给断言执行，期望抛出参数异常。
    }  // 结束批次号校验测试。

    [Theory]  // 使用多组速度值验证同一规则。
    [InlineData(0.99)]  // 略低于下界。
    [InlineData(100.01)]  // 略高于上界。
    [InlineData(150)]  // 课堂练习中的越界输入。
    [InlineData(0)]  // 测试零速度边界。
    [InlineData(-1)]  // 测试负速度。
    [InlineData(double.NaN)]  // 测试浮点数中的非数值。
    [InlineData(double.PositiveInfinity)]  // 测试正无穷大。
    public void InvalidSpeed_IsRejected(double speed)  // 验证非法速度不能生成配方。
    {  // 开始执行当前速度用例。
        Assert.Throws<ArgumentOutOfRangeException>("speedMmPerSec",  // 同时核对异常类型和出错的速度参数名。
            () => new Recipe("A", speed, 5, 5, 10, 2));  // 其余输入固定为合法值，只替换速度。
    }  // 结束速度校验测试。

    [Theory]  // 用多组数据验证不同参数的边界。
    [InlineData(0, 5, 10, 2, "rows")]  // 零行应报告行数错误。
    [InlineData(5, -1, 10, 2, "columns")]  // 负列数应报告列数错误。
    [InlineData(5, 5, 0, 2, "stepMm")]  // 零间距应报告点间距错误。
    [InlineData(5, 5, 10, -1, "exposureMs")]  // 负曝光时间应报告曝光参数错误。
    public void InvalidSettings_IdentifyParameter(int rows, int columns, double step, double exposure, string name)  // 接收四项待测数值和预期出错的参数名。
    {  // 开始验证错误定位是否准确。
        Assert.Throws<ArgumentOutOfRangeException>(name,  // 断言越界异常准确指出对应参数。
            () => new Recipe("A", 50, rows, columns, step, exposure));  // 用本组数据创建配方以触发校验。
    }  // 结束参数定位测试。

    [Fact]  // 标记启动条件测试。
    public void Start_RequiresReadyAndCannotReplaceActiveRecipe()  // 验证未连接不能启动、运行中不能覆盖配方。
    {  // 开始检查启动限制。
        var device = new Device();  // 创建未连接的设备。
        Assert.Throws<InvalidOperationException>(() => device.Start(Sample()));  // 断言未连接时启动会抛出操作异常。
        device.Connect();  // 建立连接并进入就绪状态。
        device.Home();  // D03 增加启动前置条件，连接后先回零。
        var original = Sample();  // 保存第一份配方的对象引用。
        device.Start(original);  // 使用第一份配方启动检测。
        device.Connect();  // 重复连接，验证运行状态不会被重置。
        Assert.Throws<InvalidOperationException>(() => device.Start(Sample()));  // 尝试用第二份配方启动，预期被拒绝。
        Assert.Same(original, device.ActiveRecipe);  // 确认设备仍持有原来的配方对象。
    }  // 结束重复启动测试。

    [Fact]  // 标记正常暂停和恢复场景。
    public void PauseAndResume_KeepBatchUntilStop()  // 验证暂停和继续保留批次，停止才清空批次。
    {  // 开始验证正常运行流程。
        var device = new Device();  // 创建独立设备实例。
        var recipe = Sample();  // 保存配方以便后面比较对象引用。
        device.Connect();  // 将设备切换到就绪状态。
        device.Home();  // D03 增加启动前置条件，连接后先回零。
        device.Start(recipe);  // 启动当前配方。
        device.Pause();  // 请求暂停检测。
        Assert.Equal(MachineState.Paused, device.State);  // 检查设备确实处于暂停状态。
        device.Resume();  // 恢复当前批次。
        Assert.Equal(MachineState.Running, device.State);  // 检查设备已恢复运行。
        Assert.Same(recipe, device.ActiveRecipe);  // 检查恢复前后仍是同一份配方。
        device.Stop();  // 主动结束批次。
        Assert.Equal(MachineState.Ready, device.State);  // 确认设备已准备好接收下一批。
        Assert.Null(device.ActiveRecipe);  // 确认停止后当前配方为空。
    }  // 结束暂停和继续测试。

    [Fact]  // 标记模拟掉线场景。
    public void ConnectionLoss_RequiresFreshStartAfterReconnect()  // 验证重连后必须重新启动批次。
    {  // 开始验证通信故障处理。
        var device = new Device();  // 新建设备以隔离其他用例。
        device.Connect();  // 模拟连接成功。
        device.Home();  // D03 增加启动前置条件，连接后先回零。
        device.Start(Sample());  // 启动一批检测。
        device.SimulateConnectionLoss();  // 在运行期间触发通信故障。
        Assert.False(device.IsConnected);  // 确认设备不再报告已连接。
        Assert.Equal(MachineState.Fault, device.State);  // 确认状态明确记录为故障。
        Assert.Null(device.ActiveRecipe);  // 确认中断批次的配方引用已被清除。
        Assert.Throws<InvalidOperationException>(() => device.Resume());  // 确认故障中无法直接继续检测。
        device.Connect();  // 模拟通信重新建立。
        device.Home();  // D03 增加启动前置条件，连接后先回零。
        Assert.Equal(MachineState.Ready, device.State);  // 确认重连只恢复到就绪状态。
        Assert.Throws<InvalidOperationException>(() => device.Resume());  // 确认重连后仍不能继续旧任务。
        device.Start(Sample());  // 显式传入新配方并启动。
        Assert.Equal(MachineState.Running, device.State);  // 确认新任务已经运行。
    }  // 结束掉线恢复测试。

    [Theory]  // 两个边界和范围内的小数都应被接受。
    [InlineData(1)]  // 最低速度。
    [InlineData(100)]  // 最高速度。
    [InlineData(80.5)]  // 合法的小数速度。
    public void WithSpeed_AcceptsValidSpeed(double speed)  // 验证新配方保留输入值。
    {  // 通过复制入口调用构造函数。
        Assert.Equal(speed, Sample().WithSpeed(speed).SpeedMmPerSec);  // 不截断小数。
    }  // 结束边界测试。

    [Fact]  // 验证一次完整的待生效配方切换。
    public void PendingSpeed_TakesEffectOnlyAfterRestart()  // 非法输入和新配方都不能改变运行中的设备。
    {  // 用不同于默认值的参数检查复制行为。
        var device = new Device();  // 新建模拟设备。
        var original = new Recipe("LOT-002", 50, 3, 4, 7, 0.5);  // 曝光时间允许小于一毫秒。
        device.Connect();  // 进入就绪状态。
        device.Home();  // D03 增加启动前置条件，连接后先回零。
        device.Start(original);  // 加载旧配方。
        Assert.Throws<ArgumentOutOfRangeException>(() => original.WithSpeed(150));  // 拒绝越界速度。
        var pending = original.WithSpeed(80);  // 创建待生效配方。
        Assert.NotNull(device.ActiveRecipe);  // 确认加载成功后再读取速度。
        Assert.Same(original, device.ActiveRecipe);  // 确认设备仍引用旧对象。
        Assert.Equal(50, device.ActiveRecipe.SpeedMmPerSec);  // 原对象速度不变。
        Assert.Equal((original.LotId, original.Rows, original.Columns, original.StepMm, original.ExposureMs),  // 原批次的其他参数。
            (pending.LotId, pending.Rows, pending.Columns, pending.StepMm, pending.ExposureMs));  // 新配方只改变速度。
        device.Stop();  // 批次结束。
        Assert.Null(device.ActiveRecipe);  // 清空当前配方。
        device.Start(pending);  // 显式启动新配方。
        Assert.NotNull(device.ActiveRecipe);  // 确认加载成功后再读取速度。
        Assert.Same(pending, device.ActiveRecipe);  // 核对对象引用。
        Assert.Equal(80, device.ActiveRecipe.SpeedMmPerSec);  // 此时才使用新速度。
    }  // 结束切换测试。

}  // 结束配方与检测流程测试类。
