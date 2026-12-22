# WaferInspector · 晶圆点位检测上位机系统

Windows / .NET 10 / WPF / CommunityToolkit.Mvvm / ScottPlot 5 / Microsoft.Data.Sqlite / gRPC / Serilog。面向半导体工业设备上位机场景的综合型仿真系统，默认零硬件即可完整演示。

## 核心功能

1. **XY 蛇形扫描与视觉灰度样片判定**：支持连接、回零、点间暂停/继续、停止与通信故障（断线/超时）注入，保留 64×64 Gray8 样片点击查看与下批生效配方机制。
2. **实时检测数据曲线（ScottPlot 5）**：
   - 实时亮点数趋势曲线 + NG 门限参考虚线 + NG 缺陷点橙红高亮标注；
   - 实时单点运行耗时曲线（运动定位 / 拍照判定 / 单点总耗时 ms）。
3. **实时运行耗时统计（性能分析、异步编程）**：
   - 使用高精度 `Stopwatch` 统计每点 `MoveMs`、`CaptureMs`、`PersistMs`、`TotalMs`；
   - 自动剥离人工暂停时长计算有效扫描耗时、实时节拍（点/分）与预计剩余时间（ETA），并持久化至 SQLite。
4. **历史批次对比与 SQL 统计分析（SQLite、SQL）**：
   - 兼容旧库自动迁移表结构；
   - 按物理坐标 `(Row, Column)` 全外连接对比任意两个历史批次（支持相同或不同网格尺寸），识别 `一致 OK / 一致 NG / 退化 (OK→NG) / 改善 (NG→OK) / 仅A / 仅B`，叠加双批次 ScottPlot 对比曲线并支持导出差异 CSV；
   - SQL `GROUP BY` 按批号聚合统计良率均值/区间/耗时，SQL Pareto 统计缺陷热点坐标 Top-15，并绘制历史良率趋势图。
5. **配方导入导出（JSON / CSV）**：支持标准 JSON 与 RFC-4180 CSV 配方文件导入导出，导入自动执行参数边界校验。
6. **独立设备通信服务（TCP & HTTP/2 gRPC）**：
   - 同一 `IStage` 接口无缝切换四种通信模式：`内置 TCP 模拟器`、`独立 TCP :18761`、`内置 gRPC 服务`、`独立 gRPC :18762`；
   - 独立进程 `WaferInspector.GrpcService` 基于 ASP.NET Core Kestrel HTTP/2 提供 `GetStatus / Home / Move / Stop / InjectFault` 及服务端流式遥测 `StreamTelemetry`。

## 运行与验证

在 `WaferInspector` 目录执行：

```powershell
dotnet restore
dotnet test -c Release
dotnet run --project WaferInspector.App
```

- 独立 TCP 模拟器：`dotnet run --project WaferInspector.Simulator`（监听 `127.0.0.1:18761`）
- 独立 gRPC 设备服务：`dotnet run --project WaferInspector.GrpcService`（监听 `http://127.0.0.1:18762`）
- 桌面布局与全流程自动化校验：`dotnet run --project WaferInspector.App -- --smoke` / `-- --verify`
- 原教学控制台：`dotnet run --project WaferInspector.ConsoleApp`

数据目录位于 `%LOCALAPPDATA%\WaferInspector`（`recipe.json`、`inspect.db`、`trace-*.log`）。本系统仅用于上位机软件架构仿真，未连接真实运动控制卡、工业相机或 SECS/GEM 产线。
