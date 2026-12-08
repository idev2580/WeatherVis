using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.Viz;

/// <summary>
/// Compute-shader backend for derived values (A-21), running
/// <c>shaders/derived_metrics.glsl</c> on a local RenderingDevice (Forward+ /
/// Vulkan). Each invocation handles 4×4 pixels. Inputs larger than one
/// storage buffer may hold are split: by whole grids first, then by latitude
/// rows when even one grid is too big. Godot only accepts RenderingDevice
/// calls from the thread that created the device, so the device lives on one
/// dedicated thread: every call (create, dispatch, free) runs there and the
/// caller (a loading worker or the main thread) waits for it. <see cref="TryCreate"/> returns null
/// when no RenderingDevice exists (headless): the app then uses
/// <see cref="CpuDerivedCompute"/>.
/// </summary>
public sealed class GpuDerivedCompute : IDerivedCompute, IDisposable
{
    public const string ShaderPath = "res://shaders/derived_metrics.glsl";

    /// <summary>
    /// Largest storage buffer used per dispatch: Vulkan's guaranteed minimum
    /// maxStorageBufferRange (2^27 bytes), so any conforming device works.
    /// </summary>
    public const long DefaultChunkBytes = 1L << 27;

    private const int PixelsPerGroup = 32; // 8 invocations × 4 pixels

    private readonly object _lock = new();
    private readonly GpuThread _thread;
    private readonly RenderingDevice _rd;
    private readonly Rid _shader;
    private readonly Rid _pipeline;
    private readonly uint _maxGroupsZ;
    private bool _disposed;

    public string Name => "GPU (" + _deviceName + ")";
    private string _deviceName => _name ??= _thread.Invoke(() => _rd.GetDeviceName());
    private string? _name;

    /// <summary>Bytes per input buffer before splitting (tests lower it to force splits).</summary>
    public long ChunkBytes { get; set; } = DefaultChunkBytes;

    /// <summary>Dispatches issued so far (tests check that splitting happened).</summary>
    public int Dispatches { get; private set; }

    private GpuDerivedCompute(GpuThread thread, RenderingDevice rd, Rid shader, Rid pipeline)
    {
        _thread = thread;
        _rd = rd;
        _shader = shader;
        _pipeline = pipeline;
        _maxGroupsZ = (uint)thread.Invoke(() => Math.Max(1, rd.LimitGet(RenderingDevice.Limit.MaxComputeWorkgroupCountZ)));
    }

    /// <summary>
    /// One thread that owns the RenderingDevice. <see cref="Invoke{T}"/> runs a
    /// call on it and blocks until it returns (exceptions are rethrown).
    /// </summary>
    private sealed class GpuThread
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;

        public GpuThread()
        {
            _thread = new Thread(() =>
            {
                foreach (var work in _queue.GetConsumingEnumerable()) work();
            }) { IsBackground = true, Name = "GPU derived compute" };
            _thread.Start();
        }

        public T Invoke<T>(Func<T> work)
        {
            if (Thread.CurrentThread == _thread) return work();
            T result = default!;
            Exception? error = null;
            using var done = new ManualResetEventSlim();
            _queue.Add(() =>
            {
                try { result = work(); }
                catch (Exception e) { error = e; }
                finally { done.Set(); }
            });
            done.Wait();
            if (error is not null) throw new InvalidOperationException("GPU compute failed: " + error.Message, error);
            return result;
        }

        public void Invoke(Action work) => Invoke(() => { work(); return 0; });

