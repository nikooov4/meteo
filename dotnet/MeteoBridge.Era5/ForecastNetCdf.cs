using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MeteoBridge.Era5;

internal static class ForecastNetCdf
{
    public const string FileName = "era5.nc";
    public const int Steps = 4;
    public const int StepHours = 6;
    public const int Rows = 181;
    public const int Columns = 360;
    public const int FrameBytes = Rows * Columns * sizeof(float);
    private const int Global = -1;
    private const int NcFloat = 5;
    private const int NcDouble = 6;
    private const int NoClobber = 4;
    private const string TimeUnits = "seconds since 1970-01-01 00:00:00";
    private static readonly double[] EastLongitude = Enumerable.Range(0, Columns).Select(value => (double)value).ToArray();
    public static PlaybackGrid MapGrid { get; } = new(
        Enumerable.Range(-90, Rows).Select(value => (double)value).ToArray(),
        Enumerable.Range(-180, Columns).Select(value => (double)value).ToArray());

    public static string EnsureExport(string directory, JsonElement metadata)
    {
        var destination = Path.Combine(directory, FileName);
        if (File.Exists(destination)) return destination;

        var start = DateTimeOffset.Parse(metadata.GetProperty("start_utc").GetString()!, CultureInfo.InvariantCulture);
        var temporary = Path.Combine(directory, ".era5-" + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            lock (NativeNetCdf.Gate)
            {
                var precipitation = ReadModelOutput(Path.Combine(directory, "forecast.nc"));
                Write(temporary, start.ToUnixTimeSeconds(), precipitation);
            }
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { }
            return destination;
        }
        finally { File.Delete(temporary); }
    }

    private static float[] ReadModelOutput(string path)
    {
        using var file = new NetCdfFile(path);
        var variable = file.Variable("total_precipitation_6hr");
        var dimensions = file.Dimensions(variable);
        (string, int)[] expected = [("time", Steps), ("batch", 1), ("lat", Rows), ("lon", Columns)];
        if (!dimensions.SequenceEqual(expected) && !dimensions.SequenceEqual(expected.Where(dimension => dimension.Item1 != "batch")))
            throw new InvalidDataException("В прогнозе GraphCast нужны четыре глобальных кадра осадков.");
        if (file.Text(variable, "units") != "m" || !file.Axis("lat").SequenceEqual(MapGrid.Latitude) ||
            !file.Axis("lon").SequenceEqual(EastLongitude))
            throw new InvalidDataException("Проверьте единицы осадков и сетку исходного прогноза GraphCast.");

        var original = new float[Steps * Rows * Columns];
        var count = dimensions.Select(dimension => (nuint)dimension.Length).ToArray();
        NativeNetCdf.Check(NativeNetCdf.nc_get_vara_float(file.Id, variable, new nuint[count.Length], count, original));
        var precipitation = new float[original.Length];
        for (var step = 0; step < Steps; step++)
        for (var row = 0; row < Rows; row++)
        {
            var source = (step * Rows + Rows - 1 - row) * Columns;
            var destination = (step * Rows + row) * Columns;
            for (var column = 0; column < Columns; column++)
            {
                var value = original[source + column];
                if (!float.IsFinite(value)) throw new InvalidDataException("В прогнозе GraphCast есть пропуски осадков.");
                precipitation[destination + column] = Math.Max(0, value);
            }
        }
        return precipitation;
    }

    private static void Write(string path, long start, float[] precipitation)
    {
        var nativePath = Path.Combine(NativeNetCdf.ReadPath(Path.GetDirectoryName(path)!), Path.GetFileName(path));
        NativeNetCdf.Check(NativeNetCdf.nc_create(nativePath, NoClobber, out var file));
        try
        {
            var validTime = Dimension("valid_time", Steps);
            var latitude = Dimension("latitude", Rows);
            var longitude = Dimension("longitude", Columns);
            var vertex = Dimension("nv", 2);
            var times = Variable("valid_time", NcDouble, validTime);
            var bounds = Variable("valid_time_bnds", NcDouble, validTime, vertex);
            var reference = Variable("forecast_reference_time", NcDouble);
            var leads = Variable("forecast_period", NcDouble, validTime);
            var north = Variable("latitude", NcDouble, latitude);
            var east = Variable("longitude", NcDouble, longitude);
            var tp = Variable("tp", NcFloat, validTime, latitude, longitude);

            Text(Global, "Conventions", "CF-1.10");
            Text(Global, "title", "GraphCast total precipitation forecast");
            Text(Global, "source", "GraphCast_small");
            Text(times, "standard_name", "time");
            Text(times, "units", TimeUnits);
            Text(times, "calendar", "proleptic_gregorian");
            Text(times, "bounds", "valid_time_bnds");
            Text(reference, "standard_name", "forecast_reference_time");
            Text(reference, "units", TimeUnits);
            Text(reference, "calendar", "proleptic_gregorian");
            Text(leads, "standard_name", "forecast_period");
            Text(leads, "units", "hours");
            Text(north, "standard_name", "latitude");
            Text(north, "units", "degrees_north");
            Text(east, "standard_name", "longitude");
            Text(east, "units", "degrees_east");
            Text(tp, "long_name", "Total precipitation");
            Text(tp, "standard_name", "lwe_thickness_of_precipitation_amount");
            Text(tp, "units", "m");
            Text(tp, "cell_methods", "valid_time: sum");
            Text(tp, "coordinates", "forecast_reference_time forecast_period");
            NativeNetCdf.Check(NativeNetCdf.nc_enddef(file));

            var hours = Enumerable.Range(1, Steps).Select(step => (double)(step * StepHours)).ToArray();
            var ends = hours.Select(hour => start + hour * 3600).ToArray();
            var intervals = ends.SelectMany(end => new[] { end - StepHours * 3600, end }).ToArray();
            Put(times, ends);
            Put(bounds, intervals);
            Put(reference, [start]);
            Put(leads, hours);
            Put(north, MapGrid.Latitude.Reverse().ToArray());
            Put(east, EastLongitude);
            NativeNetCdf.Check(NativeNetCdf.nc_put_var_float(file, tp, precipitation));
        }
        finally { NativeNetCdf.Check(NativeNetCdf.nc_close(file)); }

        int Dimension(string name, int length)
        {
            NativeNetCdf.Check(NativeNetCdf.nc_def_dim(file, name, (nuint)length, out var dim));
            return dim;
        }

        int Variable(string name, int type, params int[] dimensions)
        {
            NativeNetCdf.Check(NativeNetCdf.nc_def_var(file, name, type, dimensions.Length, dimensions, out var variable));
            return variable;
        }

        void Text(int variable, string name, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            NativeNetCdf.Check(NativeNetCdf.nc_put_att_text(file, variable, name, (nuint)bytes.Length, bytes));
        }

        void Put(int variable, double[] values) =>
            NativeNetCdf.Check(NativeNetCdf.nc_put_var_double(file, variable, values));
    }
}
