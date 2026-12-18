using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WeatherVisGodot.Core;

// Regression checks. External axis order must not matter (U-2): blocks are
// read into the fixed layout [T, L, M, H, W] with Lat/Lon last and adjacent
// (compute-shader/texture requirement).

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

// Direct read of one grid cell (the reference the loaders are checked against).
static float Direct(WeatherDataset ds, string varName, int t, int lead, int level, int member, int la, int lo)
{
    using var r = new ZarrBridgeMock();
    r.Open(ds.Path);
    var g = SliceReader.Read(ds, varName, r, AxisRange.Single(t), AxisRange.Single(lead), level,
        AxisRange.Single(Math.Max(0, member)), out var sh);
    return g[la * sh.W + lo];
}

// Loads a channel into the app's store (as the coordinator does) and returns
// its grid at one valid time / lead, or null when the frame has no data.
// A-27: 예보는 모드가 정한 데이터만 올라오므로, 그 리드가 올라와 있지 않으면 같은 Start·End를
// 리드 고정(그 리드)으로 다시 올린다.
static float[]? GridOf(AppState app, ChannelSelection sel, double valid, long lead,
    Func<IZarrReader>? factory = null)
{
    factory ??= () => new ZarrBridgeMock();
    var fds = app.Registry.Datasets.FirstOrDefault(d => d.Id == sel.DatasetId);
    if (fds is { IsForecast: true } && app.LastOutcome?.Request is { } last &&
        !(app.Playback.Mode == PlaybackMode.LeadFixed && app.Playback.Timeline.LeadHours == lead))
        app.Load(factory, last with { Mode = PlaybackMode.LeadFixed, LeadHours = lead, Init = null, Focus = double.NaN });
    app.CommitChannels(app.PrepareChannels(new[] { sel }, factory));
    var view = ChannelView.Build(app.Context!, app.Channels, sel, new[] { valid }, lead);
    if (view is null || view.Frames[0] is null) return null;
    return view.Frame(0).ToArray();
}

// ---- 1. GT order independence (t2m + level variable) ----
var reg = new DatasetRegistry();
WeatherDataset gtNormal, gtPermuted;
using (var r = new ZarrBridgeMock())
    gtNormal = reg.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new PermutingReader(new ZarrBridgeMock()))
    gtPermuted = new DatasetRegistry().Import(r, root + "/mini_gt.zarr",
        new ImportOptions(TimeConvention.ValidTime));

var planNormal = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(0, 30)).Plans[0];
var planPermuted = LoadPlanner.Plan(new[] { gtPermuted }, new LoadRequest(0, 30)).Plans[0];

float[] ReadAll(WeatherDataset ds, IZarrReader r, string v, int level, out SliceReader.Shape sh)
{
    r.Open(ds.Path);
    return SliceReader.Read(ds, v, r, new AxisRange(0, ds.InitTimes.Length),
        new AxisRange(0, Math.Max(1, ds.LeadHours.Length)), level,
        new AxisRange(0, Math.Max(1, ds.MemberIds.Length)), out sh);
}
float[] t2N, t2P, tN, tP;
SliceReader.Shape shN, shP;
using (var r = new ZarrBridgeMock())
{
    t2N = ReadAll(gtNormal, r, "2m_temperature", -1, out _);
    tN = ReadAll(gtNormal, r, "temperature", 1, out shN);
}
using (var r = new PermutingReader(new ZarrBridgeMock()))
{
    t2P = ReadAll(gtPermuted, r, "2m_temperature", -1, out _);
    tP = ReadAll(gtPermuted, r, "temperature", 1, out shP);
}
Check(t2N.SequenceEqual(t2P) && tN.SequenceEqual(tP) && t2N.Any(float.IsFinite),
    "GT values identical across axis orders");

// ---- 2. Ensemble order independence (member + lead axes) ----
WeatherDataset ensNormal, ensPermuted;
using (var r = new ZarrBridgeMock())
    ensNormal = new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));
using (var r = new PermutingReader(new ZarrBridgeMock()))
    ensPermuted = new DatasetRegistry().Import(r, root + "/mini_ensemble.zarr",
        new ImportOptions(TimeConvention.ValidTime, "number"));

float[] eN, eP;
using (var r = new ZarrBridgeMock())
    eN = ReadAll(ensNormal, r, "temperature", 0, out _);
using (var r = new PermutingReader(new ZarrBridgeMock()))
    eP = ReadAll(ensPermuted, r, "temperature", 0, out _);
Check(eN.SequenceEqual(eP) && eN.Any(float.IsFinite), "Ensemble values identical across axis orders");

// ---- 3. Canonical internal layout: Lat/Lon last and adjacent ----
Check(shN == shP && shN == new SliceReader.Shape(6, 1, 1, 9, 16),
    $"fixed [T,L,M,H,W] layout for any source order ({shP})");
Check(tN[(2 * 9 + 4) * 16 + 7] == Direct(gtNormal, "temperature", 2, 0, 1, -1, 4, 7),
    "lat/lon last and adjacent (row-major grid)");

// ---- 4. Planner semantics ----
var empty = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(1000, 2000));
Check(empty.Warning is not null, "empty range warns");
var ok = LoadPlanner.Plan(new[] { gtNormal }, new LoadRequest(0, 30));
Check(ok.Warning is null, "covered range no warning");
using (var r = new ZarrBridgeMock())
{
    var fc = new DatasetRegistry().Import(r, root + "/mini_forecast.zarr",
        new ImportOptions(TimeConvention.InitTime));
    // A-27 예보 고정: Start(3시) 직전에 시작한 예보(0시) 하나, 첫 리드(> 0) ~ Duration(12h).
    var fo = LoadPlanner.Plan(new[] { fc }, new LoadRequest(3, 15));
    var fp = fo.Plans[0];
    Check(fo.Mode == PlaybackMode.InitFixed && fo.Init == 0 && fp.TimeStartIndex == 0 && fp.TimeEndIndexExclusive == 1,
        "예보 고정: 예보 하나만(0시 시작)");
    Check(fp.LeadStartIndex == 1 && fp.LeadEndIndexExclusive == 3 && fp.Frames.SequenceEqual(new double[] { 6, 12 }),
        "예보 고정: 리드 0h 제외, +6h·+12h");
    var fo2 = LoadPlanner.Plan(new[] { fc }, new LoadRequest(3, 15, Init: 11.0));
    Check(fo2.Init == 12 && fo2.Frames!.SequenceEqual(new double[] { 18, 24 }), "예보 지정은 가장 가까운 시작 시각으로");
    // A-27 리드 고정: [3, 15]의 각 시각을 6시간 전에 시작한 예보로 — 예보 여러 개, 리드 하나.
    var lo = LoadPlanner.Plan(new[] { fc }, new LoadRequest(3, 15, PlaybackMode.LeadFixed, LeadHours: 6));
    var lp = lo.Plans[0];
    Check(lo.Mode == PlaybackMode.LeadFixed && lo.LeadHours == 6 && lp.TimeStartIndex == 0 && lp.TimeEndIndexExclusive == 2 &&
        lp.LeadStartIndex == 1 && lp.LeadEndIndexExclusive == 2 && lp.Frames.SequenceEqual(new double[] { 6, 12 }),
        "리드 고정: 예보 0시·6시의 +6h");
    var l0 = LoadPlanner.Plan(new[] { fc }, new LoadRequest(3, 15, PlaybackMode.LeadFixed, LeadHours: 0));
    Check(l0.LeadHours == 6, "리드 고정의 리드 0h는 첫 리드로");
}

// ---- 5. Out-of-range reads are NaN (SPEC gray-missing) ----
using (var r = new ZarrBridgeMock())
{
    r.Open(gtNormal.Path);
    var past = SliceReader.Read(gtNormal, "2m_temperature", r, new AxisRange(4, 4), AxisRange.Single(0),
        -1, AxisRange.Single(0), out _);
    Check(float.IsFinite(past[0]) && float.IsNaN(past[2 * 144]) && float.IsNaN(past[3 * 144]),
        "out-of-range reads are NaN");
}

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
var outcome4 = app.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));
Check(outcome4.Warning is null, "plan4 load no warning");
Check(app.FormatCurrentTime() == "1959-01-01 06:00", "current time formats via units");
Check(app.Channels.Count == 0, "Load reads no channel data before a cell selects one (A-13)");
Check(app.Playback.HasForecast && app.Playback.Mode == PlaybackMode.InitFixed,
    "예보 Load 직후 기본 모드는 예보 고정 (A-23)");
