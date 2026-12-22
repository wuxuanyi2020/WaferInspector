using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
namespace WaferInspector.Automation;

public record Batch(string Id, string Lot, string Stamp, string State, Settings Settings)
{
    public override string ToString() => $"{Stamp}  ·  {Lot}  ·  {State}  ·  {Id[..6]}";
}

public record BatchStatistics(
    string RunId,
    string Lot,
    string Stamp,
    string State,
    Settings Settings,
    int PlannedPoints,
    int MeasuredPoints,
    int OkCount,
    int NgCount,
    double YieldRate,
    double AvgPixels,
    int MaxPixels,
    int MinPixels,
    double ElapsedMs,
    double AvgMoveMs,
    double AvgCaptureMs,
    double AvgPointMs,
    double MaxPointMs)
{
    public string YieldDisplay => MeasuredPoints == 0 ? "-" : $"{YieldRate:P1}";
    public string ShortId => RunId.Length > 6 ? RunId[..6] : RunId;
}

public record LotStatistics(
    string Lot,
    int RunCount,
    int CompletedRuns,
    int TotalPoints,
    int TotalOk,
    int TotalNg,
    double AvgYieldRate,
    double MinYieldRate,
    double MaxYieldRate,
    double AvgPointMs)
{
    public string AvgYieldDisplay => TotalPoints == 0 ? "-" : $"{AvgYieldRate:P1}";
    public string YieldRangeDisplay => RunCount == 0 ? "-" : $"{MinYieldRate:P1} ~ {MaxYieldRate:P1}";
}

public record DefectHotspot(
    int Row,
    int Column,
    double X,
    double Y,
    int NgCount,
    int TotalMeasured,
    double NgRate,
    double AvgPixels)
{
    public string Coord => $"({Row + 1}, {Column + 1})";
    public string NgRateDisplay => $"{NgRate:P1}";
}

public record PointComparison(
    int Row,
    int Column,
    int? NumberA,
    int? NumberB,
    double X,
    double Y,
    int? PixelsA,
    int? PixelsB,
    int? DeltaPixels,
    string VerdictA,
    string VerdictB,
    string Status,
    double? TotalMsA,
    double? TotalMsB)
{
    public string Coord => $"({Row + 1}, {Column + 1})";
    public bool IsDifferent => Status is not ("一致 OK" or "一致 NG");
}

public record BatchComparisonReport(
    BatchStatistics BaseA,
    BatchStatistics TargetB,
    bool GridMatched,
    double DeltaYieldRate,
    double DeltaAvgPixels,
    double DeltaAvgPointMs,
    int SameOk,
    int SameNg,
    int DegradedCount,
    int ImprovedCount,
    int OnlyACount,
    int OnlyBCount,
    string RecipeDiffSummary,
    List<PointComparison> Points);

public sealed class Journal : IDisposable
{
    readonly SqliteConnection _db;
    readonly string _file;

