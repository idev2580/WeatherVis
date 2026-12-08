using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Runs loading work off the main thread (A-15) and shows the modal
/// <see cref="LoadingPopup"/> while it runs. One job at a time.
///
/// Threading contract: the work delegate runs on a thread-pool thread and
/// must not touch Godot nodes or mutate <see cref="AppState"/>; it returns a
/// result that the caller applies after <c>await</c>, which resumes on the
/// main thread (Godot's synchronization context). Progress reports are
/// marshalled to the main thread by <see cref="Progress{T}"/>.
///
/// Short jobs do not flash the popup: GUI input is blocked at once, and the
/// popup appears only after <see cref="GraceMs"/>. Cancel sets the token; the
/// job stops at its next check (a single native read cannot be interrupted),
/// and the awaiting caller gets <see cref="OperationCanceledException"/>
/// with nothing committed.
/// </summary>
public partial class JobRunner : Node
{
    private const int GraceMs = 150;

    private LoadingPopup _popup = null!;

    public bool IsBusy { get; private set; }

    public override void _Ready()
    {
        _popup = GetNode<LoadingPopup>("LoadingPopup");
    }

    /// <summary>
    /// Runs through <paramref name="jobs"/> when there is one; otherwise
    /// (panels used without Main, e.g. in isolation) runs inline.
    /// </summary>
    public static Task<T> Run<T>(JobRunner? jobs, string title, string firstStage,
        Func<CancellationToken, IProgress<JobProgress>, T> work, Window? owner = null) =>
        jobs is not null
            ? jobs.RunAsync(title, firstStage, work, owner)
            : Task.FromResult(work(CancellationToken.None, new Progress<JobProgress>()));

    /// <param name="owner">An exclusive dialog the job runs from (e.g. the
    /// import dialog); the popup is shown above it. Null = main window.</param>
    public async Task<T> RunAsync<T>(string title, string firstStage,
        Func<CancellationToken, IProgress<JobProgress>, T> work, Window? owner = null)
    {
        if (IsBusy) throw new InvalidOperationException("Another loading job is running.");
        IsBusy = true;
        using var cts = new CancellationTokenSource();
        void OnCancel() => cts.Cancel();
        // Reports that arrive during the grace period are kept and shown when
        // the popup opens (Begin resets it to the first stage).
        JobProgress? last = null;
        bool shown = false;
        var progress = new Progress<JobProgress>(p =>
        {
            last = p;
            if (shown) _popup.SetProgress(p);
        });
        var root = GetTree().Root;
        root.GuiDisableInput = true;
        try
        {
            var task = Task.Run(() => work(cts.Token, progress));
            if (await Task.WhenAny(task, Task.Delay(GraceMs)) != task)
            {
                Node host = owner ?? (Node)this;
                if (_popup.GetParent() != host) _popup.Reparent(host, false);
                _popup.CancelRequested += OnCancel;
                root.GuiDisableInput = false;
                _popup.Begin(title, firstStage);
                if (last is { } early) _popup.SetProgress(early);
                shown = true;
            }
            var result = await task;
            // Cancel wins even when the job finished without checking the
            // token again (e.g. a single long read): its result is dropped.
            cts.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            if (shown)
            {
                _popup.CancelRequested -= OnCancel;
                _popup.Hide();
                if (_popup.GetParent() != this) _popup.Reparent(this, false);
            }
            root.GuiDisableInput = false;
            IsBusy = false;
        }
    }
}