Check(app.Playback.ObsTime == 0 && app.Playback.Frames.SequenceEqual(new double[] { 6, 12 }) &&
    app.Playback.CurrentLeadHours == 6, "Start(0)에 시작한 예보 하나, 첫 리드 +6h부터 (A-27)");
PlaybackChange? asked = null;
app.Playback.ReloadRequested += (_, c) => asked = c;
Check(app.Playback.SetMode(PlaybackMode.LeadFixed) && app.Playback.Mode == PlaybackMode.InitFixed &&
    asked is { Mode: PlaybackMode.LeadFixed, LeadHours: 6, Focus: 6 }, "모드 전환은 다시 올리기를 요청(상태는 그대로)");
app.ReloadPlayback(() => new ZarrBridgeMock(), asked!);
Check(app.Playback.Mode == PlaybackMode.LeadFixed && app.Playback.FrameCount == 6 &&
    app.Playback.CurrentTime == 6 && app.Playback.CurrentLeadHours == 6,
    $"리드 고정으로 다시 올림: Load 범위 6개 시각, 현재 위치 유지 (got {app.Playback.FrameCount})");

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
Check(!app.Playback.SetMode(app.Playback.Mode) && subA == 1, "same mode raises no event");

// ---- 10. Plan 4: empty range is safe ----
var appEmpty = new AppState();
using (var r = new ZarrBridgeMock())
    appEmpty.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
var outcomeEmpty = appEmpty.Load(() => new ZarrBridgeMock(), new LoadRequest(1000, 2000));
Check(outcomeEmpty.Warning is not null, "empty range still warns via AppState.Load");
Check(appEmpty.Playback.FrameCount == 0, "empty load has no frames");
Check(appEmpty.FormatCurrentTime() == "—", "empty time shows em-dash");
Check(!appEmpty.Playback.SetFrame(0) && !appEmpty.Playback.StepNext(), "empty navigation is no-op");
appEmpty.Playback.SetPlaying(true);
Check(!appEmpty.Playback.IsPlaying, "cannot play with no frames");
Check(!appEmpty.Playback.HasForecast && !appEmpty.Playback.SetMode(PlaybackMode.InitFixed), "no modes without forecast");

// ---- 11. Plan 4: GT-only load has no lead choice; dataset events fire ----
var appGt = new AppState();
using (var r = new ZarrBridgeMock())
    appGt.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
int dsEvents = 0, loadEvents = 0;
appGt.DatasetsChanged += (_, _) => dsEvents++;
appGt.LoadChanged += (_, _) => loadEvents++;
appGt.NotifyDatasetsChanged();
appGt.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));
Check(dsEvents == 1 && loadEvents == 1, "dataset/load events fire once");
Check(!appGt.Playback.HasForecast && double.IsNaN(appGt.Playback.ObsTime), "GT-only load has no init bar");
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
app5.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));

var dsItems = ChannelOptions.BuildDatasetItems(app5);
Check(dsItems.Count == 3 && dsItems[0].Id == "GT", "dataset items GT + 2 forecasts");
var fcDet = app5.Registry.Datasets.First(d => d.Kind == DatasetKind.DeterministicForecast);
var fcEns = app5.Registry.Datasets.First(d => d.Kind == DatasetKind.EnsembleForecast);
var detDerived = ChannelOptions.BuildDerivedItems(app5, fcDet.Id);
Check(detDerived.Select(d => d.Label).SequenceEqual(new[] { "raw", "squared_error" }),
    "deterministic offers raw + squared_error");
var ensDerived = ChannelOptions.BuildDerivedItems(app5, fcEns.Id);
Check(ensDerived.Select(d => d.Label).SequenceEqual(
        new[] { "raw", "squared_error", "mean", "variance", "crps" }),
    "ensemble derived lists kinds once, without members (A-22)");
Check(ChannelOptions.BuildMemberItems(app5, fcEns.Id).Count == 3, "ensemble member list separate");
Check(ChannelOptions.BuildMemberItems(app5, fcDet.Id).Count == 0 &&
    ChannelOptions.BuildMemberItems(app5, "GT").Count == 0, "no members for det/GT");
Check(ChannelOptions.RequiresMember(app5, fcEns.Id, DerivedKind.Raw) &&
    ChannelOptions.RequiresMember(app5, fcEns.Id, DerivedKind.SquaredError) &&
    !ChannelOptions.RequiresMember(app5, fcEns.Id, DerivedKind.CRPS) &&
    !ChannelOptions.RequiresMember(app5, fcDet.Id, DerivedKind.Raw),
    "member required only for ensemble raw/squared_error");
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
Check(app5.CellSelections.Count == 1 && app5.CellSelections[0] is null && app5.SelectedCell == 0,
    "load leaves the cell empty until the user picks (A-17)");

// Draft: partial picks never produce a selection; single-option fields fill.
var draft = ChannelDraft.Empty.WithDataset(app5, fcEns.Id);
Check(draft.Build(app5) is null && draft.VarName is null, "dataset alone is incomplete");
draft = draft.WithVar(app5, "temperature");
Check(draft.LevelIndex is null && draft.Build(app5) is null, "leveled var waits for a level");
draft = draft.WithLevel(app5, 1).WithDerived(app5, DerivedKind.Raw);
Check(draft.NeedsMember(app5) && draft.Build(app5) is null, "ensemble raw waits for a member");
draft = draft.WithMember(app5, 2);
Check(draft.Build(app5) == new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Raw, 2),
    "complete ensemble raw draft builds");
var aggDraft = draft.WithDerived(app5, DerivedKind.CRPS);
Check(aggDraft.MemberIndex is null &&
    aggDraft.Build(app5) == new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.CRPS, -1),
    "aggregate drops the member");
var gtDraft = ChannelDraft.Empty.WithDataset(app5, "GT").WithVar(app5, "2m_temperature");
Check(gtDraft.LevelIndex == ChannelSelection.NoLevel && gtDraft.Derived == DerivedKind.Raw &&
    gtDraft.Build(app5) is not null, "GT surface var fills NoLevel and raw (only options)");
var carried = draft.WithDataset(app5, fcDet.Id);
Check(carried.VarName == "temperature" && carried.Derived == DerivedKind.Raw &&
    carried.MemberIndex is null && carried.Build(app5) is not null,
    "switching dataset keeps still-valid picks and drops the member");
Check(cellEvents == 0, "no cell event without a user pick");
var ensMean = new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, -1);
var detRaw = new ChannelSelection(fcDet.Id, 0, "temperature", DerivedKind.Raw, -1);
app5.SetSplit(2, 2);
Check(app5.CellCount == 4 && app5.CellSelections.Count == 4 && splitEvents == 1 &&
    app5.CellSelections.All(c => c is null), "2x2 split yields 4 empty cells");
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

// ---- 14. Plan 16: on-demand channel data vs direct reads (A-13) ----
var selMean = new ChannelSelection(fcEns.Id, 1, "temperature", DerivedKind.Mean, -1);
var meanGrid = GridOf(app5, selMean, 12.0, 6);
Check(meanGrid is { Length: 144 }, "ensemble mean grid 9x16");
bool meanOk = meanGrid is not null;
for (int la = 0; la < 9 && meanOk; la += 4)
    for (int lo = 0; lo < 16 && meanOk; lo += 5)
    {
        double sum = 0;
        for (int m = 0; m < 3; m++) sum += Direct(fcEns, "temperature", 2, 1, 1, m, la, lo);
        if (Math.Abs(meanGrid![la * 16 + lo] - sum / 3) > 1e-4) meanOk = false;
    }
Check(meanOk, "mean matches direct member reads");
Check(!app5.Channels.Keys.Any(k => k.DatasetId == fcEns.Id && k.Kind == DerivedKind.Raw),
    "mean keeps only its result, no member data (A-13)");
var selSq = new ChannelSelection(fcDet.Id, 0, "temperature", DerivedKind.SquaredError, -1);
var sqGrid = GridOf(app5, selSq, 12.0, 6);
float fDet = Direct(fcDet, "temperature", 2, 1, 0, -1, 3, 7);
var gtDs = app5.Registry.GroundTruths.First();
float fGt = Direct(gtDs, "temperature", 2, 0, 0, -1, 3, 7);
Check(sqGrid is not null && Math.Abs(sqGrid[3 * 16 + 7] - (fDet - fGt) * (fDet - fGt)) < 1e-4,
    "squared_error matches (fc-gt)^2");
