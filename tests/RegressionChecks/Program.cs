using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WeatherVisGodot.Core;

// Regression checks for Plan 3: external axis order must not matter.
// Internal storage is canonical: [Time, Lead, Level, Member, Lat, Lon]
// with Lat/Lon last and adjacent (compute-shader/texture requirement).

int failures = 0;
void Check(bool cond, string name)
{
    Console.WriteLine((cond ? "PASS " : "FAIL ") + name);
    if (!cond) failures++;
}

string root = FindSamples();

static string FindSamples()
{
    // Walk up from the test binary (and the CWD as a fallback) so the
    // harness runs on any checkout path or OS.
    var starts = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
    foreach (string start in starts)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            string cand = Path.Combine(dir.FullName, "data", "samples");
            if (Directory.Exists(cand))
                return cand;
            dir = dir.Parent;
        }
    }
    throw new DirectoryNotFoundException("data/samples not found above " + AppContext.BaseDirectory);
}

// ---- 1. GT order independence (t2m + level variable) ----
var reg = new DatasetRegistry();
WeatherDataset gtNormal, gtPermuted;
using (var r = new ZarrBridgeMock())
    gtNormal = reg.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new PermutingReader(new ZarrBridgeMock()))
    gtPermuted = new DatasetRegistry().Import(r, root + "/mini_gt.zarr",
        new ImportOptions(TimeConvention.ValidTime));

var planNormal = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(0, 30, 0)).Plans[0];
var planPermuted = LoadPlanner.Plan(new[] { gtPermuted }, new LoadRequest(0, 30, 0)).Plans[0];

var cacheN = new DataCache();
var cacheP = new DataCache();
using (var r = new ZarrBridgeMock())
{
    cacheN.LoadDataset(gtNormal, planNormal, "2m_temperature", r);
    cacheN.LoadDataset(gtNormal, planNormal, "temperature", r);
}
using (var r = new PermutingReader(new ZarrBridgeMock()))
{
    cacheP.LoadDataset(gtPermuted, planPermuted, "2m_temperature", r);
    cacheP.LoadDataset(gtPermuted, planPermuted, "temperature", r);
}

bool same = true;
for (int t = 0; t < 6 && same; t += 2)
    for (int la = 0; la < 9 && same; la += 3)
        for (int lo = 0; lo < 16 && same; lo += 5)
        {
            var q = new Dictionary<StandardDim, int>
                { [StandardDim.Time] = t, [StandardDim.Latitude] = la, [StandardDim.Longitude] = lo };
            if (cacheN.GetValue(gtNormal.Id, "2m_temperature", q) !=
                cacheP.GetValue(gtPermuted.Id, "2m_temperature", q)) same = false;
            var ql = new Dictionary<StandardDim, int>(q) { [StandardDim.Level] = 1 };
            if (cacheN.GetValue(gtNormal.Id, "temperature", ql) !=
                cacheP.GetValue(gtPermuted.Id, "temperature", ql)) same = false;
        }
Check(same, "GT values identical across axis orders");

// ---- 2. Ensemble order independence (member + lead axes) ----
WeatherDataset ensNormal, ensPermuted;
using (var r = new ZarrBridgeMock())
    ensNormal = new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));
using (var r = new PermutingReader(new ZarrBridgeMock()))
    ensPermuted = new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));

var cacheEN = new DataCache();
var cacheEP = new DataCache();
var planEN = LoadPlanner.Plan(new[] { ensNormal }, new LoadRequest(0, 30, 720)).Plans[0];
var planEP = LoadPlanner.Plan(new[] { ensPermuted }, new LoadRequest(0, 30, 720)).Plans[0];
using (var r = new ZarrBridgeMock())
    cacheEN.LoadDataset(ensNormal, planEN, "temperature", r);
using (var r = new PermutingReader(new ZarrBridgeMock()))
    cacheEP.LoadDataset(ensPermuted, planEP, "temperature", r);

bool sameEns = true;
for (int t = 0; t < 6 && sameEns; t += 5)
    for (int m = 0; m < 3 && sameEns; m++)
        for (int l = 0; l < 3 && sameEns; l++)
        {
            var q = new Dictionary<StandardDim, int>
            {
                [StandardDim.Time] = t, [StandardDim.Ensemble] = m,
                [StandardDim.PredictionTimedelta] = l, [StandardDim.Level] = 0,
                [StandardDim.Latitude] = 4, [StandardDim.Longitude] = 7,
            };
            if (cacheEN.GetValue(ensNormal.Id, "temperature", q) !=
                cacheEP.GetValue(ensPermuted.Id, "temperature", q)) sameEns = false;
        }
Check(sameEns, "Ensemble values identical across axis orders");

// ---- 3. Canonical internal layout: Lat/Lon last and adjacent ----
var axesN = cacheN.AxesOf(gtNormal.Id, "temperature");
var axesP = cacheP.AxesOf(gtPermuted.Id, "temperature");
StandardDim[] expected = { StandardDim.Time, StandardDim.Level, StandardDim.Latitude, StandardDim.Longitude };
Check(axesN.SequenceEqual(expected), $"canonical axes normal [{string.Join(",", axesN)}]");
Check(axesP.SequenceEqual(expected), $"canonical axes permuted [{string.Join(",", axesP)}]");
Check(cacheP.AxisOf(gtPermuted.Id, "temperature", StandardDim.Latitude) + 1 ==
      cacheP.AxisOf(gtPermuted.Id, "temperature", StandardDim.Longitude),
      "lat/lon adjacent in permuted load");

// ---- 4. Planner semantics ----
var empty = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(1000, 2000, 0));
Check(empty.Warning is not null, "empty range warns");
var ok = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(0, 30, 0));
Check(ok.Warning is null, "covered range no warning");
using (var r = new ZarrBridgeMock())
{
    var fc = new DatasetRegistry().Import(r, root + "/mini_forecast.zarr",
        new ImportOptions(TimeConvention.InitTime));
    var fp = LoadPlanner.Plan(new[] { fc }, new LoadRequest(0, 42, 10000)).Plans[0];
    Check(fp.Frames.SequenceEqual(new double[] { 0, 6, 12, 18, 24, 30, 36, 42 }), "init-time frames 0..42");
    Check(fp.LeadEndIndexExclusive == 3, "lead cap clamps to available leads");
}

