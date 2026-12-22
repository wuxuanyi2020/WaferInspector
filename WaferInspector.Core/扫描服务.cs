namespace WaferInspector.Core;  // 扫描服务负责把点位转换成轴指令。

public sealed class ScanService  // 本课只扫描第一行的 X 轴。
{  // 通过接口隔离具体的运动卡实现。
    private readonly IMotionAxis _axis;  // 保存外部传入的轴，扫描过程中不更换实例。

    public ScanService(IMotionAxis axis)  // 构造函数注入，调用方选择实际使用的轴。
    {  // 不在扫描流程中创建特定型号的控制器。
        ArgumentNullException.ThrowIfNull(axis);  // 缺少轴时立即说明错误。
        _axis = axis;  // 只复制引用，仍是外部那根轴。
    }  // 完成绑定。

    public ScanPoint MoveToColumn(Recipe recipe, int column)  // 列索引从零开始。
    {  // 使用配方的列数和步距生成水平点位。
        ArgumentNullException.ThrowIfNull(recipe);  // 没有配方无法计算点位。
        if (column < 0 || column >= recipe.Columns)  // 阻止超出网格的列号。
            throw new ArgumentOutOfRangeException(nameof(column));  // 检查失败不会发出移动指令。
        double targetMm = column * recipe.StepMm;  // 步距十毫米时，第零列为零，第一列为十。
        _axis.MoveTo(targetMm);  // 在这里按 F11，查看实际由哪个类执行移动。
        return new ScanPoint(column + 1, _axis.Position, 0);  // 点号从一开始，取轴的实际读数。
    }  // 仅在移动成功后返回点位。
}  // 后续可以扩展到两根轴。