Check(app5.Channels.Contains(new SliceKey(fcDet.Id, "temperature", 0, DerivedKind.Raw, -1)),
    "squared_error keeps its raw input as a shareable LRU block");
Check(GridOf(app5, selMean, 1000.0, 6) is null, "uncovered valid time has no data");

// ---- 15. GT single-item resolve ----
var selGtRaw = new ChannelSelection("GT", -1, "2m_temperature", DerivedKind.Raw, -1);
var gtGrid = GridOf(app5, selGtRaw, 18.0, 0);
Check(gtGrid is not null && Math.Abs(gtGrid[1 * 16 + 2] - Direct(gtDs, "2m_temperature", 3, 0, -1, -1, 1, 2)) < 1e-6,
    "GT grid matches direct read");
var selGtT = new ChannelSelection("GT", 0, "temperature", DerivedKind.Raw, -1);
Check(GridOf(app5, selGtT, 18.0, 0) is not null, "resolve GT leveled variable");

// ---- 16. InitTime convention resolve ----
var appInit = new AppState();
using (var r = new ZarrBridgeMock())
    appInit.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    appInit.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
appInit.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));
var fcInit = appInit.Registry.Datasets.First(d => d.IsForecast);
var selInit = new ChannelSelection(fcInit.Id, 0, "temperature", DerivedKind.Raw, -1);
var initGrid = GridOf(appInit, selInit, 18.0, 6);
Check(initGrid is not null && Math.Abs(initGrid[4 * 16 + 9] - Direct(fcInit, "temperature", 2, 1, 0, -1, 4, 9)) < 1e-6,
    "init-time raw resolves init = valid - lead");

// ---- 17. Plan 16: sharing, member-only reads, LRU (A-13, A-14) ----
var shared = new AppState();
using (var r = new ZarrBridgeMock())
    shared.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    shared.Registry.Import(r, root + "/mini_ensemble.zarr", new ImportOptions(TimeConvention.ValidTime, "number"));
shared.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));
var shEns = shared.Registry.Datasets.First(d => d.Kind == DatasetKind.EnsembleForecast);
var reads = new List<(string Var, long[] Origin, long[] Shape)>();
Func<IZarrReader> recording = () => new RecordingReader(new ZarrBridgeMock(), reads);
shared.SetSplit(1, 2);
var sharedT = new ChannelSelection("GT", 0, "temperature", DerivedKind.Raw, -1);
shared.TrySetCellSelection(0, sharedT);
shared.TrySetCellSelection(1, sharedT);
shared.EnsureChannels(recording);
Check(reads.Count == 1 && shared.Channels.Count == 1, $"two cells, same channel: one read, one block ({reads.Count})");
reads.Clear();
var member2 = new ChannelSelection(shEns.Id, 0, "temperature", DerivedKind.Raw, 2);
shared.TrySetCellSelection(1, member2);
shared.EnsureChannels(recording);
int memberAxis = Array.FindIndex(shEns.Variables.First(v => v.Name == "temperature").DimNames,
    d => d == shEns.EnsembleDim);
Check(reads.Count == 1 && reads[0].Shape[memberAxis] == 1 && reads[0].Origin[memberAxis] == 2,
    "ensemble raw reads only the selected member");
var memberSlice = shared.Channels.TryGet(new SliceKey(shEns.Id, "temperature", 0, DerivedKind.Raw, 2));
Check(memberSlice is not null && memberSlice.Data.Length == memberSlice.T * memberSlice.L * 144,
    "member block holds one member");
reads.Clear();
var crpsSel = new ChannelSelection(shEns.Id, 0, "temperature", DerivedKind.CRPS, -1);
shared.TrySetCellSelection(1, crpsSel);
shared.EnsureChannels(recording);
Check(reads.Any(rd => rd.Shape[memberAxis] == 3), "crps reads all members while computing");
Check(shared.Channels.Keys.Count(k => k.DatasetId == shEns.Id) == 2 &&
    shared.Channels.Contains(new SliceKey(shEns.Id, "temperature", 0, DerivedKind.CRPS, -1)),
    "crps keeps only its result (plus the earlier member block)");
var crpsView = ChannelView.Build(shared.Context!, shared.Channels, crpsSel, new[] { 12.0 }, 6);
var crpsMembers = Enumerable.Range(0, 3).Select(m => Direct(shEns, "temperature", 2, 1, 0, m, 4, 7)).ToArray();
float crpsExpect = DerivedMetrics.CRPSValue(crpsMembers, Direct(gtDs, "temperature", 2, 0, 0, -1, 4, 7));
Check(crpsView is not null && Math.Abs(crpsView.Frame(0)[4 * 16 + 7] - crpsExpect) < 1e-4,
    "crps matches direct computation");
// LRU: unpinned blocks go first; blocks a cell shows are never evicted.
var shGt = shared.Registry.GroundTruths.First();
Check(shared.Channels.IsPinned(new SliceKey(shGt.Id, "temperature", 0, DerivedKind.Raw, -1)) &&
    shared.Channels.IsPinned(new SliceKey(shEns.Id, "temperature", 0, DerivedKind.CRPS, -1)),
    "shown blocks are pinned");
var memberKey = new SliceKey(shEns.Id, "temperature", 0, DerivedKind.Raw, 2);
Check(!shared.Channels.IsPinned(memberKey), "no longer shown block is unpinned");
shared.Channels.BudgetBytes = 1;
Check(!shared.Channels.Contains(memberKey) && shared.Channels.Count == 2 &&
    shared.SelectionsMissingData().Count == 0, "eviction drops only unpinned blocks");
shared.Channels.BudgetBytes = long.MaxValue;
int genBefore = shared.DataGeneration;
shared.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 12));
Check(shared.DataGeneration == genBefore + 1 && shared.SelectionsMissingData().Count == 0,
    "Load re-reads shown channels for the new range");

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
// End to end: probe the mean grid, compare with direct member reads.
EarthProjection.TryForward(EarthProjectionMode.Equiangular, 0.0, 157.5,
    out double huv, out double hvv);
Check(HoverProbe.TryProbe(EarthProjectionMode.Equiangular, huv, hvv, 1.0, mgeom,
    meanGrid, out double hlat, out double hlon, out float hval)
    && Math.Abs(hlat) < 1e-9 && Math.Abs(hlon - 157.5) < 1e-9,
    "probe hits lat0/lon157.5");
double hsum = 0;
for (int m = 0; m < 3; m++) hsum += Direct(fcEns, "temperature", 2, 1, 1, m, 4, 7);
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
var partial = LoadPlanner.Plan(new[] { gAny }, new LoadRequest(-100, 12));
Check(partial.Warning is null, "partial overlap loads w/o warning");
Check(partial.Plans[0].Frames.SequenceEqual(new double[] { 0, 6, 12 }), "partial frames 0/6/12");
var none = LoadPlanner.Plan(new[] { gAny }, new LoadRequest(1000, 2000));
Check(none.Warning is not null && none.Plans[0].Frames.Length == 0,
    "empty range warns with no frames");
Check(LoadPlanner.MaxLeadHours == 720, "리드 상한 720h (SPEC)");
var capA = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30));
Check(capA.Plans[0].LeadStartIndex == 1 && capA.Plans[0].LeadEndIndexExclusive == 3 && capA.Init == 0,
    "Valid-time 예보도 예보 고정은 리드 0h 제외");
var capD = LoadPlanner.Plan(new[] { fcDet }, new LoadRequest(0, 30, PlaybackMode.LeadFixed, LeadHours: 100000));
Check(capD.LeadHours == 720 && capD.Warning is not null, "리드 고정 리드는 720h로 자르고, 없는 리드면 경고");

// ---- 27. Plan 7: derived closed forms (CRPS 2/9) ----
Check(Math.Abs(DerivedMetrics.CRPSValue(new float[] { 9, 10, 11 }, 10f) - 2f / 9f) < 1e-6,
    "CRPS 9/10/11 vs 10 = 2/9");
var crpsRng = new Random(7);
bool sortedSame = true;
for (int trial = 0; trial < 200 && sortedSame; trial++)
{
    var mem = Enumerable.Range(0, 1 + crpsRng.Next(50)).Select(_ => (float)crpsRng.NextDouble() * 10).ToArray();
    float y = (float)crpsRng.NextDouble() * 10;
    double t1 = mem.Average(x => Math.Abs(x - y));
    double t2 = mem.Sum(a => mem.Sum(b => Math.Abs(a - b))) / (2.0 * mem.Length * mem.Length);
    if (Math.Abs(DerivedMetrics.CRPSValue(mem, y) - (t1 - t2)) > 1e-4) sortedSame = false;
}
Check(sortedSame, "O(M log M) CRPS equals the pairwise definition");