// ---- 5. Out-of-range reads are NaN (SPEC gray-missing) ----
Check(float.IsNaN(cacheN.GetValue(gtNormal.Id, "2m_temperature",
    new Dictionary<StandardDim, int>
        { [StandardDim.Time] = 99, [StandardDim.Latitude] = 0, [StandardDim.Longitude] = 0 })),
    "out-of-range read is NaN");

// ---- 6. Time display (SPEC: Current Frame Datetime) ----
Check(TimeUtils.Format(0, "hours since 1959-01-01") == "1959-01-01 00:00", "epoch formats");
Check(TimeUtils.Format(6, "hours since 1959-01-01") == "1959-01-01 06:00", "6h formats");
Check(TimeUtils.Format(42, "nope") == "42", "unparseable units fall back to raw");

// ---- 7. Plan 4: AppState + PlaybackState ----
var app = new AppState();
using (var r = new ZarrBridgeMock())
    app.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    app.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.ValidTime));
Check(app.Registry.Datasets[0].TimeUnit == "hours since 1959-01-01", "time units plumbed from schema");
var outcome4 = app.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30, 720));
Check(outcome4.Warning is null, "plan4 load no warning");
Check(app.Playback.FrameCount == 6, $"union frames 6 (got {app.Playback.FrameCount})");
Check(app.FormatCurrentTime() == "1959-01-01 00:00", "current time formats via units");
Check(app.Cache.Has(app.Registry.Datasets[0].Id, "temperature"),
    "cache filled by AppState.Load");
Check(app.Playback.HasLeadChoice, "forecast load offers leads");
Check(app.Playback.LeadOptions.SequenceEqual(new long[] { 0, 6, 12 }), "lead options 0/6/12");
Check(app.Playback.SelectedLeadHours == 0, "default lead is smallest");
Check(app.Playback.SelectLead(6), "select lead 6");
Check(!app.Playback.SelectLead(999), "reject unknown lead");

// ---- 8. Plan 4: navigation / repeat / play ----
var pb = app.Playback;
Check(pb.SetFrame(2) && pb.CurrentIndex == 2 && pb.CurrentTime == 12, "goto frame 2 = t12");
Check(!pb.SetFrame(2), "same frame reports no change");
Check(pb.SetFrame(99) && pb.CurrentIndex == 5, "frame clamps to last");
Check(pb.SetFrame(-5) && pb.CurrentIndex == 0, "frame clamps to first");
pb.SetFrame(5);
pb.SetRepeat(false);
pb.SetPlaying(true);
Check(!pb.StepNext() && !pb.IsPlaying && pb.CurrentIndex == 5, "end stops playback without repeat");
pb.SetRepeat(true);
Check(pb.StepNext() && pb.CurrentIndex == 0, "repeat wraps to first");
Check(pb.StepPrev() && pb.CurrentIndex == 5, "repeat wraps prev to last");
pb.SetRepeat(false);
pb.SetFrame(0);
pb.SetPlaying(true);
Check(pb.Update(1.2) && pb.CurrentIndex == 2 && pb.IsPlaying, "Update(1.2s) advances 2 frames");
Check(pb.Update(10.0) && pb.CurrentIndex == 5 && !pb.IsPlaying, "long update clamps at end and stops");
Check(!pb.Update(1.0), "no advance while paused");

// ---- 9. Plan 4: one event keeps every subscriber in sync ----
int subA = 0, subB = 0;
pb.Changed += (_, _) => subA++;
pb.Changed += (_, _) => subB++;
pb.SetFrame(1);
Check(subA == 1 && subB == 1, "both subscribers see one frame change");
Check(!app.Playback.SelectLead(999) && subA == 1, "rejected lead raises no event");

// ---- 10. Plan 4: empty range is safe ----
var appEmpty = new AppState();
using (var r = new ZarrBridgeMock())
    appEmpty.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
var outcomeEmpty = appEmpty.Load(() => new ZarrBridgeMock(), new LoadRequest(1000, 2000, 0));
Check(outcomeEmpty.Warning is not null, "empty range still warns via AppState.Load");
Check(appEmpty.Playback.FrameCount == 0, "empty load has no frames");
Check(appEmpty.FormatCurrentTime() == "—", "empty time shows em-dash");
Check(!appEmpty.Playback.SetFrame(0) && !appEmpty.Playback.StepNext(), "empty navigation is no-op");
appEmpty.Playback.SetPlaying(true);
Check(!appEmpty.Playback.IsPlaying, "cannot play with no frames");
Check(!appEmpty.Playback.HasLeadChoice && !appEmpty.Playback.SelectLead(0), "no leads without forecast");

// ---- 11. Plan 4: GT-only load has no lead choice; dataset events fire ----
var appGt = new AppState();
using (var r = new ZarrBridgeMock())
    appGt.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
int dsEvents = 0, loadEvents = 0;
appGt.DatasetsChanged += (_, _) => dsEvents++;
appGt.LoadChanged += (_, _) => loadEvents++;
appGt.NotifyDatasetsChanged();
appGt.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30, 0));
Check(dsEvents == 1 && loadEvents == 1, "dataset/load events fire once");
Check(!appGt.Playback.HasLeadChoice, "GT-only load offers no leads");
Check(appGt.Playback.FrameCount == 6, "GT-only load still builds 6 frames");

// ---- 12. Plan 5: derived math primitives ----
Check(DerivedMetrics.MeanOf(new float[] { 9, 10, 11 }) == 10f, "mean 9/10/11");
Check(Math.Abs(DerivedMetrics.VarianceOf(new float[] { 9, 10, 11 }) - 2f / 3f) < 1e-6,
    "population variance 2/3");
