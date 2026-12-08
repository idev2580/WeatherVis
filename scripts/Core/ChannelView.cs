using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// What one channel shows on each playback frame at the selected lead: a
/// reference into a shared <see cref="Slice"/> (no copy), or nothing (gray).
/// Built from the store; shared by every cell showing the same channel.
/// Pure C#: the regression harness checks it against direct reads.
/// </summary>
public sealed class ChannelView
{
    public readonly record struct FrameRef(float[] Data, int Offset);

    public required int H { get; init; }
    public required int W { get; init; }
    public required HoverProbe.GridGeometry Geometry { get; init; }
    public required IReadOnlyList<FrameRef?> Frames { get; init; }
    public required double Min { get; init; }
    public required double Max { get; init; }

    public bool HasAnyData => Frames.Any(f => f is not null);

    /// <summary>The grid of one frame (empty when the frame has no data).</summary>
    public ReadOnlySpan<float> Frame(int index) =>
        index >= 0 && index < Frames.Count && Frames[index] is FrameRef f
            ? new ReadOnlySpan<float>(f.Data, f.Offset, H * W)
            : ReadOnlySpan<float>.Empty;

    /// <summary>
    /// Builds the view, or returns null while any slice the channel needs is
    /// not in the store yet (the cell shows "Loading…"). A view whose frames
    /// are all empty means the channel has no data in the Load range.
    /// </summary>
    public static ChannelView? Build(LoadContext ctx, ChannelStore store, ChannelSelection sel,
        IReadOnlyList<double> frames, long leadHours) =>
        Build(ctx, store, sel, frames, Enumerable.Repeat(leadHours, frames.Count).ToArray());

    /// <summary>
    /// 프레임마다 리드가 다를 수 있는 형태(A-23 초기화 고정: 리드 = 프레임 − 초기화).
    /// 예보는 초기화 시각 = 프레임 − 리드인 예보를 보여 준다.
    /// </summary>
    public static ChannelView? Build(LoadContext ctx, ChannelStore store, ChannelSelection sel,
        IReadOnlyList<double> frames, IReadOnlyList<long> frameLeads)
    {
        var keys = ChannelLoader.DisplayKeys(ctx, sel);
        var slices = new List<Slice>();
        foreach (var k in keys)
        {
            var s = store.TryGet(k);
            if (s is null) return null;
            slices.Add(s);
        }

        var refs = new FrameRef?[frames.Count];
        int h = 0, w = 0;
        WeatherDataset? geomDs = null;
        for (int i = 0; i < frames.Count; i++)
        {
            foreach (var s in slices)
            {
                var ds = ctx.Registry.Datasets.FirstOrDefault(d => d.Id == s.Key.DatasetId);
                var plan = ds is null ? null : ctx.PlanOf(ds.Id);
                if (ds is null || plan is null) continue;
                int off;
                if (ds.IsForecast)
                {
                    if (!ChannelLoader.TryResolveAxes(ds, plan, frames[i], frameLeads[i], out int t, out int l))
                        continue;
                    off = s.GridOffset(t, l);
                }
                else off = s.GridOffset(s.TimeIndexOf(frames[i]), 0);
                if (off < 0) continue;
                if (geomDs is null) { geomDs = ds; h = s.H; w = s.W; }
                if (s.H != h || s.W != w) continue; // grid differs from the first: gray
                refs[i] = new FrameRef(s.Data, off);
                break;
            }
        }

        // Geometry comes from the dataset behind the first frame with data,
        // or from any display dataset when nothing is covered.
        geomDs ??= keys.Select(k => ctx.Registry.Datasets.FirstOrDefault(d => d.Id == k.DatasetId))
            .FirstOrDefault(d => d is not null);
        if (geomDs is null || geomDs.Latitudes.Length < 2 || geomDs.Longitudes.Length < 2)
            return null;
        if (h == 0) { h = geomDs.Latitudes.Length; w = geomDs.Longitudes.Length; }

        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var f in refs)
        {
            if (f is not FrameRef r) continue;
            var span = new ReadOnlySpan<float>(r.Data, r.Offset, h * w);
            foreach (float v in span)
            {
                if (float.IsNaN(v)) continue;
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }
        if (double.IsPositiveInfinity(min)) min = max = 0;
        return new ChannelView
        {
            H = h, W = w, Frames = refs, Min = min, Max = max,
            Geometry = HoverProbe.FromCoords(geomDs.Latitudes, geomDs.Longitudes),
        };
    }
}