// ---- 28. Plan 7: cache store (stats, clear-keeps-others, dir switch, link) ----
Check(new CacheStore().Dir == CacheStore.DefaultDir && CacheStore.DefaultDir == "data/cache",
    "default cache dir data/cache");
string tmpCs = Path.Combine(Path.GetTempPath(), "wvd_cs_" + Guid.NewGuid().ToString("N"));
string tmpCs2 = Path.Combine(Path.GetTempPath(), "wvd_cs2_" + Guid.NewGuid().ToString("N"));
var store = new CacheStore(tmpCs);
Check(store.Ensure() && Directory.Exists(tmpCs), "ensure creates dir");
var st0 = store.Stats();
Check(st0.Files == 0 && st0.Bytes == 0, "fresh dir stats zero");
int nSaved = 3;
for (int i = 0; i < nSaved; i++) File.WriteAllBytes(Path.Combine(tmpCs, $"c{i}.bin"), new byte[16]);
var st1 = store.Stats();
Check(st1.Files == nSaved && st1.Bytes == 48, "stats count files and bytes");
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
var appCache2 = new AppState();
appCache2.CacheStore.TrySetDir(tmpCs2);
appCache2.ApplyCacheSettings();
Check(Directory.Exists(tmpCs2), "apply ensures the cache dir");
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
loadOpenState.Load(() => new OpenRequiredReader(openedPaths), new LoadRequest(6, 12));
Check(openedPaths.Count == 0 && loadOpenState.Playback.FrameCount > 0, "load plans without reading");
var openDs = loadOpenState.Registry.Datasets.Where(d => d.IsForecast).ToList();
loadOpenState.SetSplit(1, openDs.Count);
for (int i = 0; i < openDs.Count; i++)
    loadOpenState.TrySetCellSelection(i, new ChannelSelection(openDs[i].Id, 0, "temperature", DerivedKind.Raw,
        openDs[i].Kind == DatasetKind.EnsembleForecast ? 0 : -1));
loadOpenState.EnsureChannels(() => new OpenRequiredReader(openedPaths));
Check(openedPaths.SequenceEqual(openDs.Select(d => d.Path)),
    "channel load opens each dataset on its own read session before reading");

var partialState = new AppState();
WeatherDataset partialDataset;
using (var partialReader = new TruncatedReader())
    partialDataset = partialState.Registry.Import(partialReader, root + "/mini_gt.zarr",
        new ImportOptions(TimeConvention.ValidTime));
partialState.Load(() => new TruncatedReader(), new LoadRequest(0, 30));
float[]? partialAt(double valid) => GridOf(partialState,
    new ChannelSelection("GT", 0, "temperature", DerivedKind.Raw, -1), valid, 0, () => new TruncatedReader());
Check(partialAt(0) is { } p0 && float.IsFinite(p0[0]), "partial variable retains available time values");
Check(partialAt(12) is { } p2 && float.IsNaN(p2[0]) && partialAt(30) is { } p5 && float.IsNaN(p5[0]),
    "partial variable pads uncovered times with NaN");

var surfaceLevels = ChannelOptions.BuildLevelItems(partialState, ChannelSelection.GroundTruthId, "2m_temperature");
var pressureLevels = ChannelOptions.BuildLevelItems(partialState, ChannelSelection.GroundTruthId, "temperature");
Check(surfaceLevels.Count == 1 && surfaceLevels[0].Index == ChannelSelection.NoLevel,
    "surface variable offers NoLevel even beside pressure variables");
Check(pressureLevels.Count == 2 && pressureLevels.All(l => l.Index >= 0),
    "pressure variable offers its actual levels");
Check(partialState.CellSelections.All(c => c is null), "partial load picks no channel");
Check(app5.TrySetCellSelection(0, null) && app5.CellSelections[0] is null, "cell can be cleared");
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

// ---- 29. Plan 14: time convention detection (A-16) + dim aliases ----
static ZarrStoreSchema ConvSchema(string timeName, Dictionary<string, string>? timeAttrs = null,
    bool validCoord = false)
{
    var arrays = new List<ZarrArraySchema>
    {
        new(timeName, "int64", new long[] { 2 }, new[] { timeName }, timeAttrs),
        new("prediction_timedelta", "int64", new long[] { 3 }, new[] { "prediction_timedelta" }),
        new("latitude", "float64", new long[] { 4 }, new[] { "latitude" }),
        new("longitude", "float64", new long[] { 8 }, new[] { "longitude" }),
        new("t2m", "float32", new long[] { 2, 3, 4, 8 },
            new[] { timeName, "prediction_timedelta", "latitude", "longitude" }),
    };
    if (validCoord)
        arrays.Add(new("valid_time", "int64", new long[] { 2, 3 },
            new[] { timeName, "prediction_timedelta" }));
    return new ZarrStoreSchema("x", arrays);
}
var g1 = ConventionDetector.Detect(ConvSchema("init_time"));
Check(g1.Convention == TimeConvention.InitTime && g1.Confident, "init_time axis → Init");
var g1b = ConventionDetector.Detect(ConvSchema("forecast_reference_time"));
Check(g1b.Convention == TimeConvention.InitTime && g1b.Confident, "forecast_reference_time axis → Init");
var g2 = ConventionDetector.Detect(ConvSchema("valid_time"));
Check(g2.Convention == TimeConvention.ValidTime && g2.Confident, "valid_time axis → Valid");
var g3 = ConventionDetector.Detect(ConvSchema("time",
    new() { ["standard_name"] = "forecast_reference_time" }));
Check(g3.Convention == TimeConvention.InitTime && g3.Confident, "CF standard_name → Init");
var g4 = ConventionDetector.Detect(ConvSchema("time", validCoord: true));
Check(g4.Convention == TimeConvention.InitTime && g4.Confident, "2-D valid_time coord → Init");
var g5 = ConventionDetector.Detect(ConvSchema("time", new() { ["long_name"] = "valid time" }));
Check(g5.Convention == TimeConvention.ValidTime && g5.Confident, "long_name valid → Valid");
var g5b = ConventionDetector.Detect(ConvSchema("time", new() { ["long_name"] = "initialization time" }));
Check(g5b.Convention == TimeConvention.InitTime && g5b.Confident, "long_name init → Init");
// Same attrs as the real NeuralGCM WB2 store: units + calendar only.
var g6 = ConventionDetector.Detect(ConvSchema("time",
    new() { ["units"] = "hours since 2019-12-15", ["calendar"] = "proleptic_gregorian" }));
Check(g6.Convention == TimeConvention.InitTime && !g6.Confident, "no clue → Init, estimated");
using (var r = new ZarrBridgeMock())
{
    var fx = ConventionDetector.Detect(r.Open(root + "/mini_forecast.zarr"));
    Check(fx.Convention == TimeConvention.ValidTime && fx.Confident, "fixture forecast → Valid (long_name)");
}

Check(DimNames.Normalize("forecast_reference_time") == StandardDim.Time,
    "forecast_reference_time is the time (init) axis, not the lead axis");
Check(DimNames.Normalize("forecast_period") == StandardDim.PredictionTimedelta,
    "forecast_period is the lead axis");
var vcSchema = ConvSchema("time", validCoord: true);
Check(!DatasetRegistry.IsDataVariable(vcSchema.Arrays.Single(a => a.Name == "valid_time")) &&
    DatasetRegistry.IsDataVariable(vcSchema.Arrays.Single(a => a.Name == "t2m")),
    "2-D valid_time coordinate is not a data variable");
Check(DimNames.FindCoord(ConvSchema("init_time"), StandardDim.Time)?.Name == "init_time",
    "time coordinate found by role");

var renamed = new DatasetRegistry();
WeatherDataset initDs;
using (var r = new RenamingReader(new ZarrBridgeMock(), "time", "forecast_reference_time"))
    initDs = renamed.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
Check(initDs.Kind == DatasetKind.DeterministicForecast &&
    initDs.InitTimes.SequenceEqual(new double[] { 0, 6, 12, 18, 24, 30 }) &&
    initDs.ValidTimes.Max() == 42 && initDs.TimeUnit == "hours since 1959-01-01",
    "store with forecast_reference_time axis imports by role");

// ---- 30. Plan 15: off-thread load/import, cancel keeps state (A-15) ----
var bg = new AppState();
using (var r = new ZarrBridgeMock())
    bg.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