Check(DerivedMetrics.SquaredError(10f, 7f) == 9f, "sqerr 3^2");
Check(float.IsNaN(DerivedMetrics.SquaredError(float.NaN, 7f)), "sqerr NaN propagates");
float crpsNarrow = DerivedMetrics.CRPSValue(new float[] { 9, 10, 11 }, 10f);
float crpsWide = DerivedMetrics.CRPSValue(new float[] { 8, 10, 12 }, 10f);
Check(crpsWide > crpsNarrow, $"CRPS monotone in spread ({crpsNarrow} < {crpsWide})");
Check(float.IsNaN(DerivedMetrics.CRPSValue(new float[] { 9, float.NaN, 11 }, 10f)),
    "CRPS NaN propagates");

// ---- 13. Plan 5: per-cell options + validation + cell list ----
var app5 = new AppState();
using (var r = new ZarrBridgeMock())
    app5.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    app5.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    app5.Registry.Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));
int cellEvents = 0, selectEvents = 0, splitEvents = 0;
app5.CellSelectionsChanged += (_, _) => cellEvents++;
app5.SelectedCellChanged += (_, _) => selectEvents++;
app5.SplitChanged += (_, _) => splitEvents++;
app5.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30, 720));

var dsItems = ChannelOptions.BuildDatasetItems(app5);
Check(dsItems.Count == 3 && dsItems[0].Id == "GT", "dataset items GT + 2 forecasts");
var fcDet = app5.Registry.Datasets.First(d => d.Kind == DatasetKind.DeterministicForecast);
var fcEns = app5.Registry.Datasets.First(d => d.Kind == DatasetKind.EnsembleForecast);
var detDerived = ChannelOptions.BuildDerivedItems(app5, fcDet.Id);
Check(detDerived.Select(d => d.Label).SequenceEqual(new[] { "raw", "squared_error" }),
    "deterministic offers raw + squared_error");
var ensDerived = ChannelOptions.BuildDerivedItems(app5, fcEns.Id);
Check(ensDerived.Any(d => d.Kind == DerivedKind.Mean && d.MemberIndex == -1), "ensemble offers mean");
Check(ensDerived.Any(d => d.Kind == DerivedKind.Variance), "ensemble offers variance");
Check(ensDerived.Any(d => d.Kind == DerivedKind.CRPS), "ensemble offers crps");
Check(ensDerived.Count(d => d.Kind == DerivedKind.Raw) == 3, "ensemble raw per member");
var gtDerived = ChannelOptions.BuildDerivedItems(app5, "GT");
Check(gtDerived.Count == 1 && gtDerived[0].Kind == DerivedKind.Raw, "GT offers raw only");
var gtLevels = ChannelOptions.BuildLevelItems(app5, "GT");
Check(gtLevels.Select(l => l.Label).SequenceEqual(new[] { "850", "1000" }), "GT levels union 850/1000");

var okRaw = new ChannelSelection(fcDet.Id, 0, "temperature", DerivedKind.Raw, -1);
Check(ChannelOptions.Validate(app5, okRaw).Ok, "det raw valid");
Check(!ChannelOptions.Validate(app5,
    new ChannelSelection(fcDet.Id, -1, "temperature", DerivedKind.Raw, -1)).Ok,
    "leveled var rejects NoLevel");
Check(ChannelOptions.Validate(app5,
    new ChannelSelection("GT", -1, "2m_temperature", DerivedKind.Raw, -1)).Ok,
    "GT 2m_temperature raw valid");
Check(!ChannelOptions.Validate(app5,
    new ChannelSelection("GT", 0, "temperature", DerivedKind.Mean, -1)).Ok,
    "GT rejects mean");
Check(!ChannelOptions.Validate(app5,
    new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Raw, -1)).Ok,
    "ensemble raw requires member");
Check(ChannelOptions.Validate(app5,
    new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, -1)).Ok,
    "ensemble mean valid");
Check(!ChannelOptions.Validate(app5,
    new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, 0)).Ok,
    "aggregate rejects member");

// One rule per cell; the list length always equals the split.
Check(app5.CellSelections.Count == 1 && app5.SelectedCell == 0 && cellEvents >= 1,
    "one default cell rule on load");
var ensMean = new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, -1);
var detRaw = new ChannelSelection(fcDet.Id, 0, "temperature", DerivedKind.Raw, -1);
app5.SetSplit(2, 2);
Check(app5.CellCount == 4 && app5.CellSelections.Count == 4 && splitEvents == 1,
    "2x2 split yields 4 cell rules");
Check(app5.TrySetCellSelection(0, ensMean), "cell 0 takes ensemble mean");
Check(app5.TrySetCellSelection(1, detRaw), "cell 1 takes det raw");
Check(app5.CellSelections[0] == ensMean && app5.CellSelections[1] == detRaw,
    "cells keep independent rules");
var keep = app5.CellSelections[1];
Check(!app5.TrySetCellSelection(1,
    new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Raw, -1)),
    "invalid per-cell rule rejected");
Check(app5.CellSelections[1] == keep && app5.CellSelections[0] == ensMean,
    "rejected edit keeps both cells");
Check(!app5.TrySetCellSelection(7, detRaw), "out-of-range cell rejected");
app5.SelectCell(2);
Check(app5.SelectedCell == 2 && selectEvents >= 1, "cell selection switches");
bool threw = false;
try { app5.SelectCell(7); } catch (ArgumentOutOfRangeException) { threw = true; }
Check(threw, "selecting missing cell throws");
app5.SetSplit(1, 1);
Check(app5.CellSelections.Count == 1 && app5.CellSelections[0] == ensMean
    && app5.SelectedCell == 0, "shrinking split truncates and reclamps");
bool threwSplit = false;
try { app5.SetSplit(0, 2); } catch (ArgumentOutOfRangeException) { threwSplit = true; }
Check(threwSplit, "zero-row split rejected");