    public Journal(string directory)
    {
        Directory.CreateDirectory(directory);
        _file = Path.Combine(directory, "recipe.json");
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "inspect.db"), Pooling = false }.ToString());
        _db.Open();
        using var init = Command("""
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS runs(
                id TEXT PRIMARY KEY,
                lot TEXT,
                stamp TEXT,
                state TEXT,
                settings TEXT,
                elapsed_ms REAL NOT NULL DEFAULT 0,
                avg_point_ms REAL NOT NULL DEFAULT 0,
                ok_count INTEGER NOT NULL DEFAULT 0,
                ng_count INTEGER NOT NULL DEFAULT 0,
                total_count INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS by_lot ON runs(lot);
            CREATE TABLE IF NOT EXISTS points(
                run TEXT REFERENCES runs(id),
                num INTEGER,
                rowid0 INTEGER,
                col INTEGER,
                x REAL,
                y REAL,
                pixels INTEGER,
                ok INTEGER,
                frame BLOB,
                move_ms REAL NOT NULL DEFAULT 0,
                capture_ms REAL NOT NULL DEFAULT 0,
                total_ms REAL NOT NULL DEFAULT 0,
                PRIMARY KEY(run,num)
            );
            CREATE INDEX IF NOT EXISTS by_point_coord ON points(rowid0, col);
            CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY,stamp TEXT,run TEXT,kind TEXT,detail TEXT);
            """);
        init.ExecuteNonQuery();

        // 兼容旧版本数据库，自动补齐新增耗时与统计列。
        EnsureColumn("runs", "elapsed_ms", "REAL NOT NULL DEFAULT 0");
        EnsureColumn("runs", "avg_point_ms", "REAL NOT NULL DEFAULT 0");
        EnsureColumn("runs", "ok_count", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("runs", "ng_count", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("runs", "total_count", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("points", "move_ms", "REAL NOT NULL DEFAULT 0");
        EnsureColumn("points", "capture_ms", "REAL NOT NULL DEFAULT 0");
        EnsureColumn("points", "total_ms", "REAL NOT NULL DEFAULT 0");
    }

    private void EnsureColumn(string table, string column, string definition)
    {
        using var check = Command($"PRAGMA table_info({table});");
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        using var alter = Command($"ALTER TABLE {table} ADD COLUMN {column} {definition};");
        alter.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, params object[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        for (int i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$p" + i, args[i]);
        return c;
    }

    public Settings Load()
    {
        if (!File.Exists(_file)) return new(new Core.Recipe("LOT-001", 50, 5, 5, 10, 2));
        var cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_file)) ?? throw new InvalidDataException("配方为空。");
        cfg.Validate();
        return cfg;
    }

    public void Save(Settings cfg)
    {
        cfg.Validate();
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(_file + ".tmp", _file, true);
    }

    public string Begin(Settings cfg)
    {
        cfg.Validate();
        string id = Guid.NewGuid().ToString("N");
        using var c = Command(
            "INSERT INTO runs(id,lot,stamp,state,settings) VALUES($p0,$p1,$p2,'运行中',$p3)",
            id, cfg.Recipe.LotId, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), JsonSerializer.Serialize(cfg));
        c.ExecuteNonQuery();
        return id;
    }

    public void Add(string run, Result result)
    {
        var p = result.Site;
        using var c = Command(
            "INSERT INTO points(run,num,rowid0,col,x,y,pixels,ok,frame,move_ms,capture_ms,total_ms) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11)",
            run, p.Number, p.Row, p.Column, p.X, p.Y, result.Pixels, result.Ok, result.Image,
            result.MoveMs, result.CaptureMs, result.TotalMs);
        c.ExecuteNonQuery();
    }

    public void Event(string id, string kind, string message)
    {
        using var c = Command("INSERT INTO events(stamp,run,kind,detail) VALUES($p0,$p1,$p2,$p3)", DateTime.Now.ToString("s"), id, kind, message);
        c.ExecuteNonQuery();
    }

    public void End(string run, string state, double elapsedMs = 0, double avgPointMs = 0)
    {
        using var tx = _db.BeginTransaction();
        using var c = Command("""
            UPDATE runs
            SET state = $p0,
                elapsed_ms = $p1,
                avg_point_ms = CASE WHEN $p2 > 0 THEN $p2 ELSE COALESCE((SELECT AVG(total_ms) FROM points WHERE run = $p3), 0) END,
                total_count = (SELECT COUNT(*) FROM points WHERE run = $p3),
                ok_count = COALESCE((SELECT SUM(CASE WHEN ok = 1 THEN 1 ELSE 0 END) FROM points WHERE run = $p3), 0),
                ng_count = COALESCE((SELECT SUM(CASE WHEN ok = 0 THEN 1 ELSE 0 END) FROM points WHERE run = $p3), 0)
            WHERE id = $p3
            """, state, Math.Round(elapsedMs, 2), Math.Round(avgPointMs, 2), run);
        c.Transaction = tx;
        c.ExecuteNonQuery();
        using var e = Command("INSERT INTO events(stamp,run,kind,detail) VALUES($p0,$p1,'BatchEnd',$p2)", DateTime.Now.ToString("s"), run, state);
        e.Transaction = tx;
        e.ExecuteNonQuery();
        tx.Commit();
    }

    public List<Batch> Find(string lot = "")
    {
        using var c = Command("SELECT id,lot,stamp,state,settings FROM runs WHERE $p0='' OR lot=$p0 ORDER BY rowid DESC LIMIT 200", lot.Trim());
        using var r = c.ExecuteReader();
        List<Batch> list = [];
        while (r.Read()) list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), JsonSerializer.Deserialize<Settings>(r.GetString(4))!));
        return list;
    }

    public List<Result> Read(string id)
    {
        using var c = Command("SELECT num,rowid0,col,x,y,pixels,ok,frame,move_ms,capture_ms,total_ms FROM points WHERE run=$p0 ORDER BY num", id);
        using var r = c.ExecuteReader();
        List<Result> list = [];
        while (r.Read())
            list.Add(new(
                new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetDouble(3), r.GetDouble(4)),
                r.GetInt32(5),
                r.GetBoolean(6),
                (byte[])r[7],
                r.GetDouble(8),
                r.GetDouble(9),
                r.GetDouble(10)));
        return list;
    }

    public BatchStatistics? GetBatchStatistics(string runId)
    {
        using var c = Command("""
            SELECT r.id, r.lot, r.stamp, r.state, r.settings, r.elapsed_ms,
                   COUNT(p.num) AS measured,
                   COALESCE(SUM(CASE WHEN p.ok = 1 THEN 1 ELSE 0 END), 0) AS ok_cnt,
                   COALESCE(SUM(CASE WHEN p.ok = 0 THEN 1 ELSE 0 END), 0) AS ng_cnt,
                   COALESCE(AVG(p.pixels), 0) AS avg_px,
                   COALESCE(MAX(p.pixels), 0) AS max_px,
                   COALESCE(MIN(p.pixels), 0) AS min_px,
                   COALESCE(AVG(p.move_ms), 0) AS avg_move,
                   COALESCE(AVG(p.capture_ms), 0) AS avg_cap,
                   COALESCE(AVG(p.total_ms), 0) AS avg_tot,
                   COALESCE(MAX(p.total_ms), 0) AS max_tot
            FROM runs r
            LEFT JOIN points p ON p.run = r.id
            WHERE r.id = $p0
            GROUP BY r.id
            """, runId);
        using var r = c.ExecuteReader();
        return r.Read() ? ReadBatchStatistics(r) : null;
    }

    public List<BatchStatistics> GetAllBatchStatistics(string lot = "", int limit = 200)
    {
        using var c = Command("""
            SELECT r.id, r.lot, r.stamp, r.state, r.settings, r.elapsed_ms,
                   COUNT(p.num) AS measured,
                   COALESCE(SUM(CASE WHEN p.ok = 1 THEN 1 ELSE 0 END), 0) AS ok_cnt,
                   COALESCE(SUM(CASE WHEN p.ok = 0 THEN 1 ELSE 0 END), 0) AS ng_cnt,
                   COALESCE(AVG(p.pixels), 0) AS avg_px,
                   COALESCE(MAX(p.pixels), 0) AS max_px,
                   COALESCE(MIN(p.pixels), 0) AS min_px,
                   COALESCE(AVG(p.move_ms), 0) AS avg_move,
                   COALESCE(AVG(p.capture_ms), 0) AS avg_cap,
                   COALESCE(AVG(p.total_ms), 0) AS avg_tot,
                   COALESCE(MAX(p.total_ms), 0) AS max_tot
            FROM runs r
            LEFT JOIN points p ON p.run = r.id
            WHERE $p0 = '' OR r.lot = $p0
            GROUP BY r.id
            ORDER BY r.rowid DESC
            LIMIT $p1
            """, lot.Trim(), limit);
        using var r = c.ExecuteReader();
        List<BatchStatistics> list = [];
        while (r.Read()) list.Add(ReadBatchStatistics(r));
        return list;
    }

    private static BatchStatistics ReadBatchStatistics(SqliteDataReader r)
    {
        var cfg = JsonSerializer.Deserialize<Settings>(r.GetString(4))!;
        int measured = r.GetInt32(6);
        int ok = r.GetInt32(7);
        int ng = r.GetInt32(8);
        double yield = measured == 0 ? 0 : (double)ok / measured;
        return new BatchStatistics(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            cfg,
            cfg.Count,
            measured,
            ok,
            ng,
            yield,
            Math.Round(r.GetDouble(9), 2),
            r.GetInt32(10),
            r.GetInt32(11),
            Math.Round(r.GetDouble(5), 2),
            Math.Round(r.GetDouble(12), 2),
            Math.Round(r.GetDouble(13), 2),
            Math.Round(r.GetDouble(14), 2),
            Math.Round(r.GetDouble(15), 2));
    }

    // 按批号做 SQL 聚合统计：运行次数、完成次数、良率均值/区间、平均单点耗时。
    public List<LotStatistics> GetLotStatistics(string lot = "")
    {
        using var c = Command("""
            WITH run_agg AS (
                SELECT r.id, r.lot, r.state,
                       COUNT(p.num) AS pts,
                       COALESCE(SUM(CASE WHEN p.ok = 1 THEN 1 ELSE 0 END), 0) AS ok_cnt,
                       COALESCE(SUM(CASE WHEN p.ok = 0 THEN 1 ELSE 0 END), 0) AS ng_cnt,
                       CASE WHEN COUNT(p.num) > 0
                            THEN CAST(SUM(CASE WHEN p.ok = 1 THEN 1 ELSE 0 END) AS REAL) / COUNT(p.num)
                            ELSE 0.0 END AS yield_rate,
                       COALESCE(AVG(p.total_ms), 0) AS avg_pt_ms
                FROM runs r
                LEFT JOIN points p ON p.run = r.id
                WHERE $p0 = '' OR r.lot = $p0
                GROUP BY r.id
            )
            SELECT lot,
                   COUNT(*) AS run_count,
                   SUM(CASE WHEN state = '完成' THEN 1 ELSE 0 END) AS completed_runs,
                   COALESCE(SUM(pts), 0) AS total_pts,
                   COALESCE(SUM(ok_cnt), 0) AS total_ok,
                   COALESCE(SUM(ng_cnt), 0) AS total_ng,
                   COALESCE(AVG(yield_rate), 0) AS avg_yield,
                   COALESCE(MIN(yield_rate), 0) AS min_yield,
                   COALESCE(MAX(yield_rate), 0) AS max_yield,
                   COALESCE(AVG(avg_pt_ms), 0) AS avg_pt_ms
            FROM run_agg
            GROUP BY lot
            ORDER BY run_count DESC, lot ASC
            """, lot.Trim());
        using var r = c.ExecuteReader();
        List<LotStatistics> list = [];
        while (r.Read())
            list.Add(new(
                r.GetString(0),
                r.GetInt32(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.GetInt32(4),
                r.GetInt32(5),
                r.GetDouble(6),
                r.GetDouble(7),
                r.GetDouble(8),
                Math.Round(r.GetDouble(9), 2)));
        return list;
    }

    // 缺陷热点统计（Pareto）：按物理网格 (row, col) 聚合历史 NG 频次与不良率。
    public List<DefectHotspot> GetDefectHotspots(string lot = "", int top = 15)
    {
        using var c = Command("""
            SELECT p.rowid0, p.col,
                   AVG(p.x) AS avg_x,
                   AVG(p.y) AS avg_y,
                   SUM(CASE WHEN p.ok = 0 THEN 1 ELSE 0 END) AS ng_cnt,
                   COUNT(*) AS total_cnt,
                   CAST(SUM(CASE WHEN p.ok = 0 THEN 1 ELSE 0 END) AS REAL) / COUNT(*) AS ng_rate,
                   AVG(p.pixels) AS avg_px
            FROM points p
            INNER JOIN runs r ON r.id = p.run
            WHERE $p0 = '' OR r.lot = $p0
            GROUP BY p.rowid0, p.col
            HAVING ng_cnt > 0
            ORDER BY ng_cnt DESC, ng_rate DESC, p.rowid0 ASC, p.col ASC
            LIMIT $p1
            """, lot.Trim(), top);
        using var r = c.ExecuteReader();
        List<DefectHotspot> list = [];
        while (r.Read())
            list.Add(new(
                r.GetInt32(0),
                r.GetInt32(1),
                Math.Round(r.GetDouble(2), 2),
                Math.Round(r.GetDouble(3), 2),
                r.GetInt32(4),
                r.GetInt32(5),
                r.GetDouble(6),
                Math.Round(r.GetDouble(7), 2)));
        return list;
    }

    // 历史批次对比：按物理坐标 (Row, Column) 全外连接，兼容相同网格与不同网格尺寸。
    public BatchComparisonReport CompareBatches(string runIdA, string runIdB)
    {
        var statA = GetBatchStatistics(runIdA) ?? throw new ArgumentException($"未找到基准批次：{runIdA}");
        var statB = GetBatchStatistics(runIdB) ?? throw new ArgumentException($"未找到对比批次：{runIdB}");

        var mapA = Read(runIdA).ToDictionary(p => (p.Site.Row, p.Site.Column));
        var mapB = Read(runIdB).ToDictionary(p => (p.Site.Row, p.Site.Column));

        var allCoords = mapA.Keys.Union(mapB.Keys)
            .OrderBy(k => k.Row).ThenBy(k => k.Column)
            .ToList();

        var points = new List<PointComparison>(allCoords.Count);
        int sameOk = 0, sameNg = 0, degraded = 0, improved = 0, onlyA = 0, onlyB = 0;

        foreach (var coord in allCoords)
        {
            bool hasA = mapA.TryGetValue(coord, out var a);
            bool hasB = mapB.TryGetValue(coord, out var b);

            string status;
            if (hasA && hasB && a != null && b != null)
            {
                if (a.Ok && b.Ok) { status = "一致 OK"; sameOk++; }
                else if (!a.Ok && !b.Ok) { status = "一致 NG"; sameNg++; }
                else if (a.Ok && !b.Ok) { status = "退化 (OK→NG)"; degraded++; }
                else { status = "改善 (NG→OK)"; improved++; }
            }
            else if (hasA)
            {
                status = "仅基准批次A";
                onlyA++;
            }
            else
            {
                status = "仅对比批次B";
                onlyB++;
            }

            double x = hasA ? a!.Site.X : b!.Site.X;
            double y = hasA ? a!.Site.Y : b!.Site.Y;
            int? deltaPx = hasA && hasB ? b!.Pixels - a!.Pixels : null;

            points.Add(new PointComparison(
                coord.Row,
                coord.Column,
                hasA ? a!.Site.Number : null,
                hasB ? b!.Site.Number : null,
                x,
                y,
                hasA ? a!.Pixels : null,
                hasB ? b!.Pixels : null,
                deltaPx,
                hasA ? a!.Verdict : "-",
                hasB ? b!.Verdict : "-",
                status,
                hasA ? a!.TotalMs : null,
                hasB ? b!.TotalMs : null));
        }

        bool gridMatched = statA.Settings.Recipe.Rows == statB.Settings.Recipe.Rows &&
                           statA.Settings.Recipe.Columns == statB.Settings.Recipe.Columns;
        string recipeDiff = DescribeRecipeDiff(statA.Settings, statB.Settings);

        return new BatchComparisonReport(
            statA,
            statB,
            gridMatched,
            statB.YieldRate - statA.YieldRate,
            Math.Round(statB.AvgPixels - statA.AvgPixels, 2),
            Math.Round(statB.AvgPointMs - statA.AvgPointMs, 2),
            sameOk,
            sameNg,
            degraded,
            improved,
            onlyA,
            onlyB,
            recipeDiff,
            points);
    }

    private static string DescribeRecipeDiff(Settings a, Settings b)
    {
        var diffs = new List<string>();
        var ra = a.Recipe;
        var rb = b.Recipe;
        if (ra.Rows != rb.Rows || ra.Columns != rb.Columns)
            diffs.Add($"网格 {ra.Rows}×{ra.Columns} → {rb.Rows}×{rb.Columns}");
        if (Math.Abs(ra.StepMm - rb.StepMm) > 1e-6)
            diffs.Add($"步距 {ra.StepMm} → {rb.StepMm} mm");
        if (Math.Abs(ra.SpeedMmPerSec - rb.SpeedMmPerSec) > 1e-6)
            diffs.Add($"速度 {ra.SpeedMmPerSec} → {rb.SpeedMmPerSec} mm/s");
        if (Math.Abs(ra.ExposureMs - rb.ExposureMs) > 1e-6)
            diffs.Add($"曝光 {ra.ExposureMs} → {rb.ExposureMs} ms");
        if (a.Threshold != b.Threshold)
            diffs.Add($"灰度阈值 {a.Threshold} → {b.Threshold}");
        if (a.MinPixels != b.MinPixels)
            diffs.Add($"最小亮点数 {a.MinPixels} → {b.MinPixels}");
        return diffs.Count == 0 ? "配方参数完全一致" : string.Join("；", diffs);
    }

    public List<string> Events()
    {
        using var c = Command("SELECT stamp,run,kind,detail FROM events ORDER BY id DESC LIMIT 100");
        using var r = c.ExecuteReader();
        List<string> list = [];
        while (r.Read()) list.Add($"{r[0]}  {r[2]}  {r[3]}  {r[1]}");
        return list;
    }

    public void Export(Batch batch, string file)
    {
        using var w = new StreamWriter(file, false, new UTF8Encoding(true));
        w.WriteLine("运行编号,批号,点号,行,列,X毫米,Y毫米,亮点数,结果,移动耗时ms,拍照耗时ms,单点总耗时ms");
        string lot = batch.Lot.Replace("\"", "\"\"");
        if (lot.Length > 0 && "=+-@".Contains(lot[0])) lot = "'" + lot;
        foreach (var a in Read(batch.Id))
        {
            var p = a.Site;
            w.WriteLine(FormattableString.Invariant($"{batch.Id},\"{lot}\",{p.Number},{p.Row + 1},{p.Column + 1},{p.X},{p.Y},{a.Pixels},{a.Verdict},{a.MoveMs},{a.CaptureMs},{a.TotalMs}"));
        }
    }

    public void ExportComparisonCsv(BatchComparisonReport report, string file)
    {
        using var w = new StreamWriter(file, false, new UTF8Encoding(true));
        w.WriteLine("行,列,X毫米,Y毫米,基准A点号,对比B点号,基准A亮点数,对比B亮点数,亮点数差值,基准A结果,对比B结果,对比状态,基准A耗时ms,对比B耗时ms");
        foreach (var p in report.Points)
        {
            w.WriteLine(FormattableString.Invariant(
                $"{p.Row + 1},{p.Column + 1},{p.X},{p.Y},{p.NumberA?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.NumberB?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.PixelsA?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.PixelsB?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.DeltaPixels?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.VerdictA},{p.VerdictB},{p.Status},{p.TotalMsA?.ToString(CultureInfo.InvariantCulture) ?? ""},{p.TotalMsB?.ToString(CultureInfo.InvariantCulture) ?? ""}"));
        }
    }

    public void Dispose() => _db.Dispose();
}
