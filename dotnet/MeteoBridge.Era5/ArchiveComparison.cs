namespace MeteoBridge.Era5;

internal sealed record ComparisonFile(string Id, string Name, string Format, string StartUtc, string EndUtc,
    int CoveredHours);

internal sealed class ArchiveComparison(string data, string root, ArchiveSession session, GraphCastService graphcast)
{
    private const string Automatic = "auto";
    private const int ForecastHours = ForecastNetCdf.Steps * ForecastNetCdf.StepHours;

    public ComparisonFile[] Files(string forecast, bool includeAuto = false)
    {
        var first = ForecastStart(forecast);
        var index = LocalIndex();
        if (index is null) return [];
        var hours = new Dictionary<SourceFile, List<long>>();
        var last = first + ForecastHours * 3600L;
        var coveredHours = 0;
        for (var epoch = first; epoch < last; epoch += 3600)
        {
            if (!index.Records.TryGetValue(epoch, out var records)) continue;
            coveredHours++;
            foreach (var source in records.Select(record => index.Cycles[record.Key].Source).Distinct())
            {
                if (!hours.TryGetValue(source, out var covered)) hours[source] = covered = [];
                covered.Add(epoch);
            }
        }
        var files = hours.Select(pair => new ComparisonFile(ArchiveFiles.Id(pair.Key.Path), pair.Key.Name, pair.Key.Format,
            Era5Index.Iso(pair.Value[0]), Era5Index.Iso(pair.Value[^1] + 3600), pair.Value.Count))
            .OrderByDescending(file => file.CoveredHours).ThenBy(file => file.Name, StringComparer.Ordinal);
        return includeAuto && coveredHours > 0
            ? [new(Automatic, "Автоматически", "ERA5", Era5Index.Iso(first), Era5Index.Iso(last), coveredHours), .. files]
            : files.ToArray();
    }

    public object Grid(string file)
    {
        if (file != Automatic) _ = Find(file);
        var grid = ForecastNetCdf.MapGrid;
        return new { latitude = grid.Latitude, longitude = grid.Longitude };
    }

    public async Task<byte[]> FrameAsync(string forecast, string file, int step, CancellationToken cancellation)
    {
        if (step < 0 || step >= ForecastNetCdf.Steps) throw new ArgumentException("Кадр сравнения: 0..3.");
        var first = ForecastStart(forecast) + step * ForecastNetCdf.StepHours * 3600L;
        var index = file == Automatic ? LocalIndex() : Open(file);
        if (index is null)
            return ToBytes(EmptyFrame(ForecastNetCdf.Rows * ForecastNetCdf.Columns));
        using var pipeline = new CyclePipeline(index, root, 1, 2, ForecastNetCdf.MapGrid);
        var sums = await AccumulateAsync(first, index, pipeline, cancellation);
        return ToBytes(sums);
    }

    private static float[] EmptyFrame(int cells)
    {
        var frame = new float[cells];
        Array.Fill(frame, float.NaN);
        return frame;
    }

    private static byte[] ToBytes(float[] sums)
    {
        var result = new byte[sums.Length * sizeof(float)];
        Buffer.BlockCopy(sums, 0, result, 0, result.Length);
        return result;
    }

    internal static async Task<float[]> AccumulateAsync(long first, Era5Index index, CyclePipeline pipeline, CancellationToken cancellation)
    {
        var hours = ForecastNetCdf.StepHours;
        if (Enumerable.Range(0, hours).Any(hour => !index.Records.ContainsKey(first + hour * 3600L)))
            return EmptyFrame(pipeline.Cells);
        var sums = new float[pipeline.Cells];
        var offset = checked((int)((first - index.Start) / 3600L));
        for (var hour = offset; hour < offset + hours; hour++)
        {
            var frame = await pipeline.FrameAsync(hour, offset + hours, prefetch: true, cancellation);
            AddHour(sums, frame.Bytes);
        }
        return sums;
    }

    internal static void AddHour(float[] sums, byte[] frame)
    {
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(frame);
        for (var cell = 0; cell < sums.Length; cell++) sums[cell] += values[cell];
    }

    private long ForecastStart(string forecast) =>
        DateTimeOffset.Parse(graphcast.Metadata(forecast).GetProperty("start_utc").GetString()!).ToUnixTimeSeconds();

    private Era5Index? LocalIndex() => Era5Index.Files(data).Length == 0 ? null : session.ForViewer().Index;

    private string Find(string id) => Era5Index.Files(data).SingleOrDefault(path => ArchiveFiles.Id(path) == id)
            ?? throw new ArgumentException("Файл ERA5 не найден. Обновите список архивов.");

    private Era5Index Open(string id)
    {
        var path = Find(id);
        lock (NativeNetCdf.Gate)
            return new Era5Index(path, [-180, 180, -90, 90], 100_000, 256, 0);
    }
}
