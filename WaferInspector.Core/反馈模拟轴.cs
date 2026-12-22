namespace WaferInspector.Core;  // 与普通模拟轴使用同一个接口。

public sealed class FeedbackAxis : IMotionAxis  // 仅用来演示位置反馈与目标值的区别。
{  // 复用普通模拟轴的行程检查和回零保护。
    private readonly FakeAxis _motor = new FakeAxis();  // 内部模拟器负责处理移动指令。
    public bool IsHomed => _motor.IsHomed;  // 从同一根轴读取回零标志。
    public double Position { get; private set; }  // 对外报告带有模拟偏差的位置。

    public void Home()  // 将回零点作为读数基准。
    {  // 回零后清除上次移动留下的偏差。
        _motor.Home();  // 重置运动位置。
        Position = _motor.Position;  // 原点读数为零。
    }  // 回零完成。

    public void MoveTo(double targetMm)  // 和普通轴接收同一条绝对定位指令。
    {  // 定位失败时不修改上一次反馈。
        _motor.MoveTo(targetMm);  // 同样拒绝未回零和超出行程的指令。
        Position = _motor.Position + 0.01;  // 人为加上百分之一毫米，方便观察多态。
    }  // 偏差仅用于演示，不代表设备精度或合格标准。

    public void Stop() => _motor.Stop();  // 停止时保留最后一次反馈。
    public void InvalidateHome() => _motor.InvalidateHome();  // 断连后必须重新回零。
}  // 结束反馈模拟轴。
