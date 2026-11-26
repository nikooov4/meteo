using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MeteoBridge.Era5.Tests;

public sealed class ForecastTests
{
    private static readonly DateTimeOffset Day = new(2023, 3, 25, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OnlyEra5IsInTheMainMapAndLegacyForecastLinksOpenComparison()
    {
        using var folder = new TestDirectory();
        RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-day.nc"), Day.AddHours(1), 24, 5);
        var id = TestData.Forecast(folder);
        await using var site = await TestSite.StartAsync(folder);
        var catalog = await site.Get(TestSite.MainCatalog);
        Assert.Equal(24, catalog.GetProperty("frames").GetArrayLength());
        Assert.Equal(1, catalog.GetProperty("file_count").GetInt32());
        Assert.All(catalog.GetProperty("frames").EnumerateArray(), frame => Assert.Equal("era5", frame.GetProperty("kind").GetString()));
        Assert.DoesNotContain("graphcast", (await site.Get(TestSite.Priority)).GetRawText());
        var html = await site.Client.GetStringAsync("/");
        Assert.Contains("href=\"/comparison\"", html);
        Assert.DoesNotContain("GrathCast", html);
        using var redirect = await site.Client.GetAsync("/?forecast=" + id);
        Assert.Equal("/comparison?forecast=" + id, redirect.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Client.GetAsync($"/map-playback/{id}/catalog")).StatusCode);
        Assert.Contains("id=\"archive-map\"", await site.Client.GetStringAsync("/comparison"));
    }

    [Fact]
    public async Task ComparisonPairsFourSixHourFramesAndDoesNotFillMissingHours()
    {
        using var folder = new TestDirectory();
        var first = RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-first.nc"), Day.AddHours(1), 24, 2, 5, 0);
        var partial = RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-partial.nc"), Day.AddHours(2), 5, 5);
        RasterFixtures.Flat(folder.At("era5", "outside.nc"), Day.AddDays(-1).AddHours(1), 24, 5);
        var id = TestData.Forecast(folder);
        await using var site = await TestSite.StartAsync(folder);
        var files = await site.Get("/api/comparison/files?forecast=" + id);
        Assert.Equal(2, files.GetArrayLength());
        Assert.Equal(24, files[0].GetProperty("coveredHours").GetInt32());
        Assert.Equal(5, files[1].GetProperty("coveredHours").GetInt32());
        Assert.Equal(ArchiveFiles.Id(first), files[0].GetProperty("id").GetString());
        var grid = await site.Get("/api/comparison/grid?file=" + ArchiveFiles.Id(first));
        var metadata = await site.Get("/api/graphcast/metadata?id=" + id);
        Assert.True(JsonElement.DeepEquals(grid.GetProperty("latitude"), metadata.GetProperty("latitude")));
        Assert.True(JsonElement.DeepEquals(grid.GetProperty("longitude"), metadata.GetProperty("longitude")));
        var baseline = "/api/comparison/frame?forecast=" + id + "&file=";
        for (var step = 0; step < 4; step++)
        {
            var frame = TestData.Floats(await site.Client.GetByteArrayAsync(baseline + ArchiveFiles.Id(first) + "&step=" + step));
            Assert.Equal(181 * 360, frame.Length);
            var origin = (42 + 90) * 360 + 180;
            Assert.Equal(new float[] { 0, 12, 30 }, frame[(origin - 1)..(origin + 2)]);
            Assert.True(float.IsNaN(frame[origin + 2]));
            var prediction = TestData.Floats(await site.Client.GetByteArrayAsync($"/api/graphcast/frame?id={id}&index={step}"));
            Assert.Equal(181 * 360, prediction.Length);
            Assert.Equal(step, prediction[0]);
        }
        Assert.All(TestData.Floats(await site.Client.GetByteArrayAsync(baseline + ArchiveFiles.Id(partial) + "&step=0")),
            value => Assert.True(float.IsNaN(value)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Client.GetAsync(baseline + "../bad&step=0")).StatusCode);
    }

