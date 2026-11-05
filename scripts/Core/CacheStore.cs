using System;
using System.IO;

namespace WeatherVisGodot.Core;

/// <summary>
/// File-cache manager for derived grids (SPEC Optimization Policy 2).
/// Owns the cache directory path; the grids themselves live in
/// <see cref="DerivedStore"/> (point its <c>CacheDir</c> at
/// <see cref="Dir"/> to persist). Only <c>*.bin</c> files written by
/// <see cref="DerivedStore.SaveCache"/> are counted or deleted — anything
/// else in the directory is left alone. Pure C# (no Godot dependency).
/// </summary>
public sealed class CacheStore
{
    /// <summary>Default cache dir, relative to the project working directory.</summary>
    public const string DefaultDir = "data/cache";

    /// <summary>Current cache directory (as given; may be relative).</summary>
    public string Dir { get; private set; }

    /// <summary>Last IO error message, or null when the last op succeeded.</summary>
    public string? LastError { get; private set; }

    /// <summary>Raised after <see cref="Dir"/> changes via <see cref="TrySetDir"/>.</summary>
    public event EventHandler? DirChanged;

    public CacheStore(string? dir = null)
    {
        Dir = string.IsNullOrWhiteSpace(dir) ? DefaultDir : dir.Trim();
    }

    /// <summary>Switches the cache directory. Returns false for a blank path.</summary>
    public bool TrySetDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string trimmed = path.Trim();
        if (Dir == trimmed) return true;
        Dir = trimmed;
        DirChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Creates the directory if missing. Returns false on IO errors.</summary>
    public bool Ensure()
    {
        LastError = null;
        try
        {
            Directory.CreateDirectory(Dir);
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            LastError = e.Message;
            return false;
        }
    }

    /// <summary>Counts the derived-grid files (<c>*.bin</c>) and their bytes.</summary>
    public (int Files, long Bytes) Stats()
    {
        int files = 0;
        long bytes = 0;
        try
        {
            if (!Directory.Exists(Dir)) return (0, 0);
            foreach (string path in Directory.GetFiles(Dir, "*.bin"))
            {
                files++;
                bytes += new FileInfo(path).Length;
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            LastError = e.Message;
        }
        return (files, bytes);
    }

    /// <summary>
    /// Deletes the derived-grid files (<c>*.bin</c>) only. Returns the number
    /// of files deleted; other files are kept.
    /// </summary>
    public int Clear()
    {
        LastError = null;
        int deleted = 0;
        try
        {
            if (!Directory.Exists(Dir)) return 0;
            foreach (string path in Directory.GetFiles(Dir, "*.bin"))
            {
                try
                {
                    File.Delete(path);
                    deleted++;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    LastError = e.Message;
                }
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            LastError = e.Message;
        }
        return deleted;
    }
}