using (var r = new ZarrBridgeMock())
    bg.Registry.Import(r, root + "/mini_ensemble.zarr", new ImportOptions(TimeConvention.ValidTime, "number"));
bg.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 12));
var bgEns = bg.Registry.Datasets.First(d => d.IsForecast);
bg.TrySetCellSelection(0, new ChannelSelection(bgEns.Id, 0, "temperature", DerivedKind.Mean, -1));
bg.EnsureChannels(() => new ZarrBridgeMock());
var outcomeBefore = bg.LastOutcome;
int generationBefore = bg.DataGeneration;
int blocksBefore = bg.Channels.Count;
int framesBefore = bg.Playback.FrameCount;
int bgLoadEvents = 0;
bg.LoadChanged += (_, _) => bgLoadEvents++;
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    bool threwCancel = false;
    try { bg.PrepareLoad(() => new ZarrBridgeMock(), new LoadRequest(0, 30), cancelled.Token); }
    catch (OperationCanceledException) { threwCancel = true; }
    Check(threwCancel, "cancelled load throws OperationCanceledException");
}
Check(bg.LastOutcome == outcomeBefore && bg.DataGeneration == generationBefore &&
    bg.Channels.Count == blocksBefore && bg.Playback.FrameCount == framesBefore && bgLoadEvents == 0,
    "cancelled load leaves data and timeline untouched");
var reports = new List<JobProgress>();
var syncProgress = new SyncProgress(reports.Add);
var prepared = Task.Run(() => bg.PrepareLoad(() => new ZarrBridgeMock(),
    new LoadRequest(0, 30), CancellationToken.None, syncProgress)).Result;
Check(bg.LastOutcome == outcomeBefore && bg.Channels.Count == blocksBefore && bgLoadEvents == 0,
    "worker-thread prepare does not touch live state");
bg.CommitLoad(prepared);
Check(bg.LastOutcome == prepared.Outcome && bg.Playback.FrameCount == prepared.Outcome.Frames!.Count &&
    bg.Playback.FrameCount > 0 && bgLoadEvents == 1 &&
    bg.SelectionsMissingData().Count == 0, "commit swaps in the prepared load and raises one LoadChanged");
Check(reports.Count >= 2 && reports.All(r => !r.IsIndeterminate && r.Fraction is >= 0 and <= 1),
    "load reports step progress for the shown channel");
var chanReports = new List<JobProgress>();
bg.TrySetCellSelection(0, new ChannelSelection(bgEns.Id, 0, "temperature", DerivedKind.Variance, -1));
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    bool threwChan = false;
    try { bg.PrepareChannels(bg.SelectionsMissingData(), () => new ZarrBridgeMock(), cancelled.Token); }
    catch (OperationCanceledException) { threwChan = true; }
    Check(threwChan && bg.SelectionsMissingData().Count == 1, "cancelled channel load adds nothing");
}

var buildReg = new DatasetRegistry();
WeatherDataset built;
using (var r = new ZarrBridgeMock())
    built = buildReg.Build(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
Check(buildReg.Datasets.Count == 0, "Build reads without registering");
buildReg.Add(built);
bool addRejected = false;
WeatherDataset built2;
using (var r = new ZarrBridgeMock())
    built2 = new DatasetRegistry().Build(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
try { buildReg.Add(built2); } catch (ImportRejectedException) { addRejected = true; }
Check(addRejected && buildReg.Datasets.Count == 1, "Add re-checks the GT overlap rule");

// ---- 31. Plan 17: derived compute backend + disk cache (A-21) ----
{
    var rnd = new Random(3);
    int G = 3, M = 5, H = 7, W = 9, grid = H * W;
    var input = Enumerable.Range(0, G * M * grid).Select(_ => (float)(rnd.NextDouble() * 20 + 270)).ToArray();
    var truth = Enumerable.Range(0, G * grid).Select(_ => (float)(rnd.NextDouble() * 20 + 270)).ToArray();
    input[5] = float.NaN;          // grid 0, member 0, cell 5
    truth[grid + 2] = float.NaN;   // grid 1, cell 2
    bool cpuOk = true;
    foreach (var kind in new[] { DerivedKind.Mean, DerivedKind.Variance, DerivedKind.CRPS })
    {
        var outp = new float[G * grid];
        CpuDerivedCompute.Instance.Reduce(kind, G, M, H, W, input, truth, outp);
        for (int g = 0; g < G && cpuOk; g++)
            for (int c = 0; c < grid && cpuOk; c++)
            {
                var mem = Enumerable.Range(0, M).Select(k => input[(g * M + k) * grid + c]).ToArray();
                float expect = kind switch
                {
                    DerivedKind.Mean => DerivedMetrics.MeanOf(mem),
                    DerivedKind.Variance => DerivedMetrics.VarianceOf(mem),
                    _ => DerivedMetrics.CRPSValue(mem, truth[g * grid + c]),
                };
                if (!(float.IsNaN(expect) ? float.IsNaN(outp[g * grid + c]) : outp[g * grid + c] == expect))
                    cpuOk = false;
            }
    }
    Check(cpuOk, "CPU compute backend equals per-cell DerivedMetrics (NaN propagates)");
    bool badThrows = false;
    try { CpuDerivedCompute.Instance.Reduce(DerivedKind.CRPS, G, M, H, W, input, null, new float[G * grid]); }
    catch (ArgumentException) { badThrows = true; }
    Check(badThrows, "crps without truth is rejected");
}

string diskDir = Path.Combine(Path.GetTempPath(), "wvd_disk_" + Guid.NewGuid().ToString("N"));
AppState DiskApp(CountingCompute compute)
{
    var a = new AppState();
    using (var r = new ZarrBridgeMock())
        a.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
    using (var r = new ZarrBridgeMock())
        a.Registry.Import(r, root + "/mini_ensemble.zarr", new ImportOptions(TimeConvention.ValidTime, "number"));
    a.CacheStore.TrySetDir(diskDir);
    a.ApplyCacheSettings();
    a.Compute = compute;
    a.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 30));
    return a;
}
var cc1 = new CountingCompute();
var disk1 = DiskApp(cc1);
var diskEns = disk1.Registry.Datasets.First(d => d.IsForecast);
var diskCrps = new ChannelSelection(diskEns.Id, 0, "temperature", DerivedKind.CRPS, -1);
var diskGrid1 = GridOf(disk1, diskCrps, 12.0, 6);
Check(cc1.Calls > 0 && disk1.CacheStore.Stats().Files == 1, $"first crps computes and writes one file ({cc1.Calls} calls)");
var cc2 = new CountingCompute();
var disk2 = DiskApp(cc2);
var diskReads = new List<(string Var, long[] Origin, long[] Shape)>();
var diskGrid2 = GridOf(disk2, new ChannelSelection(disk2.Registry.Datasets.First(d => d.IsForecast).Id,
    0, "temperature", DerivedKind.CRPS, -1), 12.0, 6, () => new RecordingReader(new ZarrBridgeMock(), diskReads));
Check(cc2.Calls == 0 && diskReads.Count == 0 && diskGrid1 is not null && diskGrid2 is not null &&
    diskGrid1.SequenceEqual(diskGrid2), "cache hit: zero computations, zero reads, same values");
disk2.Load(() => new ZarrBridgeMock(), new LoadRequest(0, 12));
GridOf(disk2, new ChannelSelection(disk2.Registry.Datasets.First(d => d.IsForecast).Id,
    0, "temperature", DerivedKind.CRPS, -1), 12.0, 6);
Check(cc2.Calls > 0 && disk2.CacheStore.Stats().Files == 2, "different Load range is a different cache entry");
Check(new AppState().Context is null && !new AppState().DiskCacheEnabled, "disk cache off until applied");
Directory.Delete(diskDir, recursive: true);

// ---- 32. 시간 기준 시점(epoch)·리드 단위 정규화 ----
Check(TimeUtils.TryToCanonicalHours(new double[] { 408 }, "hours since 2019-12-15", out var neural) &&
    neural[0] == 534720, "NeuralGCM 408h since 2019-12-15 == ERA5 534720h since 1959-01-01");
Check(TimeUtils.TryToCanonicalHours(new double[] { 1.5 }, "days since 1959-01-01 00:00:00", out var days) &&
    days[0] == 36, "days 단위도 시간으로 변환");
Check(!TimeUtils.TryToCanonicalHours(new double[] { 5 }, "", out var rawT) && rawT[0] == 5,
    "units가 없으면 원래 값 유지");