    [Fact]
    public async Task AutomaticComparisonJoinsLocalFilesAcrossAFrameAndLeavesGapsEmpty()
    {
        using var folder = new TestDirectory();
        var a = RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-first.nc"), Day.AddHours(1), 3, 2);
        RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-second.nc"), Day.AddHours(4), 20, 5);
        RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-overlap.nc"), Day.AddHours(7), 2, 5);
        var id = TestData.Forecast(folder);
        await using var site = await TestSite.StartAsync(folder);
        var options = await site.Get($"/api/comparison/files?forecast={id}&includeAuto=true");
        Assert.Equal("auto", options[0].GetProperty("id").GetString());
        Assert.Equal(23, options[0].GetProperty("coveredHours").GetInt32());
        Assert.Equal(Day, options[0].GetProperty("startUtc").GetDateTimeOffset());
        Assert.Equal(Day.AddDays(1), options[0].GetProperty("endUtc").GetDateTimeOffset());
        var auto = $"/api/comparison/frame?forecast={id}&file=auto&step=";
        var joined = TestData.Floats(await site.Client.GetByteArrayAsync(auto + "0"));
        Assert.Equal(21f, joined[(42 + 90) * 360 + 180], 4);
        Assert.Contains(joined, float.IsNaN);
        Assert.All(TestData.Floats(await site.Client.GetByteArrayAsync(auto + "3")), value => Assert.True(float.IsNaN(value)));
        Assert.All(TestData.Floats(await site.Client.GetByteArrayAsync(
            $"/api/comparison/frame?forecast={id}&file={ArchiveFiles.Id(a)}&step=0")), value => Assert.True(float.IsNaN(value)));
    }

    [Fact]
    public async Task ComparisonCountsUniqueHoursPerArchiveAndReadsOnlyTheSelectedArchive()
    {
        using var folder = new TestDirectory();
        RasterFixtures.Cycles(folder.At("era5", "e5.oper.fc.sfc.accumu.test.nc"), Day, [0], .010f);
        var google = RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-first.nc"), Day.AddHours(1), 3, 2);
        RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-second.nc"), Day.AddHours(4), 20, 5);
        RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-overlap.nc"), Day.AddHours(7), 2, 5);
        var grib = Enumerable.Range(1, 6).SelectMany(hour =>
            RasterFixtures.Grib(Day.AddHours(hour), Enumerable.Repeat(.007f, 6).ToArray())).ToArray();
        await File.WriteAllBytesAsync(folder.At("era5", "era5-cds-lsp-day.grib"), grib);

        var id = TestData.Forecast(folder);
        await using var site = await TestSite.StartAsync(folder);
        var catalog = await site.Get($"/api/comparison/archives?forecast={id}&archive={ArchiveFiles.Id(google)}");
        Assert.Equal("google", catalog.GetProperty("selected").GetString());
        var archives = catalog.GetProperty("archives").EnumerateArray().Select(item =>
            (item.GetProperty("id").GetString(), item.GetProperty("name").GetString(), item.GetProperty("coveredHours").GetInt32()));
        Assert.Equal(new (string?, string?, int)[]
        {
            ("auto", "Автоматически", 23), ("amazon", "Amazon S3", 12),
            ("google", "Google ARCO", 23), ("cds", "Copernicus CDS", 6)
        }, archives);

        async Task<float[]> Frame(string archive, int step = 0) =>
            TestData.Floats(await site.Client.GetByteArrayAsync($"/api/comparison/frame?forecast={id}&file={archive}&step={step}"));

        var cell = (42 + 90) * 360 + 181;
        Assert.Equal(60.96f, (await Frame("amazon"))[cell], 3);
        Assert.Equal(21f, (await Frame("google"))[cell], 3);
        Assert.Equal(42f, (await Frame("cds"))[cell], 3);
        Assert.All(await Frame("cds", 1), value => Assert.True(float.IsNaN(value)));
    }

