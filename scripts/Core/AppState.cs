using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Single owner of shared state (SPEC Plan 4): dataset list, load result,
/// playback timeline, and the display time unit. Panels only subscribe to
/// <see cref="LoadChanged"/> / <see cref="DatasetsChanged"/> and render.
/// Pure C# (no Godot dependency) so the regression harness drives it directly;
/// per-frame slice lookup for VisualizationHost lands in Plan 5.
/// </summary>
public sealed class AppState
{
    public DatasetRegistry Registry { get; } = new();
    public DataCache Cache { get; } = new();
    public PlaybackState Playback { get; } = new();

    public LoadOutcome? LastOutcome { get; private set; }

    /// <summary>Display units for valid times (e.g. "hours since 1959-01-01").</summary>
    public string TimeUnit { get; private set; } = string.Empty;

    /// <summary>Raised after a load completes (frames + leads rebuilt).</summary>
    public event EventHandler? LoadChanged;

    /// <summary>Raised when the dataset list changes (import/remove).</summary>
    public event EventHandler? DatasetsChanged;

    public void NotifyDatasetsChanged() =>
        DatasetsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Plans, bulk-loads every channel of every dataset in range (SPEC: all at
    /// load time, never during interaction), then rebuilds the playback timeline
    /// from the union of plan frames. Throws on read errors (cache is cleared
    /// first); the caller surfaces the message.
    /// </summary>
    public LoadOutcome Load(Func<IZarrReader> readerFactory, LoadRequest request)
    {
        var outcome = LoadPlanner.Plan(Registry.Datasets, request);
        Cache.Clear();
        using var reader = readerFactory();
        foreach (var plan in outcome.Plans)
            foreach (var variable in plan.Dataset.Variables)
                Cache.LoadDataset(plan.Dataset, plan, variable.Name, reader);
        ApplyLoad(outcome);
        return outcome;
    }

    /// <summary>Rebuilds playback + display state from an existing outcome (no IO).</summary>
    public void ApplyLoad(LoadOutcome outcome)
    {
        LastOutcome = outcome;

        var union = new SortedSet<double>();
        foreach (var plan in outcome.Plans)
            foreach (double f in plan.Frames)
                union.Add(f);
        // Preserve the current lead choice when it survives the reload.
        long preferred = Playback.SelectedLeadHours;
        Playback.SetFrames(union);

        var leads = new SortedSet<long>();
        foreach (var plan in outcome.Plans)
        {
            if (!plan.Dataset.IsForecast) continue;
            for (int i = plan.LeadStartIndex;
                 i < plan.LeadEndIndexExclusive && i < plan.Dataset.LeadHours.Length;
                 i++)
                leads.Add(plan.Dataset.LeadHours[i]);
        }
        Playback.SetLeadOptions(leads, preferred);

        TimeUnit = Registry.Datasets
            .Select(d => d.TimeUnit)
            .FirstOrDefault(u => !string.IsNullOrEmpty(u)) ?? string.Empty;

        LoadChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Formatted valid time of the current frame ("—" when empty).</summary>
    public string FormatCurrentTime() =>
        Playback.FrameCount == 0
            ? "—"
            : TimeUtils.Format(Playback.CurrentTime, TimeUnit);
}
