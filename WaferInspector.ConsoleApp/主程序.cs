using WaferInspector.Core;  // 引入设备、配方和检测结果所在的命名空间。

bool runLesson = args.Contains("--day3");  // 自动验证时可直接进入第三课。
if (args.Length == 0 && !Console.IsInputRedirected)  // 在 VS 启动时显示课程选择，保留原有管道输入。
{  // 选择后只执行一条学习流程。
    Console.WriteLine("回车：D03 运动轴练习　｜　输入 2 再回车：配方切换和掉线演示");  // 默认进入第三课。
    runLesson = Console.ReadLine()?.Trim() != "2";  // 只有选择第二项才进入原流程。
}  // 课程选择结束。
if (runLesson)  // 不需要在两个练习之间修改源码。
{  // 本课只使用模拟轴。
    Day03Lesson.Run();  // 按 F11 进入第三课练习.cs。
    return;  // 练习结束，不再要求输入配方速度。
}  // 下面是原有的综合演示。

IMotionAxis axis = new FakeAxis();  // 更换轴实现时只需修改对象的创建位置。
Device device = new Device(axis);  // 创建设备实例，初始状态是未连接。
Console.WriteLine($"连接前：{device.IsConnected}");  // 用字符串插值显示连接前的布尔值。

// 在下一行打断点，按 F10 执行连接，或按 F11 进入方法内部。
device.Connect();  // 模拟连接，设备进入就绪状态。

Console.WriteLine($"连接后：{device.IsConnected}");  // 读取连接结果，此时应为真。

device.Disconnect();  // 主动断开连接，清空当前批次。

Console.WriteLine($"断开连接后：{device.IsConnected}");  // 再次读取连接标志，验证断开成功。

Console.WriteLine($"设备名称：{device.DeviceName}");  // 读取设备名称的默认值。
// D02：单步进入 Recipe 构造函数，观察参数怎样变成只读属性。
var recipe = new Recipe("LOT-001", 50, 5, 5, 10, 2);  // 初始速度为每秒五十毫米。
Console.WriteLine($"批次 {recipe.LotId}，{recipe.Rows}×{recipe.Columns} 点，速度 {recipe.SpeedMmPerSec} mm/s");  // 从配方的只读属性中读取参数并打印。

device.Connect();  // 复用刚才的设备，重新连接。
ShowState("连接");  // 打印就绪状态，此时尚未加载批次。
Console.WriteLine($"已连接：{device.IsConnected}，已回零：{axis.IsHomed}");  // 对比连接状态与轴状态。
try  // 故意演示一次未回零移动。
{  // 此时没有加载配方，也没有执行实际定位。
    axis.MoveTo(10);  // 预期被虚拟轴拒绝。
}  // 回零保护生效时会进入下方处理。
catch (InvalidOperationException ex)  // 只捕获这次演示的操作错误。
{  // 提示下一步应回零。
    Console.WriteLine($"预期拦截：{ex.Message}");  // 显示轴拒绝指令的原因。
}  // 继续正常流程。
device.Home();  // 设备和扫描服务引用同一根轴。
Console.WriteLine($"回零完成：X = {axis.Position} mm");  // 此时坐标零有效。
device.Start(recipe);  // 传入配方，启动模拟检测。
ShowState("启动");  // 确认设备进入运行状态并显示批次号。

for (int column = 0; column < 2; column++)  // 演示当前五列配方的前两个点。
{  // 每次调用都通过同一个扫描服务和同一根虚拟轴。
    ScanPoint point = device.ScanColumn(column);  // 第二次循环定位到十毫米。
    var result = new InspectResult(point, IsOk: true);  // 模拟合格结果，尚未接入相机。
    Console.WriteLine($"模拟点位 {point.Number}：X = {point.Xmm} mm，{(result.IsOk ? "OK" : "NG")}");  // 显示轴反馈。
}  // 后续沿用 D02 的暂停和配方切换。
device.Pause();  // 暂停扫描，保留当前配方。
ShowState("暂停");  // 查看暂停时的批次号。
device.Resume();  // 从暂停状态恢复运行。
ShowState("继续");  // 核对恢复前后是否仍是同一批次。

