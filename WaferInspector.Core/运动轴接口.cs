namespace WaferInspector.Core;  // 业务层只依赖这组动作，不需要厂商的 SDK。

public interface IMotionAxis  // 一根运动轴必须提供的能力。
{  // 位置采用毫米，所有位置指令都是绝对坐标。
    double Position { get; }  // 最近一次确认的位置，未回零时不能当作有效坐标。
    bool IsHomed { get; }  // 当前是否有可信的原点。
    void Home();  // 建立原点，成功后位置为零。
    void MoveTo(double targetMm);  // 移动到目标位置，本课在方法返回时已经到位。
    void Stop();  // 停止轴，保留已确认的位置。
    void InvalidateHome();  // 通信中断后，丢弃原点有效标志。
}  // 更换运动控制卡时，由对应的适配器实现这些成员。