Check(Math.Abs(TimeUtils.LeadHoursPerUnit("nanoseconds") * 6 * 3.6e12 - 6) < 1e-9 &&
    TimeUtils.LeadHoursPerUnit(null) == 1, "리드 단위 변환(ns, 기본 hours)");
{
    var epochApp = new AppState();
    using (var r = new ZarrBridgeMock())
        epochApp.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
    WeatherDataset shifted, plain;
    using (var r = new EpochShiftReader(new ZarrBridgeMock()))
        shifted = epochApp.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
    using (var r = new ZarrBridgeMock())
        plain = new DatasetRegistry().Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
    Check(shifted.InitTimes.SequenceEqual(plain.InitTimes) && shifted.ValidTimes.SequenceEqual(plain.ValidTimes) &&
        shifted.TimeUnit == TimeUtils.CanonicalUnits, "다른 epoch로 저장된 같은 시각이 같은 값으로 들어온다");
    Check(shifted.LeadHours.SequenceEqual(plain.LeadHours), "ns 리드가 시간 단위로 들어온다");
    epochApp.Load(() => new EpochShiftReader(new ZarrBridgeMock()), new LoadRequest(0, 30));
    var gtOnly = epochApp.Registry.GroundTruths.First();
    Check(epochApp.Playback.ObsTime == 0 && epochApp.Playback.Frames.SequenceEqual(new double[] { 6, 12 }),
        $"epoch가 달라도 같은 예보(0시)를 +6h·+12h로 고른다 ({string.Join(",", epochApp.Playback.Frames)})");
    var sq = GridOf(epochApp, new ChannelSelection(shifted.Id, 0, "temperature", DerivedKind.SquaredError, -1),
        12.0, 6, () => new EpochShiftReader(new ZarrBridgeMock()));
    Check(sq is not null && float.IsFinite(sq[3 * 16 + 7]), "epoch가 달라도 squared_error가 GT를 찾는다");
}

// ---- 33. 재생 모드별 Load (A-27): 예보 고정 = 예보 하나, 리드 고정 = 예보 여러 개의 한 리드 ----
{
    var m = new AppState();
    using (var r = new ZarrBridgeMock())
        m.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
    using (var r = new ZarrBridgeMock())
        m.Registry.Import(r, root + "/mini_forecast.zarr", new ImportOptions(TimeConvention.InitTime));
    var fcM = m.Registry.Datasets.First(d => d.IsForecast);
    PlaybackChange? ask = null;
    m.Playback.ReloadRequested += (_, c) => ask = c;
    // Start 3시, Duration 12h: 3시 직전(0시)에 시작한 예보 하나를 +6h·+12h로.
    var mOutcome = m.Load(() => new ZarrBridgeMock(), new LoadRequest(3, 15));
    var p = m.Playback;
    var gtPlan = mOutcome.Plans.First(pl => !pl.Dataset.IsForecast);
    var fcPlan = mOutcome.Plans.First(pl => pl.Dataset.IsForecast);
    Check(p.Mode == PlaybackMode.InitFixed && p.ObsTime == 0 && p.Frames.SequenceEqual(new double[] { 6, 12 }) &&
        p.CurrentTime == 6 && p.CurrentLeadHours == 6, "예보 고정: 0시 예보 하나, 첫 리드 +6h부터 Duration까지");
    Check(fcPlan.TimeEndIndexExclusive - fcPlan.TimeStartIndex == 1 && fcPlan.LeadStartIndex == 1 &&
        gtPlan.TimeStartIndex == 0 && gtPlan.TimeEndIndexExclusive == 3, "예보 하나만, 리드 0h 제외, GT는 같은 구간");
    Check(p.Timeline.InitTimes.SequenceEqual(new double[] { 0, 6, 12 }), "관측 바 후보 = 범위에 걸치는 예보 시작 시각");
    Check(p.StepNext() && p.CurrentTime == 12 && p.ObsTime == 0 && p.CurrentLeadHours == 12,
        "예보 고정 재생: 관측 바는 멈추고 리드가 늘어남");

    Check(p.SetObsTime(11) && p.ObsTime == 0 && ask is { Mode: PlaybackMode.InitFixed, Init: 12.0 },
        "예보 고정에서 관측 바 이동: 스냅 후 그 예보로 다시 올리기 요청");
    m.ReloadPlayback(() => new ZarrBridgeMock(), ask!);
    Check(p.ObsTime == 12 && p.Frames.SequenceEqual(new double[] { 18, 24 }) && p.CurrentTime == 18 && p.CurrentLeadHours == 6,
        "다시 올린 뒤: 12시 예보, 현재 바는 첫 리드(+6h)");
    var fcSel = new ChannelSelection(fcM.Id, 0, "temperature", DerivedKind.Raw, -1);
    var gtSel = new ChannelSelection("GT", 0, "temperature", DerivedKind.Raw, -1);
    m.TrySetCellSelection(0, fcSel);
    m.EnsureChannels(() => new ZarrBridgeMock());
    var fcView = ChannelView.Build(m.Context!, m.Channels, fcSel, p.Frames, p.FrameLeads);
    Check(fcView is not null && fcView.Frames.All(f => f is not null), "예보 고정: 모든 프레임에 그 예보가 있다");
    Check(Math.Abs(fcView!.Frame(1)[3 * 16 + 7] - Direct(fcM, "temperature", 2, 2, 0, -1, 3, 7)) < 1e-6,
        "12시 + 12h = 저장소의 (init 12, lead 12) 값");
    m.TrySetCellSelection(0, gtSel);
    m.EnsureChannels(() => new ZarrBridgeMock());
    var gtView = ChannelView.Build(m.Context!, m.Channels, gtSel, p.Frames, p.FrameLeads);
    Check(gtView is not null && gtView.Frames.All(f => f is not null), "GT는 예보와 같은 구간에 있다");

    Check(p.SetMode(PlaybackMode.LeadFixed) && ask is { Mode: PlaybackMode.LeadFixed, LeadHours: 6 },
        "예보 고정 → 리드 고정: 지금 리드(6h)를 고정해 다시 올리기 요청");
    m.ReloadPlayback(() => new ZarrBridgeMock(), ask!);
    Check(p.Mode == PlaybackMode.LeadFixed && p.Frames.SequenceEqual(new double[] { 6, 12 }) && p.CurrentLeadHours == 6 &&
        p.CurrentTime == 12 && p.ObsTime == 6, "리드 고정: Load 범위(3~15시)의 각 시각을 6시간 전 예보로");
    var lp = m.LastOutcome!.Plans.First(pl => pl.Dataset.IsForecast);
    Check(lp.TimeEndIndexExclusive - lp.TimeStartIndex == 2 && lp.LeadEndIndexExclusive - lp.LeadStartIndex == 1,
        "리드 고정: 예보 여러 개(0시·6시), 리드 하나");
    var askBefore = ask;
    Check(p.StepPrev() && p.CurrentTime == 6 && p.ObsTime == 0 && p.CurrentLeadHours == 6,
        "리드 고정 재생: 두 바가 함께 이동");
    Check(p.SetObsTime(6) && p.CurrentTime == 12 && ReferenceEquals(ask, askBefore),
        "리드 고정에서 관측 바 이동: 현재 바가 따라가고 다시 올리지 않음");
    Check(p.SetMode(PlaybackMode.InitFixed) && ask is { Mode: PlaybackMode.InitFixed, Init: 6.0 },
        "리드 고정 → 예보 고정: 지금 관측 바의 예보(6시)로 다시 올리기 요청");
    m.ReloadPlayback(() => new ZarrBridgeMock(), ask!);
    Check(p.Mode == PlaybackMode.InitFixed && p.ObsTime == 6 && p.Frames.SequenceEqual(new double[] { 12, 18 }) &&
        p.CurrentTime == 12 && p.FrameLeads.All(l => l > 0), "예보 고정으로 돌아옴: 현재 위치 유지, 리드 0h 없음");
}