    [Fact]
    public async Task DownloadedLspFilesAreSelectableAndTheirEndDeterminesTheForecast()
    {
        using var folder = new TestDirectory();
        var archive = RasterFixtures.Flat(folder.At("era5", "era5-arco-lsp-day.nc"), Day, 24, 10);
        await using var site = await TestSite.StartAsync(folder);
        var files = await site.Get("/api/graphcast/inputs");
        Assert.False(files[0].GetProperty("compatible").GetBoolean());
        Assert.True(files[0].GetProperty("prepare").GetBoolean());
        Assert.Equal(Day.AddHours(-1), files[0].GetProperty("start_utc").GetDateTimeOffset());
        Assert.Equal(Day.AddHours(23), files[0].GetProperty("end_utc").GetDateTimeOffset());
        Assert.Equal(Day.AddHours(23).ToUnixTimeSeconds(), GraphCastArchiveInputs.OpenArchiveDay(archive).End);
        var multiDay = RasterFixtures.Flat(folder.At("multi-day.nc"), Day, 48, 10);
        Assert.Throws<InvalidDataException>(() => GraphCastArchiveInputs.OpenArchiveDay(multiDay));
        using var missing = await site.Client.PostAsJsonAsync("/api/graphcast/generate", new { id = ArchiveFiles.Id(archive) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Contains("scripts/setup_graphcast.ps1", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.False((await site.Get("/api/graphcast/status")).GetProperty("model_loaded").GetBoolean());
    }

    [Fact]
    public async Task ForecastRoutesKeepFilesDownloadableAndRejectInvalidImports()
    {
        using var folder = new TestDirectory();
        var id = TestData.Forecast(folder);
        var invalid = folder.At("invalid.nc");
        await File.WriteAllTextAsync(invalid,"not netcdf");
        await using var site = await TestSite.StartAsync(folder);
        using var page = await site.Client.GetAsync("/generation");
        Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
        Assert.False((await site.Get("/api/graphcast/status")).GetProperty("busy").GetBoolean());
        const string archive = "/api/archive/files?source=graphcast&year=2023";
        var forecastBytes = new FileInfo(folder.At("products", "graphcast", id, "forecast.nc")).Length;
        var beforeExport = Assert.Single((await site.Get(archive)).EnumerateArray());
        Assert.Equal(forecastBytes, beforeExport.GetProperty("stored_bytes").GetInt64());
        Assert.Empty((await site.Get("/api/archive/files?source=graphcast&year=2024")).EnumerateArray());
        var exportPath = folder.At("products", "graphcast", id, "era5.nc");
        Assert.False(File.Exists(exportPath));
        using var download = await site.Client.GetAsync("/api/graphcast/file?id=" + id);
        download.EnsureSuccessStatusCode();
        Assert.Equal("application/x-netcdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("forecast-test.nc", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(await File.ReadAllBytesAsync(exportPath), await download.Content.ReadAsByteArrayAsync());
        var metadata = await site.Get("/api/graphcast/metadata?id=" + id);
        Assert.Equal("era5.nc", metadata.GetProperty("file").GetString());
        var exportBytes = new FileInfo(exportPath).Length;
        Assert.Equal(exportBytes, metadata.GetProperty("bytes").GetInt64());
        var afterExport = Assert.Single((await site.Get(archive)).EnumerateArray());
        Assert.Equal(forecastBytes + exportBytes, afterExport.GetProperty("stored_bytes").GetInt64());
        Assert.Equal(exportBytes, afterExport.GetProperty("bytes").GetInt64());
        lock (NativeNetCdf.Gate)
        {
            using var file = new NetCdfFile(exportPath);
            var tp = file.Variable("tp");
            Assert.Equal(new[] { ("valid_time", 4), ("latitude", 181), ("longitude", 360) }, file.Dimensions(tp));
            Assert.Equal("m", file.Text(tp, "units"));
            Assert.Equal("valid_time: sum", file.Text(tp, "cell_methods"));
            Assert.Equal(new[] { 90d, -90d }, new[] { file.Axis("latitude")[0], file.Axis("latitude")[^1] });
            Assert.Equal(new[] { 0d, 359d }, new[] { file.Axis("longitude")[0], file.Axis("longitude")[^1] });
            var bounds = file.Variable(file.Text(file.Variable("valid_time"), "bounds")!);
            var intervals = new double[8];
            NativeNetCdf.Check(NativeNetCdf.nc_get_var_double(file.Id, bounds, intervals));
            var start = Day.ToUnixTimeSeconds();
            Assert.Equal(Enumerable.Range(0, 4).SelectMany(step => new[] { start + step * 21600d, start + (step + 1) * 21600d }), intervals);
            Assert.Equal(intervals.Where((_, index) => index % 2 == 1), file.Axis("valid_time"));
            var values = new float[2];
            NativeNetCdf.Check(NativeNetCdf.nc_get_vara_float(file.Id, tp, [0, 0, 180], [1, 1, 2], values));
            Assert.Equal(new[] { .008f, 0 }, values);
        }
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Upload("/api/graphcast/import?name=invalid.nc", invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Upload("/api/graphcast/import?name=../invalid.nc", invalid)).StatusCode);
        Assert.Empty(Directory.GetFiles(folder.At("products", "graphcast-inputs")));
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/graphcast/generate") { Content = JsonContent.Create(new { id }) };
        crossOrigin.Headers.Add("Origin", "https://example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await site.Client.SendAsync(crossOrigin)).StatusCode);
        Assert.True((await site.Post("/api/archive/delete", new { id })).GetProperty("deleted").GetBoolean());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await site.Client.GetAsync("/api/graphcast/metadata?id=" + id)).StatusCode);
    }
}
