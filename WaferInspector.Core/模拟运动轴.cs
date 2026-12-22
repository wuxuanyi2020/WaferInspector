namespace WaferInspector.Core;  // 虚拟轴只在内存中运行。

public sealed class FakeAxis : IMotionAxis  // 用普通 C# 对象模拟运动轴。
{  // 每个实例独立保存自己的位置与回零标志。
    public double Position { get; private set; }  // 外部可以读位置，不能直接改坐标。
    public bool IsHomed { get; private set; }  // 初始为假，即使位置字段恰好为零。
    public bool IsStopped { get; private set; } = true;  // 记录模拟轴是否已停止。

    public void Home()  // 回零建立坐标系。
    {  // 当前模型不模拟时间和加减速。
        Position = 0;  // 在参考点将坐标设为零。
        IsHomed = true;  // 此时原点才有效。
        IsStopped = true;  // 回零动作已结束。
    }  // 允许后续定位。

    public void MoveTo(double targetMm)  // 先检查条件，再更新位置。
    {  // 即使绕过业务层直接调用虚拟轴，也必须通过检查。
        if (!IsHomed)  // 已连接不代表已回零。
            throw new InvalidOperationException("运动轴未回零，拒绝移动。");  // 拒绝执行并保持原坐标。
        if (!double.IsFinite(targetMm) || targetMm < 0 || targetMm > 300)  // 此虚拟轴行程为零至三百毫米。
            throw new ArgumentOutOfRangeException(nameof(targetMm), targetMm, "目标位置必须在 0～300 mm 内。");  // 禁止无效坐标。
        IsStopped = false;  // 可单步观察这次同步运动的开始。
        Position = targetMm;  // 直接更新到目标位置，D06 再加入运动耗时。
        Stop();  // 同步定位完成后保持静止。
    }  // 返回时位置已经更新。

    public void Stop() => IsStopped = true;  // 停止不会清除坐标或回零标志。
    public void InvalidateHome()  // 模拟掉线后坐标系失效。
    {  // 保留最后一次位置，仅供诊断。
        Stop();  // 结束模拟运动。
        IsHomed = false;  // 重连后需要重新回零。
    }  // 不把掉线误当成回到零点。
}  // 不涉及真实硬件。
