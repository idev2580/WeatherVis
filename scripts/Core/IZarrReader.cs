using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Minimal reader contract over a zarr group. Two implementations exist:
/// <see cref="NativeZarrReader"/> (TensorStore GDExtension, production) and
/// <see cref="ZarrBridgeMock"/> (synthetic data, UI development without a
/// native build). All bulk reads target caller-owned buffers.
/// </summary>
public interface IZarrReader : IDisposable
{
    /// <summary>Opens the group at <paramref name="groupPath"/> and returns its schema.</summary>
    ZarrStoreSchema Open(string groupPath);

    /// <summary>
    /// Reads a hyperslab of <paramref name="varName"/> cast to float32 into
    /// <paramref name="dst"/> (C-order, must hold Prod(shape) elements).
    /// </summary>
    void ReadF32(string varName, long[] origin, long[] shape, float[] dst);

    /// <summary>Same as <see cref="ReadF32"/> but cast to float64 (for 1-D coordinates).</summary>
    void ReadF64(string varName, long[] origin, long[] shape, double[] dst);
}
