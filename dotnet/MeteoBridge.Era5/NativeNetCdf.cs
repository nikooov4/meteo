using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MeteoBridge.Era5;

internal static class NativeNetCdf
{
    internal static object Gate { get; } = new();

    public static void Initialize(string root)
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeNetCdf).Assembly, (name, assembly, search) =>
        {
            if (name != "meteo_netcdf") return IntPtr.Zero;
            var configured = Environment.GetEnvironmentVariable("METEOBRIDGE_NETCDF_LIBRARY");
            if (!OperatingSystem.IsWindows()) return NativeLibrary.Load(configured ?? "libnetcdf.so", assembly, search);
            var directories = new[] { Path.Combine(AppContext.BaseDirectory, "Native"), Path.Combine(root, "runtime", "netcdf") };
            var path = configured ?? directories.Where(Directory.Exists)
                .SelectMany(directory => Directory.GetFiles(directory, "netcdf*.dll")).FirstOrDefault();
            if (path is null) throw new DllNotFoundException("Выполните scripts/setup_runtime.ps1 или задайте METEOBRIDGE_NETCDF_LIBRARY.");
            var library = LoadLibraryExW(Path.GetFullPath(path), IntPtr.Zero, 0x00000100 | 0x00001000);
            if (library == IntPtr.Zero) throw new DllNotFoundException($"Не удалось загрузить NetCDF: {path}; Win32={Marshal.GetLastWin32Error()}");
            return library;
        });
    }

    public static void Check(int status)
    {
        if (status != 0) throw new InvalidDataException(Marshal.PtrToStringUTF8(nc_strerror(status)) ?? $"NetCDF error {status}");
    }

    public static string ReadPath(string path)
    {
        if (!OperatingSystem.IsWindows() || path.All(character => character < 128)) return path;
        var buffer = new StringBuilder(32768);
        if (GetShortPathNameW(path, buffer, (uint)buffer.Capacity) == 0)
            throw new IOException($"Недоступен короткий путь NetCDF: {path}");
        return buffer.ToString();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder buffer, uint size);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode, out int id);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_create([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode, out int id);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_close(int id);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr nc_strerror(int status);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_varid(int id, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out int variable);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_vartype(int id, int variable, out int type);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_varndims(int id, int variable, out int count);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_vardimid(int id, int variable, [Out] int[] dimensions);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_dim(int id, int dimension, [Out] byte[] name, out nuint length);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_inq_att(int id, int variable, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out int type, out nuint length);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_att_text(int id, int variable, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] value);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_att_double(int id, int variable, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] double[] value);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_var_double(int id, int variable, [Out] double[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_var_text(int id, int variable, [Out] byte[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_var_string(int id, int variable, [Out] IntPtr[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_free_string(nuint count, IntPtr[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_get_vara_float(int id, int variable, nuint[] start, nuint[] count, [Out] float[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_set_var_chunk_cache(int id, int variable, nuint bytes, nuint slots, float preemption);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_def_dim(int id, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint length, out int dimension);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_def_var(int id, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type, int count,
        int[] dimensions, out int variable);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_put_att_text(int id, int variable, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint length, byte[] value);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_enddef(int id);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_put_var_double(int id, int variable, double[] values);
    [DllImport("meteo_netcdf", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int nc_put_var_float(int id, int variable, float[] values);
}

internal sealed class NetCdfFile : IDisposable
{
    public int Id { get; }

    public NetCdfFile(string path)
    {
        NativeNetCdf.Check(NativeNetCdf.nc_open(NativeNetCdf.ReadPath(path), 0, out var id));
        Id = id;
    }

    public int Variable(string name)
    {
        NativeNetCdf.Check(NativeNetCdf.nc_inq_varid(Id, name, out var variable));
        return variable;
    }

    public bool TryVariable(string name, out int variable) => NativeNetCdf.nc_inq_varid(Id, name, out variable) == 0;

    public (string Name, int Length)[] Dimensions(int variable)
    {
        NativeNetCdf.Check(NativeNetCdf.nc_inq_varndims(Id, variable, out var count));
        if (count > 32) throw new InvalidDataException("Слишком много измерений NetCDF.");
        var ids = new int[count];
        NativeNetCdf.Check(NativeNetCdf.nc_inq_vardimid(Id, variable, ids));
        return ids.Select(dimension =>
        {
            var name = new byte[257];
            NativeNetCdf.Check(NativeNetCdf.nc_inq_dim(Id, dimension, name, out var length));
            return (Encoding.UTF8.GetString(name).TrimEnd('\0'), checked((int)length));
        }).ToArray();
    }

    public string? Text(int variable, string name)
    {
        var status = NativeNetCdf.nc_inq_att(Id, variable, name, out var type, out var length);
        if (status == -43) return null;
        NativeNetCdf.Check(status);
        if (type != 2 || length > 65536) throw new InvalidDataException($"Неверный текстовый атрибут {name}.");
        var value = new byte[(int)length];
        NativeNetCdf.Check(NativeNetCdf.nc_get_att_text(Id, variable, name, value));
        return Encoding.UTF8.GetString(value).TrimEnd('\0');
    }

    public double[] Numbers(int variable, string name)
    {
        var status = NativeNetCdf.nc_inq_att(Id, variable, name, out _, out var length);
        if (status == -43) return [];
        NativeNetCdf.Check(status);
        if (length > 16) throw new InvalidDataException($"Слишком длинный атрибут {name}.");
        var values = new double[(int)length];
        NativeNetCdf.Check(NativeNetCdf.nc_get_att_double(Id, variable, name, values));
        return values;
    }

    public double[] Axis(string name)
    {
        var variable = Variable(name);
        var dimensions = Dimensions(variable);
        if (dimensions.Length != 1 || dimensions[0].Name != name || dimensions[0].Length > 10_000_000)
            throw new InvalidDataException($"Некорректная ось {name}.");
        var values = new double[dimensions[0].Length];
        NativeNetCdf.Check(NativeNetCdf.nc_get_var_double(Id, variable, values));
        if (values.Any(value => !double.IsFinite(value))) throw new InvalidDataException($"Неверные координаты {name}.");
        return values;
    }

    public (DateTimeOffset Start, DateTimeOffset End)? UtcRange(string name)
    {
        if (!TryVariable(name, out var variable)) return null;
        var dimensions = Dimensions(variable);
        var count = 1;
        foreach (var dimension in dimensions)
        {
            if (dimension.Length == 0 || dimension.Length > 10_000_000 / count) return null;
            count *= dimension.Length;
        }

        NativeNetCdf.Check(NativeNetCdf.nc_inq_vartype(Id, variable, out var type));
        if (type == 2)
        {
            if (dimensions.Length == 0) return null;
            var width = dimensions[^1].Length;
            var characters = new byte[count];
            NativeNetCdf.Check(NativeNetCdf.nc_get_var_text(Id, variable, characters));
            return TextRange(Enumerable.Range(0, count / width)
                .Select(index => Encoding.UTF8.GetString(characters, index * width, width).TrimEnd('\0', ' ')));
        }
        if (type == 12)
        {
            var pointers = new IntPtr[count];
            try
            {
                NativeNetCdf.Check(NativeNetCdf.nc_get_var_string(Id, variable, pointers));
                return TextRange(pointers.Select(pointer => Marshal.PtrToStringUTF8(pointer)));
            }
            finally { NativeNetCdf.nc_free_string((nuint)count, pointers); }
        }

        if (Text(variable, "calendar") is not (null or "standard" or "gregorian" or "proleptic_gregorian")) return null;
        var units = Regex.Match(Text(variable, "units") ?? "",
            @"^(nanoseconds?|microseconds?|milliseconds?|seconds?|minutes?|hours?|days?) since (.+)$");
        if (!units.Success || !TryUtc(units.Groups[2].Value, out var origin)) return null;
        var multiplier = units.Groups[1].Value.TrimEnd('s') switch
        {
            "nanosecond" => 1e-9, "microsecond" => 1e-6, "millisecond" => 1e-3,
            "minute" => 60, "hour" => 3600, "day" => 86400, _ => 1
        };
        var values = new double[count];
        NativeNetCdf.Check(NativeNetCdf.nc_get_var_double(Id, variable, values));
        var missing = Numbers(variable, "_FillValue").Concat(Numbers(variable, "missing_value")).ToArray();
        if (values.Any(value => !double.IsFinite(value) || missing.Contains(value))) return null;
        var scale = Numbers(variable, "scale_factor").FirstOrDefault(1);
        var offset = Numbers(variable, "add_offset").FirstOrDefault(0);
        try
        {
            var first = origin.AddSeconds((values.Min() * scale + offset) * multiplier);
            var last = origin.AddSeconds((values.Max() * scale + offset) * multiplier);
            return first <= last ? (first, last) : (last, first);
        }
        catch (ArgumentException) { return null; }
    }

    private static (DateTimeOffset Start, DateTimeOffset End)? TextRange(IEnumerable<string?> stamps)
    {
        var first = DateTimeOffset.MaxValue;
        var last = DateTimeOffset.MinValue;
        foreach (var stamp in stamps)
        {
            if (!TryUtc(stamp, out var time)) return null;
            if (time < first) first = time;
            if (time > last) last = time;
        }
        return first <= last ? (first, last) : null;
    }

    private static bool TryUtc(string? stamp, out DateTimeOffset time) =>
        DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time);

    public void Dispose() => NativeNetCdf.Check(NativeNetCdf.nc_close(Id));
}
