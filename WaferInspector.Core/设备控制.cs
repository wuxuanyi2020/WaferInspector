namespace WaferInspector.Core;  // 把设备类放入核心业务命名空间。

public class Device  // 定义可由控制台和测试项目使用的设备类。
{  // 以下属性和方法属于同一个设备实例。
    private readonly IMotionAxis _axis;  // 整机与扫描服务共用一根轴。
    private readonly ScanService _scanner;  // 点位换算交给扫描服务。

    public Device() : this(new FakeAxis()) { }  // 保留原来的无参创建方式，默认使用模拟轴。
    public Device(IMotionAxis axis)  // 主程序可以指定任意实现接口的轴。
    {  // 同一个对象同时服务于回零和定位。
        ArgumentNullException.ThrowIfNull(axis);  // 不接受空引用。
        _axis = axis;  // 用于回零、停轴及失效处理。
        _scanner = new ScanService(axis);  // 业务层只知道接口。
    }  // 连接与回零仍需显式执行。

    public void Home()  // 只有已连接且空闲时才能回零。
    {  // 不允许在运行或暂停期间改变坐标系。
        RequireState(MachineState.Ready);  // 先核对整机状态。
        _axis.Home();  // 把回零交给传入的运动轴。
    }  // 回零不会自动启动批次。

    public ScanPoint ScanColumn(int column)  // 控制台通过设备发起扫描。
    {  // 仅允许正在运行的批次发出定位请求。
        RequireState(MachineState.Running);  // 暂停或掉线时禁止移动。
        return _scanner.MoveToColumn(ActiveRecipe!, column);  // 进入运行态前已由 Start 保存非空配方。
    }  // 返回实际到达的点位。

    public string DeviceName { get; set; } = "晶圆检测仪";  // 允许外部读写设备名称，并提供默认名称。
    public MachineState State { get; private set; } = MachineState.Disconnected;  // 状态可公开读取，只有设备内部能修改，初始为未连接。

    // 本例只模拟通信故障。由状态推导连接标志，避免两个属性互相矛盾。
    public bool IsConnected => State is MachineState.Ready or MachineState.Running or MachineState.Paused;  // 每次读取时判断设备是否处于就绪、运行或暂停状态。
    public Recipe? ActiveRecipe { get; private set; }  // 问号表示允许为空，只有设备内部能切换当前配方。

    public void Connect()  // 定义连接方法，不需要参数也不返回结果。
    {  // 开始处理连接请求。
        // 重连只恢复就绪，不能自动恢复中断的批次。
        if (!IsConnected)  // 感叹号表示取反，仅未连接时才改变状态。
            State = MachineState.Ready;  // 模拟连接成功，设备等待启动命令。
    }  // 结束连接，重复连接不会打断正在运行的任务。

    public void Disconnect()  // 定义主动断开连接的方法。
    {  // 开始执行主动断开流程。
        _axis.InvalidateHome();  // 断开连接后要求重新回零。
        ActiveRecipe = null;  // 清除设备保存的配方引用。
        State = MachineState.Disconnected;  // 切换为未连接，区别于意外掉线。
    }  // 结束主动断开流程。

    public void Start(Recipe recipe)  // 启动检测时必须传入一份配方。
    {  // 开始检查启动条件。
        ArgumentNullException.ThrowIfNull(recipe);  // 调用方传入空引用时立即抛出异常。
        RequireState(MachineState.Ready);  // 仅就绪状态允许启动，防止重复启动。
        if (!_axis.IsHomed)  // 即使设备已就绪，也要单独检查轴的原点。
            throw new InvalidOperationException("请先回零，再启动检测。");  // 失败时不加载配方。
        ActiveRecipe = recipe;  // 保存这次检测使用的配方对象。
        State = MachineState.Running;  // 标记设备正在运行。
    }  // 结束启动流程。

    public void Pause()  // 定义暂停操作。
    {  // 开始检查暂停条件。
        RequireState(MachineState.Running);  // 只能暂停正在运行的设备。
        State = MachineState.Paused;  // 切换到暂停状态，保留当前配方。
    }  // 结束暂停流程。

    public void Resume()  // 定义继续运行的操作。
    {  // 开始检查继续条件。
        RequireState(MachineState.Paused);  // 只允许从暂停状态继续，故障和就绪均不允许。
        State = MachineState.Running;  // 恢复运行，沿用原来的批次。
    }  // 结束继续流程。

    public void Stop()  // 定义停止当前批次的操作。
    {  // 开始检查停止条件。
        if (State is not (MachineState.Running or MachineState.Paused))  // 判断当前状态是否既不属于运行也不属于暂停。
            throw new InvalidOperationException($"当前状态为 {State}，没有可停止的批次。");  // 没有活动批次时拒绝停止，并说明原因。

        _axis.Stop();  // 正常停止保留回零状态，下一批可以复用。
        ActiveRecipe = null;  // 解除设备与当前配方的关联。
        State = MachineState.Ready;  // 回到就绪状态，仍可启动下一批。
    }  // 结束停止流程。

    public void SimulateConnectionLoss()  // 提供可重复触发的模拟通信故障。
    {  // 开始模拟掉线。
        if (!IsConnected)  // 先确认设备此前确实已连接。
            throw new InvalidOperationException("尚未连接，无法模拟掉线。");  // 未建立连接时无法模拟连接丢失。

        _axis.InvalidateHome();  // 通信故障后不再信任旧坐标。
        ActiveRecipe = null;  // 丢弃中断批次的配方引用，禁止原地继续。
        State = MachineState.Fault;  // 记录故障，让连接标志随之变为假。
    }  // 结束掉线模拟。

    private void RequireState(MachineState expected)  // 定义仅供类内部调用的状态校验方法。
    {  // 开始比较当前状态与所需状态。
        if (State != expected)  // 两者不相等时执行下一行。
            throw new InvalidOperationException($"当前状态为 {State}，操作要求 {expected}。");  // 抛出异常，中断调用者后续的状态修改。
    }  // 校验通过时正常返回调用位置。
}  // 结束设备类定义。
