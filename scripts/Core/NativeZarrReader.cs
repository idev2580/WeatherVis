using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Godot;

namespace WeatherVisGodot.Core;

/// <summary>
/// Production <see cref="IZarrReader"/> backed by the native
/// <c>weather_vis_zarr</c> library (GDExtension + TensorStore, see native/).
/// Bulk reads pin the caller's buffer and let TensorStore write into it
/// directly (SPEC: minimize memory copies).
/// </summary>
public sealed class NativeZarrReader : IZarrReader
{
    private const int Ok = 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long WzOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WzClose(long handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long WzSchemaJson(long handle, IntPtr @out, UIntPtr cap);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WzReadF32(long handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string var,
        [MarshalAs(UnmanagedType.LPArray)] long[] origin,
        [MarshalAs(UnmanagedType.LPArray)] long[] shape,
        int rank, IntPtr @out, long outLen);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int WzReadF64(long handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string var,
        [MarshalAs(UnmanagedType.LPArray)] long[] origin,
        [MarshalAs(UnmanagedType.LPArray)] long[] shape,
        int rank, IntPtr @out, long outLen);

    private readonly IntPtr _lib;
    private readonly WzOpen _open;
    private readonly WzClose _close;
    private readonly WzSchemaJson _schemaJson;
    private readonly WzReadF32 _readF32;
    private readonly WzReadF64 _readF64;

    private long _handle;
    private string _path = string.Empty;
    private bool _disposed;

    public NativeZarrReader() : this(ResolveLibraryPath()) { }

    public NativeZarrReader(string libraryPath)
    {
        if (!NativeLibrary.TryLoad(libraryPath, out _lib))
            throw new DllNotFoundException($"weather_vis_zarr library not found: {libraryPath}");
        _open = Load<WzOpen>("wz_open");
        _close = Load<WzClose>("wz_close");
        _schemaJson = Load<WzSchemaJson>("wz_schema_json");
        _readF32 = Load<WzReadF32>("wz_read_f32");
        _readF64 = Load<WzReadF64>("wz_read_f64");
    }

    private T Load<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_lib, name));

    /// <summary>
    /// Locates the native library. Override with the
    /// WEATHER_VIS_ZARR_LIB environment variable. Otherwise the first existing
    /// candidate wins: the project build output (editor / run from the project),
    /// then where an exported build carries it.
    /// </summary>
    public static string ResolveLibraryPath()
    {
        var env = System.Environment.GetEnvironmentVariable("WEATHER_VIS_ZARR_LIB");
        if (!string.IsNullOrEmpty(env)) return env;

        var candidates = LibraryCandidates();
        foreach (string path in candidates)
            if (File.Exists(path)) return path;
        return candidates[0]; // not found: report the project build path
    }

    private static List<string> LibraryCandidates()
    {
        string fileName = LibraryFileName;
#if DEBUG
        const string target = "template_debug";
#else
        const string target = "template_release";
#endif
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";
        string rel = Path.Combine("native", "build",
            OS.GetName() == "macOS" ? "macos" : OS.GetName() == "Windows" ? "windows" : "linux",
            arch, target, fileName);
        var list = new List<string>
        {
            ProjectSettings.GlobalizePath("res://" + rel.Replace(Path.DirectorySeparatorChar, '/')),
        };

        // Exported build: Godot copies the GDExtension library under the name the
        // .gdextension file gives it (no "lib" prefix) into Contents/Frameworks of
        // the macOS app bundle, or next to the executable on Linux/Windows.
        string exeDir = Path.GetDirectoryName(OS.GetExecutablePath()) ?? string.Empty;
        string exportedName = fileName.StartsWith("lib", StringComparison.Ordinal) ? fileName[3..] : fileName;
        var dirs = new List<string> { exeDir };
        if (OS.GetName() == "macOS")
            dirs.Insert(0, Path.GetFullPath(Path.Combine(exeDir, "..", "Frameworks")));
        foreach (string dir in dirs)
        {
            list.Add(Path.Combine(dir, exportedName));
            if (exportedName != fileName) list.Add(Path.Combine(dir, fileName));
        }
        return list;
    }

    public static string LibraryFileName => OS.GetName() switch
    {
        "Windows" => "weather_vis_zarr.dll",
        "macOS" => "libweather_vis_zarr.dylib",
        _ => "libweather_vis_zarr.so",
    };

    public ZarrStoreSchema Open(string groupPath)
    {
        ThrowIfDisposed();
        CloseHandle();
        _handle = _open(groupPath);
        if (_handle == 0)
            throw new IOException($"wz_open failed for: {groupPath}");
        _path = groupPath;
        return ParseSchema(_path, ReadSchemaJson(_handle));
    }

    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
    {
        ThrowIfDisposed();
        RequireOpen();
        CheckSlab(varName, origin, shape, dst.Length);
        var pin = GCHandle.Alloc(dst, GCHandleType.Pinned);
        try
        {
            int rc = _readF32(_handle, varName, origin, shape, shape.Length,
                pin.AddrOfPinnedObject(), dst.Length);
            ThrowOnError(rc, varName);
        }
        finally { pin.Free(); }
    }

    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst)
    {
        ThrowIfDisposed();
        RequireOpen();
        CheckSlab(varName, origin, shape, dst.Length);
        var pin = GCHandle.Alloc(dst, GCHandleType.Pinned);
        try
        {
            int rc = _readF64(_handle, varName, origin, shape, shape.Length,
                pin.AddrOfPinnedObject(), dst.Length);
            ThrowOnError(rc, varName);
        }
        finally { pin.Free(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseHandle();
        NativeLibrary.Free(_lib);
    }

    private void CloseHandle()
    {
        if (_handle != 0) { _close(_handle); _handle = 0; }
    }

    private string ReadSchemaJson(long handle)
    {
        long needed = _schemaJson(handle, IntPtr.Zero, UIntPtr.Zero);
        if (needed <= 1) return """{"arrays":[]}""";
        byte[] buf = new byte[needed];
        var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            _schemaJson(handle, pin.AddrOfPinnedObject(), (UIntPtr)buf.Length);
        }
        finally { pin.Free(); }
        int nul = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, nul < 0 ? buf.Length : nul);
    }

    private static ZarrStoreSchema ParseSchema(string path, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var arrays = new List<ZarrArraySchema>();
        foreach (var el in doc.RootElement.GetProperty("arrays").EnumerateArray())
        {
            var shape = new List<long>();
            foreach (var s in el.GetProperty("shape").EnumerateArray()) shape.Add(s.GetInt64());
            var dims = new List<string>();
            foreach (var d in el.GetProperty("dims").EnumerateArray()) dims.Add(d.GetString() ?? "?");
            var attrs = new Dictionary<string, string>();
            if (el.TryGetProperty("attrs", out var attrsEl) && attrsEl.ValueKind == JsonValueKind.Object)
                foreach (var kv in attrsEl.EnumerateObject())
                    if (kv.Value.ValueKind == JsonValueKind.String)
                        attrs[kv.Name] = kv.Value.GetString() ?? string.Empty;
            arrays.Add(new ZarrArraySchema(
                el.GetProperty("name").GetString() ?? "?",
                el.GetProperty("dtype").GetString() ?? "?",
                shape.ToArray(), dims.ToArray(), attrs));
        }
        string timeUnits = string.Empty;
        if (doc.RootElement.TryGetProperty("time_units", out var unitsEl) &&
            unitsEl.ValueKind == JsonValueKind.String)
            timeUnits = unitsEl.GetString() ?? string.Empty;
        return new ZarrStoreSchema(path, arrays, timeUnits);
    }

    private static void CheckSlab(string var, long[] origin, long[] shape, long dstLen)
    {
        if (origin.Length != shape.Length || origin.Length == 0)
            throw new ArgumentException($"origin/shape rank mismatch for '{var}'.");
        long count = 1;
        foreach (long s in shape)
        {
            if (s < 0) throw new ArgumentOutOfRangeException(nameof(shape));
            count *= s;
        }
        if (dstLen < count)
            throw new ArgumentException($"dst too small for '{var}': need {count}, have {dstLen}.");
    }

    private static void ThrowOnError(int rc, string var) => _ = rc switch
    {
        Ok => 0,
        1 => throw new IOException($"zarr open failed while reading '{var}'."),
        2 => throw new ArgumentOutOfRangeException(nameof(var), $"slab out of range for '{var}'."),
        3 => throw new IOException($"TensorStore read failed for '{var}'."),
        4 => throw new InvalidOperationException("Unknown native store handle."),
        5 => throw new ArgumentException($"Output buffer too small for '{var}'."),
        _ => throw new IOException($"Native read failed (code {rc}) for '{var}'."),
    };

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    private void RequireOpen()
    {
        if (_handle == 0) throw new InvalidOperationException("No store is open. Call Open() first.");
    }
}