// ---- 14. Plan 5: precompute + resolve vs direct cache reads ----
Check(app5.Derived.Count > 0, $"derived store filled ({app5.Derived.Count})");
var selMean = new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, -1);
Check(app5.Derived.TryResolveGrid(app5, selMean, 12.0, 6, out var meanGrid, out int mh, out int mw)
    && mh == 9 && mw == 16, "resolve ensemble mean grid 9x16");
bool meanOk = true;
for (int la = 0; la < 9 && meanOk; la += 4)
    for (int lo = 0; lo < 16 && meanOk; lo += 5)
    {
        double s = 0;
        for (int m = 0; m < 3; m++)
            s += app5.Cache.GetValue(fcEns.Id, "temperature", new Dictionary<StandardDim, int>
            {
                [StandardDim.Time] = 2, [StandardDim.Ensemble] = m,
                [StandardDim.PredictionTimedelta] = 1, [StandardDim.Level] = 1,
                [StandardDim.Latitude] = la, [StandardDim.Longitude] = lo,
            });
        if (Math.Abs(meanGrid[la * 16 + lo] - s / 3) > 1e-4) meanOk = false;
    }
Check(meanOk, "precomputed mean matches cache members");
var selSq = new ChannelSelection(fcDet.Id, 0, "temperature", DerivedKind.SquaredError, -1);
Check(app5.Derived.TryResolveGrid(app5, selSq, 12.0, 0, out var sqGrid, out _, out _),
    "resolve deterministic squared_error");
float fDet = app5.Cache.GetValue(fcDet.Id, "temperature", new Dictionary<StandardDim, int>
{
    [StandardDim.Time] = 2, [StandardDim.PredictionTimedelta] = 0, [StandardDim.Level] = 0,
    [StandardDim.Latitude] = 3, [StandardDim.Longitude] = 7,
});
var gtDs = app5.Registry.GroundTruths.First();
float fGt = app5.Cache.GetValue(gtDs.Id, "temperature", new Dictionary<StandardDim, int>
{
    [StandardDim.Time] = 2, [StandardDim.Level] = 0,
    [StandardDim.Latitude] = 3, [StandardDim.Longitude] = 7,
});
Check(Math.Abs(sqGrid[3 * 16 + 7] - (fDet - fGt) * (fDet - fGt)) < 1e-4,
    "squared_error matches (fc-gt)^2");
Check(!app5.Derived.TryResolveGrid(app5, selMean, 1000.0, 6, out _, out _, out _),
    "uncovered valid time does not resolve");

// ---- 15. Plan 5: GT single-item resolve ----
var selGtRaw = new ChannelSelection("GT", -1, "2m_temperature", DerivedKind.Raw, -1);
Check(app5.Derived.TryResolveGrid(app5, selGtRaw, 18.0, 0, out var gtGrid, out _, out _),
    "resolve GT raw");
float fGtDirect = app5.Cache.GetValue(gtDs.Id, "2m_temperature",
    new Dictionary<StandardDim, int>
        { [StandardDim.Time] = 3, [StandardDim.Latitude] = 1, [StandardDim.Longitude] = 2 });
Check(Math.Abs(gtGrid[1 * 16 + 2] - fGtDirect) < 1e-6, "GT grid matches direct read");
var selGtT = new ChannelSelection("GT", 0, "temperature", DerivedKind.Raw, -1);
Check(app5.Derived.TryResolveGrid(app5, selGtT, 18.0, 0, out var gtT, out _, out _),
    "resolve GT leveled variable");

// ---- 16. Plan 5: InitTime convention resolve ----
var appInit = new AppState();
using (var r = new ZarrBridgeMock())
    appInit.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    appInit.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
appInit.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30, 720));
var fcInit = appInit.Registry.Datasets.First(d => d.IsForecast);
var selInit = new ChannelSelection(fcInit.Id, 0, "temperature", DerivedKind.Raw, -1);
Check(appInit.Derived.TryResolveGrid(appInit, selInit, 18.0, 6, out var initGrid, out _, out _),
    "resolve init-time raw via init=valid-lead");
float fInitDirect = appInit.Cache.GetValue(fcInit.Id, "temperature",
    new Dictionary<StandardDim, int>
    {
        [StandardDim.Time] = 2, [StandardDim.PredictionTimedelta] = 1, [StandardDim.Level] = 0,
        [StandardDim.Latitude] = 4, [StandardDim.Longitude] = 9,
    });
Check(Math.Abs(initGrid[4 * 16 + 9] - fInitDirect) < 1e-6, "init-time grid matches direct read");

// ---- 17. Plan 5: file cache roundtrip ----
string tmpCache = Path.Combine(Path.GetTempPath(), "wvd_" + Guid.NewGuid().ToString("N"));
app5.Derived.CacheDir = tmpCache;
int saved = app5.Derived.SaveCache();
Check(saved == app5.Derived.Count && saved > 0, $"cache files saved ({saved})");
var reloaded = new DerivedStore { CacheDir = tmpCache };
int loaded = reloaded.LoadCache(app5);
Check(loaded == saved, $"cache reload count matches ({loaded})");
Check(reloaded.TryResolveGrid(app5, selMean, 12.0, 6, out var meanGrid2, out _, out _)
    && meanGrid.SequenceEqual(meanGrid2), "reloaded grid identical");
Directory.Delete(tmpCache, recursive: true);

