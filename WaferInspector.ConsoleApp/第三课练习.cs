using WaferInspector.Core;  // 引入项目中的设备、配方和运动轴。

internal static class Day03Lesson  // 第三课入口，比较两个接口实现。
{  // 两次实验使用同一份配方。
    public static void Run()  // 从主程序进入这里。
    {  // 两列相隔十毫米，列号从零开始。
        var recipe = new Recipe("D03", 50, 1, 2, 10, 2);  // 第二列的目标位置为十毫米。
        Console.WriteLine("D03 ｜ 同一个扫描流程，两种模拟轴");  // 提示观察重点。
        RunOnce(new FakeAxis(), recipe);  // 第一次使用普通模拟轴。
        RunOnce(new FeedbackAxis(), recipe);  // 第二次只更换传入的对象。
    }  // 两次实验结束。

    private static void RunOnce(IMotionAxis axis, Recipe recipe)  // 形参只要求对象实现运动轴接口。
    {  // 这里没有判断厂商品牌或具体轴类型。
        var device = new Device(axis);  // 传入已有的轴，设备和扫描服务共用这个对象。
        device.Connect();  // 连接只表示设备可以通信。
        Console.WriteLine($"\n{axis.GetType().Name} ｜ 已连接 {device.IsConnected}，已回零 {axis.IsHomed}，位置读数 {axis.Position} mm");  // 查看对象类型和初始状态。
        try  // 先验证未回零时能否误启动。
        {  // 只模拟一次错误操作。
            device.Start(recipe);  // 预期被设备拒绝，不能加载配方。
        }  // 未回零保护应在这里之前生效。
        catch (InvalidOperationException ex)  // 处理模拟启动被拒绝的异常。
        {  // 继续执行下面的正确操作。
            Console.WriteLine($"启动被拒绝：{ex.Message}");  // 将原因显示在控制台。
        }  // 结束故障演示。

        device.Home();  // 在此按 F9，再用 F10 观察 axis.IsHomed。
        Console.WriteLine($"回零后 ｜ 已回零 {axis.IsHomed}，位置读数 {axis.Position} mm");  // 对比初始读数。
        device.Start(recipe);  // 已连接且已回零，现在可以加载配方。
        ScanPoint point = device.ScanColumn(1);  // 进入扫描服务，调用实际对象的 MoveTo。
        Console.WriteLine($"第 {point.Number} 点 ｜ 目标 {recipe.StepMm:F2} mm，反馈 {point.Xmm:F2} mm");  // 对比目标和反馈。
        device.Stop();  // 结束本次实验，清空设备上的配方引用。
    }  // 结束同一段扫描流程。
}  // 本课没有驱动真实硬件。
