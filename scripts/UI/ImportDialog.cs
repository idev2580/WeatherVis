using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Import dialog: zarr path picker, Init/Valid-time convention choice, and
/// the ensemble member dim selector (shown only when candidates exist).
/// Probes the store on path change; the actual import runs in
/// <see cref="DatasetListPanel"/> via <see cref="ImportConfirmed"/>.
/// </summary>
public partial class ImportDialog : AcceptDialog
{
    [Signal]
    public delegate void ImportConfirmedEventHandler(
        ImportDialog dialog, string path, int convention, string ensembleDim);

    private Func<IZarrReader> _readerFactory = () => new ZarrBridgeMock();

    private LineEdit _pathEdit = null!;
    private OptionButton _conventionOption = null!;
    private HBoxContainer _ensembleRow = null!;
    private OptionButton _ensembleOption = null!;
    private Label _errorLabel = null!;
    private FileDialog _fileDialog = null!;

    public void Setup(Func<IZarrReader> readerFactory)
    {
        _readerFactory = readerFactory;
    }

    public override void _Ready()
    {
        GetOkButton().Hide();

        _pathEdit = GetNode<LineEdit>("Main/PathRow/PathEdit");
        _conventionOption = GetNode<OptionButton>("Main/ConventionRow/ConventionOption");
        _ensembleRow = GetNode<HBoxContainer>("Main/EnsembleRow");
        _ensembleOption = GetNode<OptionButton>("Main/EnsembleRow/EnsembleOption");
        _errorLabel = GetNode<Label>("Main/ErrorLabel");
        _fileDialog = GetNode<FileDialog>("FileDialog");

        _conventionOption.AddItem("Valid-time (time = valid)", 0);
        _conventionOption.AddItem("Init-time (valid = time + leadtime)", 1);

        var browse = GetNode<Button>("Main/PathRow/BrowseButton");
        browse.Pressed += () => _fileDialog.PopupCentered();
        _fileDialog.DirSelected += OnDirSelected;
        _pathEdit.TextSubmitted += _ => ProbePath();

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

    private void OnDirSelected(string dir)
    {
        _pathEdit.Text = dir;
        ProbePath();
    }

    private void ProbePath()
    {
        _errorLabel.Text = "";
        _ensembleRow.Visible = false;
        string path = _pathEdit.Text.Trim();
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            using var reader = _readerFactory();
            var schema = reader.Open(path);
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
        }
    }

    private void OnImportPressed()
    {
        string path = _pathEdit.Text.Trim();
        if (string.IsNullOrEmpty(path))
        {
            ShowError("Choose a zarr store path first.");
            return;
        }
        var convention = _conventionOption.Selected == 1
            ? TimeConvention.InitTime
            : TimeConvention.ValidTime;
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