Recipe pendingRecipe;  // 先声明在循环外，退出循环后仍能使用新配方。
while (true)  // 只有新配方通过校验才进入下一步。
{  // 当前设备仍处于运行状态。
    Console.Write("请输入新的检测速度（1～100 mm/s）：");  // 提示可接受的速度范围。
    string? input = Console.ReadLine();  // 读取一整行，输入流结束时返回空引用。
    if (input is null)  // 输入已关闭时不能继续反复读取。
    {  // 结束本次模拟。
        device.Stop();  // 停止当前批次，不切换配方。
        return;  // 退出主程序。
    }  // 正常输入继续解析。

    if (!double.TryParse(input, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double speed))  // 按本机小数格式解析，禁止把逗号误当千位分隔符。
    {  // 输入格式错误时无需创建配方。
        Console.WriteLine("请输入有效数字！");  // 例如输入字母会走到这里。
        continue;  // 回到循环开头重新输入。
    }  // 解析成功后再检查数值范围。

    try  // 尝试从当前配方复制出一个新对象。
    {  // 在下一行按 F11 可以进入配方创建过程。
        pendingRecipe = recipe.WithSpeed(speed);  // 仅替换速度，不改设备正在使用的配方。
        break;  // 构造成功才离开输入循环。
    }  // 超出范围时跳过上面的退出语句。
    catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "speedMmPerSec")  // 只处理可由速度输入修正的异常。
    {  // 原配方没有被替换。
        Console.WriteLine(ex.Message);  // 显示参数名、实际值和允许范围。
    }  // 自动开始下一轮输入。
}  // 此时已有合法的待生效配方。

Console.WriteLine($"当前运行速度：{device.ActiveRecipe?.SpeedMmPerSec} mm/s");  // 从设备读取，仍为五十。
Console.WriteLine($"待生效速度：{pendingRecipe.SpeedMmPerSec} mm/s");  // 从新对象读取，尚未下发。
Console.WriteLine("按回车模拟当前批次完成，再停止并重新启动。");  // 留出观察两个配方的时间。
if (Console.ReadLine() is null)  // 输入流关闭时不启动下一批。
{  // 取消切换。
    device.Stop();  // 结束当前批次。
    return;  // 退出模拟。
}  // 收到输入后执行切换。
device.Stop();  // 在这里按 F9，观察停止时设备清空当前配方。
ShowState("停止");  // 此时设备就绪，待生效配方仍在局部变量中。
device.Start(pendingRecipe);  // 设备只在这一步开始使用新速度。
ShowState("重新启动");  // 检查状态是否回到运行中。
Console.WriteLine($"当前运行速度：{device.ActiveRecipe?.SpeedMmPerSec} mm/s");  // 验证新速度已生效。

Console.WriteLine("输入 F 后按回车可演示掉线恢复，直接回车结束。");  // 故障演示独立于正常切换。
if (string.Equals(Console.ReadLine(), "F", StringComparison.OrdinalIgnoreCase))  // 接受大小写两种输入。
{  // 只有选择故障练习时才会中断模拟连接。
    // 调试练习：在下一行按 F9，按 F10 后观察 State 和 ActiveRecipe。
    device.SimulateConnectionLoss();  // 模拟运行中通信中断，观察配方何时被清空。
    ShowState("掉线");  // 显示故障状态和已清空的批次号。
    try  // 尝试在故障状态下继续，验证设备会拒绝请求。
    {  // 开始执行可能抛出异常的操作。
        device.Resume();  // 故意发出继续命令，触发状态检查。
    }  // 结束尝试执行的代码块。
    catch (InvalidOperationException ex)  // 只捕获操作顺序不合法产生的异常。
    {  // 开始处理被拒绝的请求。
        Console.WriteLine($"已拦截继续请求：{ex.Message}");  // 打印异常中记录的实际状态和要求状态。
    }  // 处理结束，程序可以接着演示重连。

    device.Connect();  // 重新建立连接，不自动启动原批次。
    ShowState("重连");  // 检查设备已就绪且当前批次为空。
    device.Home();  // 掉线使原点失效，重连后先回零。
    Console.WriteLine($"重连后回零：X = {axis.Position} mm");  // 核对原点。
    device.Start(pendingRecipe);  // 使用本地仍保存的配方重新开始检测。
    ShowState("重新启动");  // 显示新启动的批次。
}  // 故障演示结束。
device.Stop();  // 停止检测并清空设备上的配方引用。
ShowState("停止");  // 确认停止后设备仍然保持连接。

void ShowState(string action)  // 定义局部函数，接收本次操作的中文名称。
{  // 开始读取外层变量中的设备信息。
    Console.WriteLine($"{action} → {device.State}，当前批次：{device.ActiveRecipe?.LotId ?? "无"}");  // 用空条件运算符安全读取批次号，空值时显示“无”。
}  // 结束状态输出函数。
