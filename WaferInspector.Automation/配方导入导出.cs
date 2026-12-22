using System.Globalization;
using System.Text;
using System.Text.Json;
using WaferInspector.Core;

namespace WaferInspector.Automation;

// 支持单配方与批量配方的 JSON / CSV 导入导出，导入后统一走 Settings.Validate() 校验。
public static class RecipeCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private const string CsvHeader = "LotId,SpeedMmPerSec,Rows,Columns,StepMm,ExposureMs,Threshold,MinPixels";

    private sealed record RecipeDocument(
        string SchemaVersion,
        DateTime ExportedAt,
        Settings Recipe);

    public static void ExportFile(Settings settings, string filePath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".csv") ExportCsv(settings, filePath);
        else ExportJson(settings, filePath);
    }

    public static Settings ImportFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath)) throw new FileNotFoundException("配方文件不存在。", filePath);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext == ".csv" ? ImportCsv(filePath) : ImportJson(filePath);
    }

    public static void ExportJson(Settings settings, string filePath)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var doc = new RecipeDocument("1.0", DateTime.Now, settings);
        WriteAtomically(filePath, JsonSerializer.Serialize(doc, JsonOptions), new UTF8Encoding(false));
    }

    public static Settings ImportJson(string filePath)
    {
        string text = File.ReadAllText(filePath, Encoding.UTF8);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("JSON 配方根节点必须为对象。");

        Settings? settings;
        // 兼容导出包装格式（含 Recipe.Recipe）与内部 recipe.json 扁平格式（Recipe + Threshold + MinPixels）。
        if (root.TryGetProperty("Recipe", out var inner) && inner.ValueKind == JsonValueKind.Object &&
            inner.TryGetProperty("Recipe", out _))
        {
            var wrapped = JsonSerializer.Deserialize<RecipeDocument>(text, JsonOptions);
            settings = wrapped?.Recipe;
        }
        else
        {
            settings = JsonSerializer.Deserialize<Settings>(text, JsonOptions);
        }

        if (settings == null || settings.Recipe == null)
            throw new InvalidDataException("JSON 配方缺少必要字段。");
        settings.Validate();
        return settings;
    }

    public static void ExportCsv(Settings settings, string filePath) => ExportBatchCsv([settings], filePath);

    public static void ExportBatchCsv(IEnumerable<Settings> recipes, string filePath)
    {
        var list = recipes.ToList();
        if (list.Count == 0) throw new ArgumentException("至少需要一条配方。", nameof(recipes));
        foreach (var item in list) item.Validate();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var sb = new StringBuilder();
        sb.AppendLine(CsvHeader);
        foreach (var s in list)
        {
            var r = s.Recipe;
            sb.AppendLine(string.Join(",",
                EscapeCsv(r.LotId),
                r.SpeedMmPerSec.ToString(CultureInfo.InvariantCulture),
                r.Rows.ToString(CultureInfo.InvariantCulture),
                r.Columns.ToString(CultureInfo.InvariantCulture),
                r.StepMm.ToString(CultureInfo.InvariantCulture),
                r.ExposureMs.ToString(CultureInfo.InvariantCulture),
                s.Threshold.ToString(CultureInfo.InvariantCulture),
                s.MinPixels.ToString(CultureInfo.InvariantCulture)));
        }
        WriteAtomically(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    public static Settings ImportCsv(string filePath) => ImportBatchCsv(filePath)[0];

    public static List<Settings> ImportBatchCsv(string filePath)
    {
        var lines = File.ReadAllLines(filePath, Encoding.UTF8)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count < 2)
            throw new InvalidDataException("CSV 配方至少需要表头和一行数据。");

        var header = ParseCsvLine(lines[0].TrimStart('\uFEFF'));
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Count; i++) map[header[i].Trim()] = i;

        string[] required = ["LotId", "SpeedMmPerSec", "Rows", "Columns", "StepMm", "ExposureMs", "Threshold", "MinPixels"];
        foreach (string col in required)
            if (!map.ContainsKey(col))
                throw new InvalidDataException($"CSV 配方缺少列：{col}");

        var list = new List<Settings>();
        for (int row = 1; row < lines.Count; row++)
        {
            var fields = ParseCsvLine(lines[row]);
            if (fields.Count < required.Length)
                throw new InvalidDataException($"第 {row + 1} 行列数不足。");

            string lot = fields[map["LotId"]];
            double speed = ParseDouble(fields[map["SpeedMmPerSec"]], "SpeedMmPerSec", row + 1);
            int rows = ParseInt(fields[map["Rows"]], "Rows", row + 1);
            int cols = ParseInt(fields[map["Columns"]], "Columns", row + 1);
            double step = ParseDouble(fields[map["StepMm"]], "StepMm", row + 1);
            double exposure = ParseDouble(fields[map["ExposureMs"]], "ExposureMs", row + 1);
            int threshold = ParseInt(fields[map["Threshold"]], "Threshold", row + 1);
            int minPixels = ParseInt(fields[map["MinPixels"]], "MinPixels", row + 1);

            var cfg = new Settings(new Recipe(lot, speed, rows, cols, step, exposure), threshold, minPixels);
            cfg.Validate();
            list.Add(cfg);
        }

        if (list.Count == 0) throw new InvalidDataException("CSV 中没有有效配方行。");
        return list;
    }

    private static double ParseDouble(string text, string field, int lineNo) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            ? v
            : throw new InvalidDataException($"第 {lineNo} 行字段 {field} 不是有效小数：{text}");

    private static int ParseInt(string text, string field, int lineNo) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
            ? v
            : throw new InvalidDataException($"第 {lineNo} 行字段 {field} 不是有效整数：{text}");

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = false;
                }
                else current.Append(c);
            }
            else
            {
                if (c == '"') inQuotes = true;
                else if (c == ',') { result.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
        }
        if (inQuotes) throw new InvalidDataException("CSV 引号未闭合。");
        result.Add(current.ToString());
        return result;
    }

    private static void WriteAtomically(string path, string content, Encoding encoding)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, encoding);
        File.Move(tmp, path, true);
    }
}