// ---- 18. Plan 5: gaussian fixture vs analytic values ----
var rng = new Random(12345);
const int gn = 20000;
var gauss = new float[gn];
for (int i = 0; i < gn; i += 2)
{
    double u1 = 1.0 - rng.NextDouble();
    double u2 = 1.0 - rng.NextDouble();
    double r = Math.Sqrt(-2.0 * Math.Log(u1));
    double t = 2.0 * Math.PI * u2;
    gauss[i] = (float)(10.0 + 2.0 * r * Math.Cos(t));
    if (i + 1 < gn) gauss[i + 1] = (float)(10.0 + 2.0 * r * Math.Sin(t));
}
Check(Math.Abs(DerivedMetrics.MeanOf(gauss) - 10.0) < 0.05, "gaussian mean ~= 10");
Check(Math.Abs(DerivedMetrics.VarianceOf(gauss) - 4.0) < 0.15, "gaussian variance ~= 4");
float[] sym = { 6f, 8f, 10f, 12f, 14f };
Check(DerivedMetrics.MeanOf(sym) == 10f, "symmetric gaussian-spread mean exact");
Check(Math.Abs(DerivedMetrics.VarianceOf(sym) - 8f) < 1e-6, "symmetric variance = 2 sigma^2");

// ---- 19. Plan 6: projection roundtrips + background + aspect ----
bool roundOk = true;
foreach (var mode in new[] { EarthProjectionMode.Equiangular, EarthProjectionMode.Mercator,
    EarthProjectionMode.Robinson, EarthProjectionMode.Mollweide })
{
    foreach (var (la, lo) in new[] { (0.0, 0.0), (45.0, 90.0), (-30.0, 200.0), (80.0, 315.0) })
    {
        if (!EarthProjection.TryForward(mode, la, lo, out double u, out double v) ||
            !EarthProjection.TryInverse(mode, u, v, 1.0, out double la2, out double lo2))
        { roundOk = false; break; }
        double dlo = Math.Abs(lo2 - lo);
        if (dlo > 180) dlo = 360 - dlo;
        if (Math.Abs(la2 - la) > 1e-4 || dlo > 1e-4) roundOk = false;
    }
}
Check(roundOk, "forward->inverse roundtrip 4 planar modes");
Check(EarthProjection.TryInverse(EarthProjectionMode.Sphere, 0.5, 0.5, 1.0,
    out double slat, out double slon) && Math.Abs(slat) < 1.0 &&
    (Math.Abs(slon) < 1.0 || slon > 359.0), "sphere center looks at lat/lon 0");
Check(!EarthProjection.TryInverse(EarthProjectionMode.Sphere, 0.0, 0.0, 1.0,
    out _, out _), "sphere corner is background");
Check(!EarthProjection.TryInverse(EarthProjectionMode.Mollweide, 0.0, 0.0, 1.0,
    out _, out _), "mollweide corner is background");
Check(EarthProjection.AspectRatio(EarthProjectionMode.Equiangular) == 2.0, "equi aspect 2");
Check(EarthProjection.AspectRatio(EarthProjectionMode.Mollweide) == 2.0, "moll aspect 2");
Check(EarthProjection.AspectRatio(EarthProjectionMode.Sphere) == 1.0, "sphere aspect 1");
double mercAspect = EarthProjection.AspectRatio(EarthProjectionMode.Mercator);
Check(mercAspect > 0.9 && mercAspect < 1.1, $"merc aspect ~1 ({mercAspect:g4})");
double robAspect = EarthProjection.AspectRatio(EarthProjectionMode.Robinson);
Check(robAspect > 1.9 && robAspect < 2.0, $"robinson aspect ~1.97 ({robAspect:g4})");
// GPU-matching rounding: halves go away from zero (GLSL round()).
// (1.0 * 0.5 is exactly 0.5 in binary, so this pins the tie-break exactly.)
Check(EarthProjection.TryGridIndex(1.0, 1.0, 0.0, 0.5, 9,
    0.0, 0.5, 16, out int halfLa, out int halfLo) && halfLa == 1 && halfLo == 1,
    "half-cell rounds away from zero");

// ---- 20. Plan 6: hover probe vs direct reads ----
var mgeom = HoverProbe.FromCoords(ZarrBridgeMock.Latitude, ZarrBridgeMock.Longitude);
Check(mgeom.H == 9 && mgeom.W == 16 && mgeom.LatInvStep < 0, "descending-lat geometry");
var ageom = HoverProbe.FromCoords(new double[] { -80, -40, 0, 40, 80 },
    new double[] { 0, 90, 180, 270 });
Check(ageom.LatInvStep > 0 && ageom.H == 5 && ageom.W == 4, "ascending-lat geometry");
Check(EarthProjection.TryGridIndex(0.0, 157.5, mgeom.LatFirst, mgeom.LatInvStep, mgeom.H,
    mgeom.LonFirst, mgeom.LonInvStep, mgeom.W, out int pla, out int plo)
    && pla == 4 && plo == 7, "grid index of lat0/lon157.5 is (4,7)");
// End to end: probe the precomputed mean grid, compare with cache members.
EarthProjection.TryForward(EarthProjectionMode.Equiangular, 0.0, 157.5,
    out double huv, out double hvv);
Check(HoverProbe.TryProbe(EarthProjectionMode.Equiangular, huv, hvv, 1.0, mgeom,
    meanGrid, out double hlat, out double hlon, out float hval)
    && Math.Abs(hlat) < 1e-9 && Math.Abs(hlon - 157.5) < 1e-9,
    "probe hits lat0/lon157.5");
double hsum = 0;
for (int m = 0; m < 3; m++)
    hsum += app5.Cache.GetValue(fcEns.Id, "temperature", new Dictionary<StandardDim, int>
    {
        [StandardDim.Time] = 2, [StandardDim.Ensemble] = m,
        [StandardDim.PredictionTimedelta] = 1, [StandardDim.Level] = 1,
        [StandardDim.Latitude] = 4, [StandardDim.Longitude] = 7,
    });
Check(Math.Abs(hval - hsum / 3) < 1e-4, "probe value matches member mean");
Check(!HoverProbe.TryProbe(EarthProjectionMode.Mollweide, 0.0, 0.0, 1.0, mgeom,
    meanGrid, out _, out _, out _), "probe outside map is false");
