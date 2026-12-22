namespace WaferInspector.Core;  // 将状态、点位和结果归入核心业务命名空间。

public enum MachineState { Disconnected, Ready, Running, Paused, Fault }  // 枚举限定五种设备状态，依次为未连接、就绪、运行、暂停和故障。

public record ScanPoint(int Number, double Xmm, double Ymm);  // 位置记录保存点号和以毫米为单位的横纵坐标。
public record InspectResult(ScanPoint Point, bool IsOk);  // 结果记录关联检测点，布尔值为真表示合格。
