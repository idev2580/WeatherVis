using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Identity of one in-memory block (A-13). <paramref name="Level"/> is the
/// dataset's own level index (-1 = no level axis). <paramref name="Member"/>
/// is the member index for ensemble raw / squared_error, else -1.
/// Raw GT blocks are keyed per GT dataset; a "GT" channel spans them.
/// </summary>
public sealed record SliceKey(string DatasetId, string VarName, int Level, DerivedKind Kind, int Member)
{
    public override string ToString() =>
        $"{DatasetId[..Math.Min(8, DatasetId.Length)]}/{VarName}/L{Level}/{Kind}/m{Member}";
}

/// <summary>
/// One block covering the whole Load range of a channel, laid out
/// <c>[T, L, H, W]</c> (member axis already fixed or reduced).
/// <see cref="TimeStart"/>/<see cref="LeadStart"/> are the dataset indices of
/// the first row, so a dataset (time, lead) index maps to row
/// <c>(t - TimeStart) * L + (l - LeadStart)</c>.
/// </summary>
public sealed class Slice
{
    public required SliceKey Key { get; init; }
    public required float[] Data { get; init; }
    public required int T { get; init; }
    public required int L { get; init; }
    public required int H { get; init; }
    public required int W { get; init; }
    public required int TimeStart { get; init; }
    public required int LeadStart { get; init; }

    /// <summary>The dataset's raw time coordinate (index → time value).</summary>
    public required double[] TimeCoord { get; init; }

    /// <summary>Row of a time value on this slice's time axis, or -1.</summary>
    public int TimeIndexOf(double time) => Array.BinarySearch(TimeCoord, time) is int i and >= 0 ? i : -1;

    public long Bytes => (long)Data.Length * sizeof(float);
    internal long LastUse;

    /// <summary>Offset of the grid at dataset indices (t, l), or -1 when outside.</summary>
    public int GridOffset(int t, int l)
    {
        int rt = t - TimeStart, rl = l - LeadStart;
        if (rt < 0 || rt >= T || rl < 0 || rl >= L) return -1;
        return (rt * L + rl) * H * W;
    }
}

/// <summary>
/// The shared in-memory store for channel data (A-13, A-14). Every cell
/// showing the same data reads the same <see cref="Slice"/>: nothing is
/// loaded twice. Slices used by a cell are pinned; the others stay as an LRU
/// cache and are evicted (oldest use first) while the total exceeds
/// <see cref="BudgetBytes"/>. Thread-safe: workers may read it while
/// preparing; only the main thread adds slices.
/// </summary>
public sealed class ChannelStore
{
    private readonly object _lock = new();
    private readonly Dictionary<SliceKey, Slice> _slices = new();
    private HashSet<SliceKey> _pinned = new();
    private long _clock;
    private long _budget = long.MaxValue;

    /// <summary>LRU limit for unpinned slices (default: unlimited; the app sets 25% of RAM).</summary>
    public long BudgetBytes
    {
        get { lock (_lock) return _budget; }
        set
        {
            lock (_lock) _budget = Math.Max(0, value);
            Evict();
        }
    }

    /// <summary>Raised (on the caller's thread) after slices are added or evicted.</summary>
    public event EventHandler? Changed;

    public int Count { get { lock (_lock) return _slices.Count; } }

    public long TotalBytes { get { lock (_lock) return _slices.Values.Sum(s => s.Bytes); } }

    public bool Contains(SliceKey key) { lock (_lock) return _slices.ContainsKey(key); }

    public IReadOnlyList<SliceKey> Keys { get { lock (_lock) return _slices.Keys.ToList(); } }

    /// <summary>Looks a slice up and marks it as just used.</summary>
    public Slice? TryGet(SliceKey key)
    {
        lock (_lock)
        {
            if (!_slices.TryGetValue(key, out var s)) return null;
            s.LastUse = ++_clock;
            return s;
        }
    }

    /// <summary>Adds slices (replacing equal keys), then evicts over budget.</summary>
    public void AddRange(IEnumerable<Slice> slices)
    {
        lock (_lock)
        {
            foreach (var s in slices)
            {
                s.LastUse = ++_clock;
                _slices[s.Key] = s;
            }
            EvictLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets the keys cells are showing; they are never evicted.</summary>
    public void SetPinned(IEnumerable<SliceKey> keys)
    {
        lock (_lock) _pinned = keys.ToHashSet();
        Evict();
    }

    public bool IsPinned(SliceKey key) { lock (_lock) return _pinned.Contains(key); }

    /// <summary>Drops unpinned slices, least recently used first, until within budget.</summary>
    public int Evict()
    {
        int evicted;
        lock (_lock) evicted = EvictLocked();
        if (evicted > 0) Changed?.Invoke(this, EventArgs.Empty);
        return evicted;
    }

    private int EvictLocked()
    {
        long total = _slices.Values.Sum(s => s.Bytes);
        if (total <= _budget) return 0;
        int evicted = 0;
        foreach (var s in _slices.Values.Where(s => !_pinned.Contains(s.Key))
                     .OrderBy(s => s.LastUse).ToList())
        {
            if (total <= _budget) break;
            _slices.Remove(s.Key);
            total -= s.Bytes;
            evicted++;
        }
        return evicted;
    }

    public void Clear()
    {
        lock (_lock) _slices.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
