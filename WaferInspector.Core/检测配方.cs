namespace WaferInspector.Core;  // 将配方类型放入核心业务命名空间。

// 配方创建后只读，避免扫描中途换参数。单位直接写进属性名。
public sealed class Recipe  // 定义公开的配方类，密封修饰符禁止其他类继承它。
{  // 以下只读属性在创建配方时赋值。
    public string LotId { get; }  // 批次编号，用于追溯本次检测。
    public double SpeedMmPerSec { get; }  // 运动速度，单位为毫米每秒。
    public int Rows { get; }  // 扫描网格的行数。
    public int Columns { get; }  // 扫描网格的列数。
    public double StepMm { get; }  // 相邻扫描点之间的距离，单位为毫米。
    public double ExposureMs { get; }  // 相机曝光时间，单位为毫秒。

    public Recipe(string lotId, double speedMmPerSec, int rows, int columns,  // 构造函数接收批次号、运动速度、行数和列数。
        double stepMm, double exposureMs)  // 另外两个参数分别指定点间距和曝光时间。
    {  // 开始校验输入，校验失败就无法创建配方。
        ArgumentException.ThrowIfNullOrWhiteSpace(lotId);  // 拒绝空引用、空字符串以及全为空白的批次号。
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);  // 拒绝零行和负数行。
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);  // 拒绝零列和负数列。

        LotId = lotId.Trim();  // 去掉批次号首尾空白后保存。
        if (!double.IsFinite(speedMmPerSec) || speedMmPerSec < 1 || speedMmPerSec > 100)  // 仅速度使用这个范围，允许两端的值。
            throw new ArgumentOutOfRangeException(nameof(speedMmPerSec), speedMmPerSec, "速度必须在 1～100 mm/s 之间。");  // 让调用方知道哪项参数出错。

        SpeedMmPerSec = speedMmPerSec;  // 校验通过后保存到只读属性。
        Rows = rows;  // 保存已通过校验的行数。
        Columns = columns;  // 保存已通过校验的列数。
        StepMm = RequirePositive(stepMm, nameof(stepMm));  // 检查点间距为有限正数后保存。
        ExposureMs = RequirePositive(exposureMs, nameof(exposureMs));  // 检查曝光时间为有限正数后保存。
    }  // 构造完成，外部只能读取这些属性。

    public Recipe WithSpeed(double speedMmPerSec)  // 创建待生效配方，保留原配方的其他参数。
    {  // 复用构造函数，避免在不同入口重复编写校验规则。
        return new Recipe(LotId, speedMmPerSec, Rows, Columns, StepMm, ExposureMs);  // 新对象不会改变当前运行速度。
    }  // 调用者决定何时加载这份配方。

    private static double RequirePositive(double value, string parameter)  // 静态辅助方法只依赖传入的数值和参数名称。
    {  // 开始检查浮点参数。
        // NaN 与 0 比较不会得到 true，因此不能只判断 value <= 0。
        if (!double.IsFinite(value) || value <= 0)  // 排除非数值、无穷大、零和负数。
            throw new ArgumentOutOfRangeException(parameter, value, "必须是大于零的有限数。");  // 把出错参数名和实际输入值写进异常。

        return value;  // 校验通过，原样返回数值。
    }  // 结束正数校验方法。
}  // 结束配方类定义。