var capGeom = HoverProbe.FromCoords(
    new double[] { -80, -60, -40, -20, 0, 20, 40, 60, 80 }, new double[] { 0, 180 });
Check(HoverProbe.TryProbe(EarthProjectionMode.Equiangular, 0.5, 0.0, 1.0, capGeom,
    new float[18], out _, out _, out float capVal) && float.IsNaN(capVal),
    "polar cap probes true with NaN");

// ---- 21. Plan 6: automatic cell labels (A-8) ----
Check(ChannelOptions.Describe(app5,
    new ChannelSelection("GT", -1, "2m_temperature", DerivedKind.Raw, -1))
    == "GT · 2m_temperature @ NoLevel · raw", "GT label");
Check(ChannelOptions.Describe(app5, detRaw)
    == $"{fcDet.Name} · temperature @ 850 · raw", "deterministic label");
Check(ChannelOptions.Describe(app5, ensMean)
    == $"{fcEns.Name} · temperature @ 1000 · mean", "ensemble mean label");
Check(ChannelOptions.Describe(app5,
    new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Raw, 1))
    == $"{fcEns.Name} · temperature @ 1000 · raw(member 1)", "ensemble member label");

// ---- 22. Plan 6: shared projection (A-7) ----
var appProj = new AppState();
Check(appProj.Projection == EarthProjectionMode.Equiangular, "default projection equiangular");
int projEvents = 0;
appProj.ProjectionChanged += (_, _) => projEvents++;
appProj.SetProjection(EarthProjectionMode.Sphere);
Check(appProj.Projection == EarthProjectionMode.Sphere && projEvents == 1,
    "projection switches with event");
appProj.SetProjection(EarthProjectionMode.Sphere);
Check(projEvents == 1, "same projection raises no event");

// ---- 23. Plan 7: import discrimination (prediction_timedelta + member dim) ----
WeatherDataset dGt, dDet, dEns;
using (var r = new ZarrBridgeMock())
    dGt = new DatasetRegistry().Import(r, root + "/mini_gt.zarr",
        new ImportOptions(TimeConvention.ValidTime));
Check(dGt.Kind == DatasetKind.GroundTruth, "no prediction_timedelta -> GT");
using (var r = new ZarrBridgeMock())
    dDet = new DatasetRegistry().Import(r, root + "/mini_forecast.zarr",
        new ImportOptions(TimeConvention.ValidTime));
Check(dDet.Kind == DatasetKind.DeterministicForecast, "forecast w/o member dim -> deterministic");
using (var r = new ZarrBridgeMock())
    dEns = new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));
Check(dEns.Kind == DatasetKind.EnsembleForecast && dEns.EnsembleDim == "number",
    "forecast + number -> ensemble");
Check(dEns.MemberIds.SequenceEqual(new long[] { 0, 1, 2 }), "ensemble members 0/1/2");
bool needDim = false;
try
{
    using var r = new ZarrBridgeMock();
    new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime));
}
catch (ImportRejectedException e) { needDim = e.Message.Contains("Ensemble member dim required"); }
Check(needDim, "ensemble w/o dim rejected");
bool badDim = false;
try
{
    using var r = new ZarrBridgeMock();
    new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "nope"));
}
catch (ImportRejectedException e) { badDim = e.Message.Contains("not an ensemble candidate"); }
Check(badDim, "unknown ensemble dim rejected");

// ---- 24. Plan 7: GT overlap rule; forecasts duplicate freely ----
var regGt = new DatasetRegistry();
using (var r = new ZarrBridgeMock())
    regGt.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
bool overlap = false;
try
{
    using var r = new ZarrBridgeMock();
    regGt.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
}
catch (ImportRejectedException e) { overlap = e.Message.Contains("overlaps"); }
Check(overlap, "same-range GT rejected");
using (var r = new TimeShiftReader(new ZarrBridgeMock()))
    regGt.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
Check(regGt.GroundTruths.Count() == 2, "non-overlapping GT allowed");
var regFc = new DatasetRegistry();
using (var r = new ZarrBridgeMock())
    regFc.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    regFc.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.ValidTime));
Check(regFc.Datasets.Count == 2, "duplicate forecast allowed");

// ---- 25. Plan 7: ensemble candidates + suggestion ----
ZarrStoreSchema ensSchema;
using (var r = new ZarrBridgeMock()) ensSchema = r.Open(root + "/mini_ensemble.zarr");
Check(DatasetRegistry.FindEnsembleCandidates(ensSchema).Contains("number"),
    "number is a candidate");
ZarrStoreSchema detSchema;
using (var r = new ZarrBridgeMock()) detSchema = r.Open(root + "/mini_forecast.zarr");
Check(DatasetRegistry.FindEnsembleCandidates(detSchema).Count == 0,
    "deterministic has no candidates");
Check(DatasetRegistry.SuggestEnsembleDim(new[] { "foo", "member" }) == "member",
    "suggest prefers member");
Check(DatasetRegistry.SuggestEnsembleDim(new[] { "REALIZATION", "x" }) == "REALIZATION",
    "suggest case-insensitive");
Check(DatasetRegistry.SuggestEnsembleDim(new[] { "zeta", "alpha" }) == "zeta",
    "suggest falls back to first");
Check(DatasetRegistry.SuggestEnsembleDim(Array.Empty<string>()) is null,
    "suggest empty is null");

// ---- 26. Plan 7: load-allowed semantics (any-cover loads, empty warns) ----
var regAny = new DatasetRegistry();
WeatherDataset gAny;
using (var r = new ZarrBridgeMock())
    gAny = regAny.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
var partial = LoadPlanner.Plan(new[] { gAny }, new LoadRequest(-100, 12, 0));
Check(partial.Warning is null, "partial overlap loads w/o warning");
Check(partial.Plans[0].Frames.SequenceEqual(new double[] { 0, 6, 12 }), "partial frames 0/6/12");
var none = LoadPlanner.Plan(new[] { gAny }, new LoadRequest(1000, 2000, 0));
Check(none.Warning is not null && none.Plans[0].Frames.Length == 0,
    "empty range warns with no frames");
