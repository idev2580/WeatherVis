using System;
using System.Collections.Generic;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.Viz;

/// <summary>
/// GPU side of "no duplicate loads" (A-13): one <see cref="Texture2DArray"/>
/// per (channel, playback view = fixed lead or fixed init, data generation),
/// shared by every cell that shows it
/// (SPEC policy 3: the whole sequence is uploaded once; frames only switch
/// layers). Reference-counted by cells; the texture is dropped as soon as
/// no cell uses it (GPU memory is not LRU-cached). Main thread only.
/// </summary>
public sealed class ChannelTextureCache
{
    internal readonly record struct Key(ChannelSelection Selection, string View, int Generation);

    /// <summary>A shared view + its uploaded texture (null when no frame has data).</summary>
    public sealed class Entry
    {
        internal Key CacheKey;
        internal int Refs;
        public required ChannelView View { get; init; }
        public required Texture2DArray? Texture { get; init; }
    }

    private readonly Dictionary<Key, Entry> _entries = new();

    /// <summary>Number of live textures (tests check sharing through this).</summary>
    public int Count => _entries.Count;

    /// <summary>Uploads performed so far (tests check "upload once").</summary>
    public int Uploads { get; private set; }

    /// <summary>
    /// The shared entry for a cell's channel in the current playback view, uploading
    /// it on first use; null while the channel's data is not loaded yet.
    /// Every non-null result must be paired with <see cref="Release"/>.
    /// </summary>
    public Entry? Acquire(AppState state, ChannelSelection sel)
    {
        var ctx = state.Context;
        if (ctx is null) return null;
        var key = new Key(sel, state.Playback.ViewKey, state.DataGeneration);
        if (_entries.TryGetValue(key, out var e))
        {
            e.Refs++;
            return e;
        }
        var view = ChannelView.Build(ctx, state.Channels, sel, state.Playback.Frames, state.Playback.FrameLeads);
        if (view is null) return null;
        e = new Entry
        {
            CacheKey = key,
            Refs = 1,
            View = view,
            Texture = view.HasAnyData ? Upload(view) : null,
        };
        if (e.Texture is not null) Uploads++;
        _entries[key] = e;
        return e;
    }

    public void Release(Entry entry)
    {
        if (--entry.Refs > 0) return;
        _entries.Remove(entry.CacheKey);
    }

    private static Texture2DArray Upload(ChannelView view)
    {
        int h = view.H, w = view.W;
        var images = new Godot.Collections.Array<Image>();
        var bytes = new byte[h * w * sizeof(float)];
        var nan = new float[h * w];
        Array.Fill(nan, float.NaN);
        for (int i = 0; i < view.Frames.Count; i++)
        {
            var grid = view.Frame(i);
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(grid.IsEmpty ? nan : grid)
                .CopyTo(bytes);
            images.Add(Image.CreateFromData(w, h, false, Image.Format.Rf, bytes));
        }
        var tex = new Texture2DArray();
        if (tex.CreateFromImages(images) != Error.Ok)
            throw new InvalidOperationException("Texture2DArray upload failed.");
        return tex;
    }
}
