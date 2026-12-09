using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Import dialog: zarr store (directory) or netCDF file (A-28) path picker, the detected Init/Valid-time convention
/// (A-16: detected from the store, "estimated" when no clue was found, and
/// changeable in a folded section), and the ensemble member dim selector
/// (shown only when candidates exist). Probes the store on path change; the
/// actual import runs in <see cref="DatasetListPanel"/> via
/// <see cref="ImportConfirmed"/>.
/// </summary>
public partial class ImportDialog : AcceptDialog
{
    [Signal]
    public delegate void ImportConfirmedEventHandler(
        ImportDialog dialog, string path, int convention, string ensembleDim);

    private Func<IZarrReader> _readerFactory = () => new ZarrBridgeMock();

    private LineEdit _pathEdit = null!;
    private HBoxContainer _conventionRow = null!;
    private Label _detectedLabel = null!;
    private FoldableContainer _conventionFold = null!;
    private OptionButton _conventionOption = null!;
    private ConventionGuess? _guess;
    private string? _probedPath;
    private bool _probeOk;
    private bool _settingConvention;
    private HBoxContainer _ensembleRow = null!;
    private OptionButton _ensembleOption = null!;
    private Label _errorLabel = null!;
    private FileDialog _fileDialog = null!;

    private JobRunner? _jobs;

    public void Setup(Func<IZarrReader> readerFactory, JobRunner? jobs = null)
    {
        _readerFactory = readerFactory;
        _jobs = jobs;
    }

    public override void _Ready()
    {
        GetOkButton().Hide();

        _pathEdit = GetNode<LineEdit>("Main/PathRow/PathEdit");
        _conventionRow = GetNode<HBoxContainer>("Main/ConventionRow");
        _detectedLabel = GetNode<Label>("Main/ConventionRow/DetectedLabel");
        _conventionFold = GetNode<FoldableContainer>("Main/ConventionFold");
        _conventionOption = GetNode<OptionButton>("Main/ConventionFold/ConventionOption");
        _ensembleRow = GetNode<HBoxContainer>("Main/EnsembleRow");
        _ensembleOption = GetNode<OptionButton>("Main/EnsembleRow/EnsembleOption");
        _errorLabel = GetNode<Label>("Main/ErrorLabel");
        _fileDialog = GetNode<FileDialog>("FileDialog");

        _conventionOption.AddItem("Valid-time (time = valid)", 0);
        _conventionOption.AddItem("Init-time (valid = time + leadtime)", 1);
        _conventionOption.ItemSelected += _ => OnConventionPicked();

        var browse = GetNode<Button>("Main/PathRow/BrowseButton");
        browse.Pressed += () => _fileDialog.PopupCentered();
        _fileDialog.DirSelected += OnPathSelected;
        _fileDialog.FileSelected += OnPathSelected;
        _pathEdit.TextSubmitted += text => _ = ProbePath();

        var importButton = new Button { Text = "Import" };
        var cancelButton = new Button { Text = "Cancel" };
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        buttons.AddChild(importButton);
        buttons.AddChild(cancelButton);
        GetNode<VBoxContainer>("Main").AddChild(buttons);
        importButton.Pressed += OnImportPressed;
        cancelButton.Pressed += Hide;
    }

    public void ShowError(string message)
    {
        _errorLabel.Text = message;
    }

    private void OnPathSelected(string path)
    {
        _pathEdit.Text = path;
        _ = ProbePath();
    }

    /// <summary>
    /// Opens the store on a worker (A-15), then shows the detected convention
    /// and ensemble candidates. Returns when the result is displayed.
    /// </summary>
    private async Task ProbePath()
    {
        _errorLabel.Text = "";
        _ensembleRow.Visible = false;
        _conventionRow.Visible = false;
        _conventionFold.Visible = false;
        _guess = null;
        string path = _pathEdit.Text.Trim();
        _probedPath = path;
        _probeOk = false;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var factory = _readerFactory;
            var schema = await JobRunner.Run(_jobs, "Opening store", "Reading store metadata",
                (ct, progress) =>
                {
                    using var reader = factory();
                    return reader.Open(path);
                }, this);
            if (path != _pathEdit.Text.Trim()) return; // path changed meanwhile
            ShowConvention(schema);
            var candidates = DatasetRegistry.FindEnsembleCandidates(schema);
            if (candidates.Count > 0)
            {
                _ensembleRow.Visible = true;
                _ensembleOption.Clear();
                int selected = 0;
                string? suggested = DatasetRegistry.SuggestEnsembleDim(candidates);
                for (int i = 0; i < candidates.Count; i++)
                {
                    _ensembleOption.AddItem(candidates[i]);
                    if (candidates[i] == suggested) selected = i;
                }
                _ensembleOption.Selected = selected;
            }
        }
        catch (Exception e)
        {
            ShowError($"Cannot open store: {e.Message}");
            return;
        }
        _probeOk = true;
    }

    /// <summary>
    /// Shows the detected convention (forecasts only; GT time is always the
    /// valid time) and preselects it in the folded override.
    /// </summary>
    private void ShowConvention(ZarrStoreSchema schema)
    {
        if (!DatasetRegistry.IsForecastSchema(schema)) return;
        _guess = ConventionDetector.Detect(schema);
        _settingConvention = true;
        _conventionOption.Selected = _guess.Convention == TimeConvention.InitTime ? 1 : 0;
        _settingConvention = false;
        _conventionRow.Visible = true;
        _conventionFold.Visible = true;
        _conventionFold.Folded = true;
        _detectedLabel.Text = DescribeGuess(_guess);
    }

    private static string DescribeGuess(ConventionGuess g)
    {
        string name = g.Convention == TimeConvention.InitTime ? "Init-time" : "Valid-time";
        return g.Confident
            ? $"{name} (detected: {g.Reason})"
            : $"{name} (estimated: {g.Reason})";
    }

    private void OnConventionPicked()
    {
        if (_settingConvention || _guess is null) return;
        var picked = SelectedConvention();
        _detectedLabel.Text = picked == _guess.Convention
            ? DescribeGuess(_guess)
            : (picked == TimeConvention.InitTime ? "Init-time" : "Valid-time") + " (set manually)";
    }

    private TimeConvention SelectedConvention() =>
        _conventionOption.Selected == 1 ? TimeConvention.InitTime : TimeConvention.ValidTime;

    private async void OnImportPressed()
    {
        string path = _pathEdit.Text.Trim();
        if (string.IsNullOrEmpty(path))
        {
            ShowError("Choose a zarr store or netCDF file first.");
            return;
        }
        // A typed path that was never submitted is probed (and detected) now.
        if (path != _probedPath) await ProbePath();
        if (!_probeOk) return;
        // GT ignores the convention (its time is the valid time).
        var convention = _guess is null ? TimeConvention.ValidTime : SelectedConvention();
        string ensembleDim = "";
        if (_ensembleRow.Visible)
        {
            if (_ensembleOption.Selected < 0)
            {
                ShowError("Choose the ensemble member dimension.");
                return;
            }
            ensembleDim = _ensembleOption.GetItemText(_ensembleOption.Selected);
        }
        EmitSignal(SignalName.ImportConfirmed, this, path, (int)convention, ensembleDim);
    }
}