        public void Stop() => _queue.CompleteAdding();
    }

    /// <summary>Creates the backend, or null when compute is unavailable.</summary>
    public static GpuDerivedCompute? TryCreate()
    {
        var thread = new GpuThread();
        var made = thread.Invoke(() => Create(thread));
        if (made is null) thread.Stop();
        return made;
    }

    private static GpuDerivedCompute? Create(GpuThread thread)
    {
        var rd = RenderingServer.CreateLocalRenderingDevice();
        if (rd is null) return null;
        var spirv = LoadSpirV(rd);
        if (spirv is null || !string.IsNullOrEmpty(spirv.CompileErrorCompute))
        {
            GD.PushWarning($"Derived compute shader unavailable ({spirv?.CompileErrorCompute}); using CPU.");
            rd.Free();
            return null;
        }
        var shader = rd.ShaderCreateFromSpirV(spirv, "derived_metrics");
        if (!shader.IsValid)
        {
            rd.Free();
            return null;
        }
        var pipeline = rd.ComputePipelineCreate(shader);
        return new GpuDerivedCompute(thread, rd, shader, pipeline);
    }

    /// <summary>The imported shader, or the source compiled directly when not imported yet.</summary>
    private static RDShaderSpirV? LoadSpirV(RenderingDevice rd)
    {
        if (ResourceLoader.Exists(ShaderPath) &&
            ResourceLoader.Load(ShaderPath) is RDShaderFile file)
            return file.GetSpirV();
        string text = Godot.FileAccess.GetFileAsString(ShaderPath);
        if (string.IsNullOrEmpty(text)) return null;
        var source = new RDShaderSource
        {
            Language = RenderingDevice.ShaderLanguage.Glsl,
            SourceCompute = text.Replace("#[compute]", ""),
        };
        return rd.ShaderCompileSpirVFromSource(source);
    }

    public void Reduce(DerivedKind kind, int grids, int members, int h, int w,
        float[] input, float[]? truth, Span<float> output)
    {
        CpuDerivedCompute.Validate(kind, grids, members, h, w, input, truth, output.Length);
        if (grids == 0) return;
        long gridBytes = (long)members * h * w * sizeof(float);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (gridBytes <= ChunkBytes)
            {
                // Whole grids per dispatch.
                int perChunk = (int)Math.Clamp(ChunkBytes / gridBytes, 1, Math.Min(grids, _maxGroupsZ));
                for (int g0 = 0; g0 < grids; g0 += perChunk)
                {
                    int gc = Math.Min(perChunk, grids - g0);
                    Run(kind, gc, members, h, w, input, truth, output, g0, 0, h);
                }
            }
            else
            {
                // One grid is too big: split it by latitude rows.
                long rowBytes = (long)members * w * sizeof(float);
                int rowsPerChunk = (int)Math.Max(1, ChunkBytes / rowBytes);
                for (int g = 0; g < grids; g++)
                    for (int r0 = 0; r0 < h; r0 += rowsPerChunk)
                        Run(kind, 1, members, h, w, input, truth, output, g, r0, Math.Min(rowsPerChunk, h - r0));
            }
        }
    }

    /// <summary>
    /// One dispatch over grids [g0, g0+gc) and rows [r0, r0+rc). The chunk is
    /// packed contiguously ([gc, M, rc, W]) so the shader sees a plain block.
    /// </summary>
    private void Run(DerivedKind kind, int gc, int m, int h, int w, float[] input, float[]? truth,
        Span<float> output, int g0, int r0, int rc)
    {
        int grid = h * w, chunkGrid = rc * w;
        var packed = new float[(long)gc * m * chunkGrid];
        for (int g = 0; g < gc; g++)
            for (int k = 0; k < m; k++)
                input.AsSpan((int)(((long)(g0 + g) * m + k) * grid + (long)r0 * w), chunkGrid)
                    .CopyTo(packed.AsSpan((g * m + k) * chunkGrid, chunkGrid));
        float[] packedTruth;
        if (truth is not null)
        {
            packedTruth = new float[(long)gc * chunkGrid];
            for (int g = 0; g < gc; g++)
                truth.AsSpan((int)((long)(g0 + g) * grid + (long)r0 * w), chunkGrid)
                    .CopyTo(packedTruth.AsSpan(g * chunkGrid, chunkGrid));
        }
        else packedTruth = new float[4]; // unused by mean / variance; bindings need a buffer

        var result = _thread.Invoke(() => Dispatch(kind, gc, m, w, rc, chunkGrid, packed, packedTruth));
        Dispatches++;
        var values = MemoryMarshal.Cast<byte, float>(result);
        for (int g = 0; g < gc; g++)
            values.Slice(g * chunkGrid, chunkGrid)
                .CopyTo(output.Slice((int)((long)(g0 + g) * grid + (long)r0 * w), chunkGrid));
    }

    /// <summary>The RenderingDevice part of one dispatch; runs on the GPU thread.</summary>
    private byte[] Dispatch(DerivedKind kind, int gc, int m, int w, int rc, int chunkGrid,
        float[] packed, float[] packedTruth)
    {
        var inBuf = CreateBuffer(packed);
        var truthBuf = CreateBuffer(packedTruth);
        uint outBytes = (uint)((long)gc * chunkGrid * sizeof(float));
        var outBuf = _rd.StorageBufferCreate(outBytes);
        var uniforms = new Godot.Collections.Array<RDUniform>
        {
            Storage(0, inBuf), Storage(1, truthBuf), Storage(2, outBuf),
        };
        var set = _rd.UniformSetCreate(uniforms, _shader, 0);

        Span<uint> pc = stackalloc uint[8];
        pc[0] = (uint)rc; pc[1] = (uint)w; pc[2] = (uint)m; pc[3] = (uint)gc; pc[4] = (uint)kind;
        var pcBytes = MemoryMarshal.AsBytes(pc).ToArray();

        long list = _rd.ComputeListBegin();
        _rd.ComputeListBindComputePipeline(list, _pipeline);
        _rd.ComputeListBindUniformSet(list, set, 0);
        _rd.ComputeListSetPushConstant(list, pcBytes, (uint)pcBytes.Length);
        _rd.ComputeListDispatch(list,
            (uint)((w + PixelsPerGroup - 1) / PixelsPerGroup),
            (uint)((rc + PixelsPerGroup - 1) / PixelsPerGroup),
            (uint)gc);
        _rd.ComputeListEnd();
        _rd.Submit();
        _rd.Sync();

        var result = _rd.BufferGetData(outBuf);
        _rd.FreeRid(set);
        _rd.FreeRid(inBuf);
        _rd.FreeRid(truthBuf);
        _rd.FreeRid(outBuf);
        return result;
    }

    private Rid CreateBuffer(float[] data)
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data.AsSpan());
        return _rd.StorageBufferCreate((uint)bytes.Length, bytes, (RenderingDevice.StorageBufferUsage)0);
    }

    private static RDUniform Storage(int binding, Rid buffer)
    {
        var u = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = binding };
        u.AddId(buffer);
        return u;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _thread.Invoke(() =>
            {
                _rd.FreeRid(_pipeline);
                _rd.FreeRid(_shader);
                _rd.Free();
            });
            _thread.Stop();
        }
    }
}