// ---- 34. 사용자 버그: Start가 예보 시작 시각과 어긋나도 mean·variance·CRPS가 나온다 ----
{
    var e = new AppState();
    using (var r = new ZarrBridgeMock())
        e.Registry.Import(r, root + "/mini_gt.zarr", new ImportOptions(TimeConvention.ValidTime));
    WeatherDataset ensE;
    using (var r = new ZarrBridgeMock())
        ensE = e.Registry.Import(r, root + "/mini_ensemble.zarr", new ImportOptions(TimeConvention.InitTime, "number"));
    e.Load(() => new ZarrBridgeMock(), new LoadRequest(3, 15));
    foreach (var kind in new[] { DerivedKind.Mean, DerivedKind.Variance, DerivedKind.CRPS })
    {
        var sel = new ChannelSelection(ensE.Id, 0, "temperature", kind, -1);
        e.TrySetCellSelection(0, sel);
        e.EnsureChannels(() => new ZarrBridgeMock());
        var pb2 = e.Playback;
        var v = ChannelView.Build(e.Context!, e.Channels, sel, pb2.Frames, pb2.FrameLeads);
        bool finite(int i) { foreach (float x in v!.Frame(i)) if (!float.IsNaN(x)) return true; return false; }
        Check(v is not null && pb2.FrameCount == 2 && finite(0) && finite(1),
            $"{kind}: Start 3시 → 0시 예보 +6h·+12h 모두 계산");
    }

    // 면적 가중 평균 격자 변환(A-24).
    double[] fineLat = { 67.5, 22.5, -22.5, -67.5 }, coarseLat = { 45, -45 };
    double[] fineLon = { 0, 90, 180, 270 }, coarseLon = { 45, 225 };
    var rg = ConservativeRegridder.Build(fineLat, fineLon, coarseLat, coarseLon);
    var src = new float[16];
    for (int i = 0; i < 16; i++) src[i] = 7f;
    var dst = new float[4];
    rg.Apply(src, dst);
    Check(dst.All(x => Math.Abs(x - 7f) < 1e-5), "격자 맞춤: 상수장은 그대로");
    for (int i = 0; i < 16; i++) src[i] = i / 4 < 1 ? 1f : 3f; // 첫 행(극 쪽 좁은 칸)만 1
    rg.Apply(src, dst);
    double s0 = Math.Sin(Math.PI / 2) - Math.Sin(Math.PI / 4), s1 = Math.Sin(Math.PI / 4);
    double expected = (1 * s0 + 3 * s1) / (s0 + s1);
    Check(Math.Abs(dst[0] - expected) < 1e-4 && dst[0] > 2, "격자 맞춤: 면적(sin 위도) 가중 평균 (극 쪽 좁은 칸은 가중치가 작다)");
    src[0] = float.NaN;
    var copy = (float[])src.Clone();
    rg.Apply(copy, dst);
    Check(!float.IsNaN(dst[0]), "격자 맞춤: NaN 칸은 빼고 평균");
    var same = ConservativeRegridder.Build(fineLat, fineLon, fineLat, fineLon);
    var ident = new float[16];
    for (int i = 0; i < 16; i++) src[i] = i;
    same.Apply(src, ident);
    Check(ident.Select((x, i) => Math.Abs(x - i) < 1e-4).All(b => b), "격자 맞춤: 같은 격자면 값 그대로");

    // 날짜 입력(A-25).
    Check(TimeUtils.TryParse("2020-01-01 06:00", TimeUtils.CanonicalUnits, out double hv) && hv == 534726 &&
        TimeUtils.Format(hv, TimeUtils.CanonicalUnits) == "2020-01-01 06:00", "날짜 입력 ↔ 표시 왕복");
    Check(TimeUtils.TryParse("534720", TimeUtils.CanonicalUnits, out double hn) && hn == 534720 &&
        !TimeUtils.TryParse("내일", TimeUtils.CanonicalUnits, out _), "숫자 입력도 받고, 엉터리는 거부");
}

// --- A-31: 평면 확대·이동 (MapView, 모든 셀 공유) ---
{
    bool Near(double x, double y) => Math.Abs(x - y) < 1e-9;
    var id = MapView.Identity;
    var (iu, iv) = id.ToMap(0.3, 0.8);
    Check(Near(iu, 0.3) && Near(iv, 0.8), "확대·이동: 1배에서는 화면 UV = 지도 UV");
    Check(id.Pan(0.2, -0.1) == id, "확대·이동: 1배에서는 이동해도 그대로(지도 끝에서 멈춤)");
    var z = id.ZoomAt(0.25, 0.75, 4);
    var (zu, zv) = z.ToMap(0.25, 0.75);
    Check(Near(z.Zoom, 4) && Near(zu, 0.25) && Near(zv, 0.75), "확대·이동: 휠 확대는 마우스 아래 지점을 고정");
    var (cu, cv) = z.ToMap(0.5, 0.5);
    Check(Near(cu, z.CenterU) && Near(cv, z.CenterV), "확대·이동: 화면 중심 = 중심 좌표");
    var edge = id.ZoomAt(0.0, 0.0, 4);
    var (eu, ev) = edge.ToMap(0, 0);
    Check(Near(eu, 0) && Near(ev, 0), "확대·이동: 모서리에서 확대하면 지도 모서리가 고정");
    var far = z.Pan(5, 5);
    var (fu0, fv0) = far.ToMap(0, 0);
    var (fu1, fv1) = far.ToMap(1, 1);
    Check(fu0 >= -1e-12 && fv0 >= -1e-12 && fu1 <= 1 + 1e-12 && fv1 <= 1 + 1e-12 && Near(fu0, 0) && Near(fv0, 0),
        "확대·이동: 크게 끌어도 보이는 영역이 지도 밖으로 안 나감");
    var moved = z.Pan(-0.1, 0);
    Check(Near(moved.CenterU, z.CenterU + 0.1 / 4), "확대·이동: 왼쪽으로 끌면 오른쪽 지역이 보임");
    Check(Near(id.ZoomAt(0.5, 0.5, 1000).Zoom, MapView.MaxZoom) && Near(z.ZoomAt(0.5, 0.5, 0.001).Zoom, 1),
        "확대·이동: 배율은 1~32배로 제한");
    var back = z.ZoomAt(0.9, 0.1, 0.25);
    Check(back == MapView.Identity, "확대·이동: 1배로 축소하면 전체 지도로 돌아옴");

    var st = new AppState();
    int events = 0;
    st.MapViewChanged += (_, _) => events++;
    st.ZoomMapAt(0.5, 0.5, 2);
    st.PanMap(0.1, 0);
    Check(st.MapView.Zoom == 2 && events == 2, "확대·이동: AppState가 공유 상태를 바꾸고 알림");
    st.SetProjection(EarthProjectionMode.Mercator);
    Check(st.MapView == MapView.Identity, "확대·이동: 투영을 바꾸면 전체 지도로 초기화");
    st.ZoomMapAt(0.5, 0.5, 3);
    st.ResetMapView();
    Check(st.MapView == MapView.Identity, "확대·이동: 더블클릭 초기화");
    // 호버 역변환: 확대 상태에서도 셰이더와 같은 지도 UV로 위경도를 구한다.
    var zz = MapView.Identity.ZoomAt(0.5, 0.5, 2);
    var (hu, hv) = zz.ToMap(1.0, 0.5);
    Check(EarthProjection.TryInverse(EarthProjectionMode.Equiangular, hu, hv, 2, out double mvLat, out double mvLon) &&
          Math.Abs(mvLat) < 1e-9 && Math.Abs(mvLon - 90) < 1e-9, "확대·이동: 2배 확대 시 화면 오른쪽 끝 = 경도 90°");
}

// --- A-32: 터치패드 스크롤·핀치도 휠과 같은 확대·축소 ---
{
    bool Near(double x, double y) => Math.Abs(x - y) < 1e-9;
    Check(Near(ZoomSteps.FromWheel(true, 0), 1) && Near(ZoomSteps.FromWheel(false, 0), -1),
        "터치패드: 휠 한 칸 = ±1단계(Factor 없음)");
    Check(Near(ZoomSteps.FromWheel(true, 0.25), 0.25), "터치패드: 부드러운 휠은 Factor만큼");
    Check(ZoomSteps.FromPan(-2) > 0 && ZoomSteps.FromPan(3) < 0 && ZoomSteps.FromPan(0) == 0,
        "터치패드: 두 손가락 위로 = 확대, 아래로 = 축소(휠과 같은 방향)");
    Check(Near(ZoomSteps.FromMagnify(ZoomSteps.StepFactor), 1) && ZoomSteps.FromMagnify(0.8) < 0 &&
          ZoomSteps.FromMagnify(0) == 0, "터치패드: 핀치 벌리기 = 확대, 모으기 = 축소");
    Check(Near(ZoomSteps.MapFactor(1), 1 / 0.9) && Near(ZoomSteps.SphereDistanceFactor(1), 0.9),
        "터치패드: 1단계 = 기존 휠 한 칸(평면 ×1/0.9, 구면 거리 ×0.9)");
    var pinched = MapView.Identity.ZoomAt(0.3, 0.6, ZoomSteps.MapFactor(ZoomSteps.FromMagnify(2.0)));
    Check(Near(pinched.Zoom, 2), "터치패드: 핀치 2배 = 지도 2배");
}

