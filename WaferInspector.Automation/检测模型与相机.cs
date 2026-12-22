using System.Diagnostics;
using WaferInspector.Core;
namespace WaferInspector.Automation;

// 运行开始后整份配方保持不变，下一次保存只影响下批。
public sealed record Settings(Recipe Recipe, int Threshold = 180, int MinPixels = 12)
{
    public int Count => Recipe.Rows * Recipe.Columns;
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Recipe);
        var r = Recipe;
        if (r.Rows > 20 || r.Columns > 20 || r.StepMm * (Math.Max(r.Rows, r.Columns) - 1) > 300)
            throw new ArgumentException("每轴最多 20 个点，行程不得超过 300 mm。");
        if (r.LotId.Length > 64 || r.LotId.Any(char.IsControl) || r.ExposureMs > 1000)
            throw new ArgumentException("批号限 64 字符且不能含控制符，曝光不超过 1000 ms。");
        if (Threshold is < 0 or > 255 || MinPixels is < 1 or > 4096)
            throw new ArgumentException("灰度范围 0～255，像素门限 1～4096。");
    }

    public IEnumerable<Site> Route()
    {
        Validate();
        for (int row = 0; row < Recipe.Rows; row++)
            for (int i = 0; i < Recipe.Columns; i++)
            {
                // 物理列号与扫描顺序分开保存，奇数行反向。
                int col = row % 2 == 0 ? i : Recipe.Columns - 1 - i;
                yield return new Site(row * Recipe.Columns + i + 1, row, col,
                    col * Recipe.StepMm, row * Recipe.StepMm);
            }
    }
}

public record Site(int Number, int Row, int Column, double X, double Y);

public record Result(
    Site Site,
    int Pixels,
    bool Ok,
    byte[] Image,
    double MoveMs = 0,
    double CaptureMs = 0,
    double TotalMs = 0)
{
    public string Verdict => Ok ? "OK" : "NG";
}

public record RunPerformance(
    int CompletedPoints,
    int TotalPoints,
    double ActiveElapsedMs,
    double WallElapsedMs,
    double LastMoveMs,
    double LastCaptureMs,
    double LastPersistMs,
    double LastPointMs,
    double AvgMoveMs,
    double AvgCaptureMs,
    double AvgPointMs,
    double MinPointMs,
    double MaxPointMs,
    double ThroughputPpm,
    double EstimatedRemainingSec);

public interface ICamera
{
    Task<byte[]> CaptureAsync(Site site, double exposureMs, CancellationToken token);
}

public sealed class SampleCamera : ICamera
{
    public async Task<byte[]> CaptureAsync(Site site, double exposureMs, CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(exposureMs), token);
        var rng = new Random(site.Number);
        byte[] frame = new byte[64 * 64];
        // 固定种子生成可复现的灰度样片，三个点带有人造亮斑。
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                int background = (x % 16 < 2 || y % 16 < 2) ? 40 : 90;
                bool spot = site.Number is 3 or 12 or 22 && (x - 25) * (x - 25) + (y - 30) * (y - 30) <= 16;
                frame[y * 64 + x] = (byte)(spot ? 235 : background + rng.Next(16));
            }
        return frame;
    }
}

public sealed class Inspection(ICamera camera)
{
    public bool LightOn { get; private set; }
    public async Task<Result> CaptureAsync(Site site, Settings settings, CancellationToken token)
    {
        LightOn = true;
        long start = Stopwatch.GetTimestamp();
        try
        {
            byte[] image = await camera.CaptureAsync(site, settings.Recipe.ExposureMs, token);
            if (image.Length != 4096) throw new InvalidDataException("相机帧尺寸错误。");
            int pixels = image.Count(v => v > settings.Threshold);
            double captureMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
            return new Result(site, pixels, pixels < settings.MinPixels, image, 0, captureMs, captureMs);
        }
        finally { LightOn = false; } // 取图失败或取消也关闭虚拟光源。
    }
}