Check(LoadPlanner.MaxLeadHours == 720, "lead cap constant 720");
var capA = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30, 0));
var capB = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30, -50));
Check(capA.Plans[0].LeadEndIndexExclusive == 1 &&
    capA.Plans[0].LeadEndIndexExclusive == capB.Plans[0].LeadEndIndexExclusive,
    "negative lead cap clamps to 0 (keeps lead 0)");
var capC = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30, 720));
var capD = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30, 100000));
Check(capC.Plans[0].LeadEndIndexExclusive == capD.Plans[0].LeadEndIndexExclusive,
    "lead cap clamps to 720");

// ---- 27. Plan 7: derived closed forms (CRPS 2/9, ensemble MeanSquaredError) ----
Check(Math.Abs(DerivedMetrics.CRPSValue(new float[] { 9, 10, 11 }, 10f) - 2f / 9f) < 1e-6,
    "CRPS 9/10/11 vs 10 = 2/9");
var selMse = new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.MeanSquaredError, -1);
Check(app5.Derived.TryResolveGrid(app5, selMse, 12.0, 6, out var mseGrid, out _, out _),
    "resolve ensemble MeanSquaredError");
float gTruth = app5.Cache.GetValue(gtDs.Id, "temperature", new Dictionary<StandardDim, int>
{
    [StandardDim.Time] = 2, [StandardDim.Level] = 1,
    [StandardDim.Latitude] = 4, [StandardDim.Longitude] = 7,
});
float mseExpect = meanGrid[4 * 16 + 7] - gTruth;
Check(Math.Abs(mseGrid[4 * 16 + 7] - mseExpect * mseExpect) < 1e-3,
    "MeanSquaredError matches (mean-gt)^2");

// ---- 28. Plan 7: cache store (stats, clear-keeps-others, dir switch, link) ----
Check(new CacheStore().Dir == CacheStore.DefaultDir && CacheStore.DefaultDir == "data/cache",
    "default cache dir data/cache");
string tmpCs = Path.Combine(Path.GetTempPath(), "wvd_cs_" + Guid.NewGuid().ToString("N"));
string tmpCs2 = Path.Combine(Path.GetTempPath(), "wvd_cs2_" + Guid.NewGuid().ToString("N"));
var store = new CacheStore(tmpCs);
Check(store.Ensure() && Directory.Exists(tmpCs), "ensure creates dir");
var st0 = store.Stats();
Check(st0.Files == 0 && st0.Bytes == 0, "fresh dir stats zero");
app5.Derived.CacheDir = tmpCs;
int nSaved = app5.Derived.SaveCache();
Check(nSaved == app5.Derived.Count && nSaved > 0, $"derived files saved ({nSaved})");
var st1 = store.Stats();
Check(st1.Files == nSaved && st1.Bytes > 0, "stats count files and bytes");
File.WriteAllText(Path.Combine(tmpCs, "keep.txt"), "user file");
int nCleared = store.Clear();
Check(nCleared == nSaved, $"clear deletes {nSaved} bin files");
Check(File.Exists(Path.Combine(tmpCs, "keep.txt")) &&
    Directory.GetFiles(tmpCs, "*.bin").Length == 0, "clear keeps non-cache files");
int dirEvents = 0;
store.DirChanged += (_, _) => dirEvents++;
Check(!store.TrySetDir("   "), "blank dir rejected");
Check(store.TrySetDir(tmpCs2) && dirEvents == 1 && store.Dir == tmpCs2,
    "dir switch accepted with event");
var appCache = new AppState();
Check(appCache.Derived.CacheDir is null, "derived cache off until applied");
appCache.CacheStore.TrySetDir(tmpCs2);
Check(appCache.Derived.CacheDir == tmpCs2, "dir change repoints derived cache");
var appCache2 = new AppState();
appCache2.CacheStore.TrySetDir(tmpCs2);
appCache2.ApplyCacheSettings();
Check(Directory.Exists(tmpCs2) && appCache2.Derived.CacheDir == tmpCs2,
    "apply ensures and links derived cache");
Directory.Delete(tmpCs, recursive: true);
Directory.Delete(tmpCs2, recursive: true);

// Native readers require Open on the load reader, and switching stores per plan.
var loadOpenState = new AppState();
foreach (string fixture in new[] { "mini_gt", "mini_forecast", "mini_ensemble" })
{
    using var reader = new ZarrBridgeMock();
    loadOpenState.Registry.Import(reader, root + "/" + fixture + ".zarr",
        new ImportOptions(TimeConvention.InitTime, fixture == "mini_ensemble" ? "number" : null));
}
var openedPaths = new List<string>();
loadOpenState.Load(() => new OpenRequiredReader(openedPaths), new LoadRequest(6, 12, 6));
Check(openedPaths.SequenceEqual(loadOpenState.Registry.Datasets.Select(d => d.Path)),
    "load opens each dataset on its own read session before reading");
Check(loadOpenState.Playback.FrameCount > 0, "strict-reader load builds playback");

var partialState = new AppState();
WeatherDataset partialDataset;
using (var partialReader = new TruncatedReader())
    partialDataset = partialState.Registry.Import(partialReader, root + "/mini_gt.zarr",
        new ImportOptions(TimeConvention.ValidTime));
partialState.Load(() => new TruncatedReader(), new LoadRequest(0, 30, 0));
float partialValue(int time) => partialState.Cache.GetValue(partialDataset.Id, "temperature",
    new Dictionary<StandardDim, int> { [StandardDim.Time] = time });
Check(float.IsFinite(partialValue(0)), "partial variable retains available time values");
Check(float.IsNaN(partialValue(2)) && float.IsNaN(partialValue(5)),
    "partial variable pads uncovered times with NaN");