// --- A-33/A-34: 같은 변수·레벨의 컬러 스케일 통일 (raw/mean, 유도값 종류별) ---
{
    var cells = new CellRange?[]
    {
        new CellRange("temperature", "850", DerivedKind.Raw, 200, 300),     // 0 ERA5 GT 850
        new CellRange("temperature", "850", DerivedKind.Raw, 190, 240),     // 1 NeuralGCM 결정론 850
        new CellRange("temperature", "850", DerivedKind.Mean, 210, 310),    // 2 앙상블 평균 850
        new CellRange("temperature", "50", DerivedKind.Raw, 180, 230),      // 3 다른 레벨
        new CellRange("temperature", "850", DerivedKind.CRPS, 0, 5),        // 4 CRPS 850
        new CellRange("temperature", "850", DerivedKind.CRPS, 1, 8),        // 5 다른 데이터셋 CRPS 850
        new CellRange("temperature", "850", DerivedKind.Variance, 0, 3),    // 6 variance 850
        new CellRange("temperature", "850", DerivedKind.SquaredError, 0, 40), // 7 SE 850
        new CellRange("temperature", "850", DerivedKind.SquaredError, 2, 60), // 8 SE 멤버 850
        new CellRange("temperature", "50", DerivedKind.CRPS, 0, 2),         // 9 CRPS 다른 레벨
        new CellRange("geopotential", "850", DerivedKind.Raw, 1000, 2000),  // 10 다른 변수
        null,                                                               // 11 데이터 없음
    };
    var off = ColorScale.Resolve(cells, false, false);
    bool allOwn = true;
    for (int i = 0; i < cells.Length; i++)
        if (cells[i] is CellRange r && off[i] != (r.Min, r.Max)) allOwn = false;
    Check(allOwn, "컬러 통일: 둘 다 끄면 셀마다 자기 범위");

    var raw = ColorScale.Resolve(cells, true, false);
    Check(raw[0] == (190, 310) && raw[1] == (190, 310) && raw[2] == (190, 310),
        "컬러 통일: 같은 변수·같은 레벨 raw·mean(데이터셋 무관)이 합친 범위를 공유");
    Check(raw[3] == (180, 230), "컬러 통일(A-34): 레벨이 다르면 raw도 따로");
    Check(raw[4] == (0, 5) && raw[5] == (1, 8) && raw[7] == (0, 40),
        "컬러 통일: raw/mean 체크박스는 유도값에 영향 없음");
    Check(raw[10] == (1000, 2000), "컬러 통일: 다른 변수는 따로");
    Check(raw[11] is null, "컬러 통일: 데이터 없는 셀은 범위 없음, 다른 셀 범위에 영향 없음");

    var der = ColorScale.Resolve(cells, false, true);
    Check(der[0] == (200, 300) && der[1] == (190, 240), "컬러 통일: 유도값 체크박스는 raw/mean에 영향 없음");
    Check(der[4] == (0, 8) && der[5] == (0, 8), "컬러 통일(A-34): CRPS는 같은 변수·레벨 CRPS끼리 공유");
    Check(der[6] == (0, 3), "컬러 통일(A-34): variance는 CRPS·SE와 묶지 않음");
    Check(der[7] == (0, 60) && der[8] == (0, 60), "컬러 통일(A-34): squared_error(멤버 포함)끼리 공유");
    Check(der[9] == (0, 2), "컬러 통일(A-34): 레벨이 다르면 CRPS도 따로");

    var both = ColorScale.Resolve(cells, true, true);
    Check(both[0] == (190, 310) && both[4] == (0, 8) && both[3] == (180, 230),
        "컬러 통일: 둘 다 켜면 각 그룹이 독립적으로 공유");
    var member = ColorScale.Resolve(new CellRange?[] {
        new CellRange("t", "NoLevel", DerivedKind.Raw, 0, 1),
        new CellRange("t", "NoLevel", DerivedKind.Raw, 5, 6) }, true, false);
    Check(member[0] == (0, 6) && member[1] == (0, 6), "컬러 통일: 앙상블 멤버 raw·NoLevel끼리도 포함");

    var st = new AppState();
    int n = 0;
    st.UnifyColorScaleChanged += (_, _) => n++;
    Check(!st.UnifyColorScale && !st.UnifyDerivedColorScale, "컬러 통일: 두 옵션 기본값은 꺼짐");
    st.SetUnifyColorScale(true); st.SetUnifyColorScale(true);
    Check(st.UnifyColorScale && !st.UnifyDerivedColorScale && n == 1, "컬러 통일: 켜면 한 번만 알림, 다른 옵션은 그대로");
    st.SetUnifyDerivedColorScale(true); st.SetUnifyDerivedColorScale(true);
    Check(st.UnifyDerivedColorScale && n == 2, "컬러 통일: 유도값 옵션도 한 번만 알림");
}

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

/// <summary>Wraps a reader and renames one dimension/coordinate (schema + reads).</summary>
sealed class RenamingReader(IZarrReader inner, string from, string to) : IZarrReader
{
    string Map(string n) => n == from ? to : n;
    string Back(string n) => n == to ? from : n;

    public ZarrStoreSchema Open(string groupPath)
    {
        var schema = inner.Open(groupPath);
        return new ZarrStoreSchema(schema.Path, schema.Arrays.Select(a =>
            new ZarrArraySchema(Map(a.Name), a.Dtype, a.Shape, a.DimNames.Select(Map).ToArray(),
                a.Attrs)).ToList(), schema.TimeUnits);
    }

    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst) =>
        inner.ReadF32(Back(varName), origin, shape, dst);

    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst) =>
        inner.ReadF64(Back(varName), origin, shape, dst);

    public void Dispose() => inner.Dispose();
}

/// <summary>IProgress that reports synchronously (Progress&lt;T&gt; posts to a context).</summary>
sealed class SyncProgress(Action<JobProgress> report) : IProgress<JobProgress>
{
    public void Report(JobProgress value) { lock (this) report(value); }
}

/// <summary>Records every data read (variable, origin, shape).</summary>
sealed class RecordingReader(IZarrReader inner, List<(string Var, long[] Origin, long[] Shape)> reads) : IZarrReader
{
    public ZarrStoreSchema Open(string groupPath) => inner.Open(groupPath);
    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
    {
        lock (reads) reads.Add((varName, (long[])origin.Clone(), (long[])shape.Clone()));
        inner.ReadF32(varName, origin, shape, dst);
    }
    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst) => inner.ReadF64(varName, origin, shape, dst);
    public void Dispose() => inner.Dispose();
}

/// <summary>CPU backend that counts compute calls (disk-cache hit test).</summary>
sealed class CountingCompute : IDerivedCompute
{
    public int Calls;
    public string Name => "counting";
    public void Reduce(DerivedKind kind, int grids, int members, int h, int w,
        float[] input, float[]? truth, Span<float> output)
    {
        Interlocked.Increment(ref Calls);
        CpuDerivedCompute.Instance.Reduce(kind, grids, members, h, w, input, truth, output);
    }
}

/// <summary>
/// 같은 시각을 다른 기준 시점("hours since 1959-01-02", 값 -24)과
/// 나노초 단위 리드로 내보내는 리더(§32).
/// </summary>
sealed class EpochShiftReader(IZarrReader inner) : IZarrReader
{
    public ZarrStoreSchema Open(string groupPath)
    {
        var schema = inner.Open(groupPath);
        return schema with
        {
            TimeUnits = "hours since 1959-01-02",
            Arrays = schema.Arrays.Select(a => a.Name switch
            {
                "time" => a with { Attrs = new Dictionary<string, string> { ["units"] = "hours since 1959-01-02" } },
                "prediction_timedelta" => a with { Attrs = new Dictionary<string, string> { ["units"] = "nanoseconds" } },
                _ => a,
            }).ToList(),
        };
    }
    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst) => inner.ReadF32(varName, origin, shape, dst);
    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst)
    {
        inner.ReadF64(varName, origin, shape, dst);
        if (varName == "time") for (int i = 0; i < dst.Length; i++) dst[i] -= 24;
        if (varName == "prediction_timedelta") for (int i = 0; i < dst.Length; i++) dst[i] *= 3.6e12;
    }
    public void Dispose() => inner.Dispose();
}
