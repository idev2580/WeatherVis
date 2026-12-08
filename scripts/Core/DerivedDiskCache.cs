using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WeatherVisGodot.Core;

/// <summary>
/// Disk cache for derived channels (A-21, SPEC Optimization Policy 2): one
/// <c>&lt;hash&gt;.bin</c> file per (dataset, variable, level, kind, member,
/// Load time range, lead range, ground truth used). A hit skips every read
/// and every computation. Files are written atomically (temp + rename), so
/// a crash never leaves a half file that later loads. Thread-safe: workers
/// read and write it; <see cref="CacheStore"/> counts and clears the files.
/// </summary>
public sealed class DerivedDiskCache(string dir)
{
    private const uint Magic = 0x32445657; // "WVD2"

    public string Dir { get; } = dir;

    /// <summary>Cache hits served so far (tests check "no recompute").</summary>
    public int Hits => _hits;

    private int _hits;

    /// <summary>
    /// Stable key of everything the derived values depend on. Coordinates are
    /// keyed by value (not index) so a different Load range never collides.
    /// </summary>
    public static string KeyOf(LoadContext ctx, WeatherDataset ds, DatasetLoadPlan plan, SliceKey key)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("v3|"); // v3: A-24 GT 격자 맞춤
        sb.Append(Path.GetFullPath(ds.Path)).Append('|').Append(key.VarName).Append('|');
        sb.Append(key.Level >= 0 ? ds.Levels[key.Level].ToString("R", inv) : "-").Append('|');
        sb.Append(key.Kind).Append('|');
        sb.Append(key.Member >= 0 ? ds.MemberIds[key.Member].ToString(inv) : "-").Append('|');
        sb.Append(ds.Convention).Append('|');
        int t0 = plan.TimeStartIndex, t1 = plan.TimeEndIndexExclusive;
        sb.Append(t1 > t0 ? $"{ds.InitTimes[t0].ToString("R", inv)}..{ds.InitTimes[t1 - 1].ToString("R", inv)}#{t1 - t0}" : "none");
        sb.Append('|');
        if (ds.IsForecast)
        {
            int l0 = plan.LeadStartIndex, l1 = plan.LeadEndIndexExclusive;
            sb.Append(l1 > l0 ? $"{ds.LeadHours[l0]}..{ds.LeadHours[l1 - 1]}#{l1 - l0}" : "none");
        }
        // squared_error and crps depend on the ground truth they were scored against.
        if (key.Kind is DerivedKind.SquaredError or DerivedKind.CRPS)
            foreach (var gt in ctx.Registry.GroundTruths.Where(g => g.HasVariable(key.VarName))
                         .OrderBy(g => g.Path, StringComparer.Ordinal))
            {
                var gp = ctx.PlanOf(gt.Id);
                sb.Append("|gt:").Append(Path.GetFullPath(gt.Path));
                if (gp is not null && gp.TimeEndIndexExclusive > gp.TimeStartIndex)
                    sb.Append('@').Append(gt.InitTimes[gp.TimeStartIndex].ToString("R", inv))
                      .Append("..").Append(gt.InitTimes[gp.TimeEndIndexExclusive - 1].ToString("R", inv));
            }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    public string PathOf(string cacheKey) => Path.Combine(Dir, cacheKey + ".bin");

    /// <summary>Loads a cached slice; false on miss or any unreadable/mismatched file.</summary>
    public bool TryLoad(string cacheKey, SliceKey key, WeatherDataset ds, out Slice slice)
    {
        slice = null!;
        string path = PathOf(cacheKey);
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            if (br.ReadUInt32() != Magic) return false;
            int t = br.ReadInt32(), l = br.ReadInt32(), h = br.ReadInt32(), w = br.ReadInt32();
            int ts = br.ReadInt32(), ls = br.ReadInt32();
            long count = (long)t * l * h * w;
            if (t < 0 || l < 0 || h <= 0 || w <= 0 || fs.Length - fs.Position != count * sizeof(float))
                return false;
            var data = new float[count];
            fs.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
            slice = new Slice
            {
                Key = key, Data = data, T = t, L = l, H = h, W = w,
                TimeStart = ts, LeadStart = ls, TimeCoord = ds.InitTimes,
            };
            System.Threading.Interlocked.Increment(ref _hits);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is EndOfStreamException)
        {
            return false;
        }
    }

    /// <summary>Writes a slice (best effort: a full disk only loses the cache).</summary>
    public void Save(string cacheKey, Slice s)
    {
        string path = PathOf(cacheKey);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Dir);
            using (var fs = File.Create(tmp))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(Magic);
                bw.Write(s.T); bw.Write(s.L); bw.Write(s.H); bw.Write(s.W);
                bw.Write(s.TimeStart); bw.Write(s.LeadStart);
                bw.Flush();
                fs.Write(MemoryMarshal.AsBytes(s.Data.AsSpan()));
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