var surfaceLevels = ChannelOptions.BuildLevelItems(partialState, ChannelSelection.GroundTruthId, "2m_temperature");
var pressureLevels = ChannelOptions.BuildLevelItems(partialState, ChannelSelection.GroundTruthId, "temperature");
Check(surfaceLevels.Count == 1 && surfaceLevels[0].Index == ChannelSelection.NoLevel,
    "surface variable offers NoLevel even beside pressure variables");
Check(pressureLevels.Count == 2 && pressureLevels.All(l => l.Index >= 0),
    "pressure variable offers its actual levels");
Check(ChannelOptions.DefaultSelection(partialState) is { LevelIndex: ChannelSelection.NoLevel } initial &&
    ChannelOptions.Validate(partialState, initial).Ok, "default surface channel is valid");
var cameraState = new AppState();
int cameraEvents = 0;
cameraState.SphereCameraChanged += (_, _) => cameraEvents++;
cameraState.SetSphereCamera(90, 30, 2.5);
EarthProjection.SphereInverse(0, 0, 1, out double orbitLat, out double orbitLon,
    cameraState.SphereYaw, cameraState.SpherePitch, cameraState.SphereDistance);
Check(Math.Abs(orbitLat - 30) < 1e-8 && Math.Abs(orbitLon - 90) < 1e-8,
    "sphere center tracks shared yaw and pitch");
cameraState.SetSphereCamera(-450, 200, 0);
Check(cameraState.SphereYaw == 270 && cameraState.SpherePitch == 85 && cameraState.SphereDistance == 1.25,
    "sphere camera wraps longitude and clamps poles and zoom");
cameraState.ResetSphereCamera();
Check(cameraEvents == 3 && cameraState.SphereYaw == 0 && cameraState.SpherePitch == 0 &&
    cameraState.SphereDistance == EarthProjection.SphereCamDist, "sphere camera reset broadcasts shared state");

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURES");
return failures;

/// <summary>Wraps a reader and reverses every rank>=2 array's axis order.</summary>
sealed class PermutingReader(IZarrReader inner) : IZarrReader
{
    public ZarrStoreSchema Open(string groupPath)
    {
        var schema = inner.Open(groupPath);
        return new ZarrStoreSchema(schema.Path, schema.Arrays.Select(a =>
            a.Shape.Length >= 2
                ? new ZarrArraySchema(a.Name, a.Dtype, Enumerable.Reverse(a.Shape).ToArray(),
                      Enumerable.Reverse(a.DimNames).ToArray())
                : a).ToList(), schema.TimeUnits);
    }

    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
    {
        long[] io = Enumerable.Reverse(origin).ToArray();
        long[] ishape = Enumerable.Reverse(shape).ToArray();
        var tmp = new float[dst.Length];
        inner.ReadF32(varName, io, ishape, tmp);
        TransposeReverse(tmp, ishape, dst);
    }

    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst) =>
        inner.ReadF64(varName, origin, shape, dst);

    public void Dispose() => inner.Dispose();

    // dst[reversed index] = src[index]: axis-reversing transpose.
    static void TransposeReverse(float[] src, long[] innerShape, float[] dst)
    {
        int rank = innerShape.Length;
        var srcStrides = new long[rank];
        long s = 1;
        for (int i = rank - 1; i >= 0; i--) { srcStrides[i] = s; s *= innerShape[i]; }
        var idx = new long[rank];
        for (long n = 0; n < dst.Length; n++)
        {
            long rest = n, srcFlat = 0;
            for (int d = rank - 1; d >= 0; d--)
            {
                idx[d] = rest % innerShape[rank - 1 - d];
                rest /= innerShape[rank - 1 - d];
            }
            for (int d = 0; d < rank; d++) srcFlat += idx[d] * srcStrides[rank - 1 - d];
            dst[n] = src[srcFlat];
        }
    }
}

/// <summary>Wraps a reader and shifts the `time` coordinate by +1000.</summary>
sealed class TimeShiftReader(IZarrReader inner) : IZarrReader
{
    public ZarrStoreSchema Open(string groupPath) => inner.Open(groupPath);

    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst) =>
        inner.ReadF32(varName, origin, shape, dst);

    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst)
    {
        inner.ReadF64(varName, origin, shape, dst);
        if (varName == "time")
            for (int i = 0; i < dst.Length; i++) dst[i] += 1000;
    }

    public void Dispose() => inner.Dispose();
}

sealed class OpenRequiredReader(List<string> openedPaths) : IZarrReader
{
    private readonly ZarrBridgeMock inner = new();
    private bool opened;
    public ZarrStoreSchema Open(string path)
    {
        openedPaths.Add(path);
        opened = true;
        return inner.Open(path);
    }
    public void ReadF32(string name, long[] origin, long[] shape, float[] dst)
    {
        if (!opened) throw new InvalidOperationException("Open required before read.");
        inner.ReadF32(name, origin, shape, dst);
    }
    public void ReadF64(string name, long[] origin, long[] shape, double[] dst)
    {
        if (!opened) throw new InvalidOperationException("Open required before read.");
        inner.ReadF64(name, origin, shape, dst);
    }
    public void Dispose() => inner.Dispose();
}

sealed class TruncatedReader : IZarrReader
{
    private readonly ZarrBridgeMock inner = new();
    public ZarrStoreSchema Open(string path)
    {
        var schema = inner.Open(path);
        return schema with { Arrays = schema.Arrays.Select(a =>
            a.Name == "temperature" ? a with { Shape = new long[] { 2, 2, 9, 16 } } : a).ToArray() };
    }
    public void ReadF32(string name, long[] origin, long[] shape, float[] dst)
    {
        if (name == "temperature" && origin[0] + shape[0] > 2)
            throw new ArgumentOutOfRangeException(nameof(shape));
        inner.ReadF32(name, origin, shape, dst);
    }
    public void ReadF64(string name, long[] origin, long[] shape, double[] dst) => inner.ReadF64(name, origin, shape, dst);
    public void Dispose() => inner.Dispose();
}
