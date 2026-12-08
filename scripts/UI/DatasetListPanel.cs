using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.UI;

/// <summary>
/// Left-panel dataset list: shows imported datasets and opens the import
/// dialog. Owns the <see cref="DatasetRegistry"/> until Plan 4 centralizes
/// state into AppState.
/// </summary>
public partial class DatasetListPanel : VBoxContainer
{
    [Signal]
    public delegate void DatasetsChangedEventHandler();

    private static readonly PackedScene ImportDialogScene =
        GD.Load<PackedScene>("res://scenes/ImportDialog.tscn");

    public DatasetRegistry Registry { get; } = new();
    public Func<IZarrReader> ReaderFactory { get; set; } = CreateDefaultReader;

    /// <summary>Background runner for store reads (A-15); set by Main.</summary>
    public JobRunner? Jobs { get; set; }

    private AppState? _appState;
    private DatasetRegistry ActiveRegistry => _appState?.Registry ?? Registry;

    private ItemList _list = null!;
    private Button _importButton = null!;
    private Button _removeButton = null!;

    /// <summary>Shares one <see cref="AppState"/> (Plan 4). Unbound panels keep local state.</summary>
    public void Bind(AppState state)
    {
        if (_appState is not null) _appState.DatasetsChanged -= OnRegistryChanged;
        _appState = state;
        _appState.DatasetsChanged += OnRegistryChanged;
        Refresh();
    }

    private void OnRegistryChanged(object? sender, EventArgs e) => Refresh();

    public override void _ExitTree()
    {
        if (_appState is not null) _appState.DatasetsChanged -= OnRegistryChanged;
    }

    public override void _Ready()
    {
        _list = GetNode<ItemList>("DatasetList");
        _importButton = GetNode<Button>("ButtonRow/ImportButton");
        _removeButton = GetNode<Button>("ButtonRow/RemoveButton");
        _importButton.Pressed += OnImportPressed;
        _removeButton.Pressed += OnRemovePressed;
        Refresh();
    }

    private void OnImportPressed()
    {
        var dialog = ImportDialogScene.Instantiate<ImportDialog>();
        AddChild(dialog);
        dialog.Setup(ReaderFactory, Jobs);
        dialog.ImportConfirmed += OnDialogConfirmed;
        dialog.TreeExiting += Refresh;
        dialog.PopupCentered();
    }

    private async void OnDialogConfirmed(ImportDialog dialog, string path, int convention, string ensembleDim)
    {
        var options = new ImportOptions((TimeConvention)convention,
            string.IsNullOrEmpty(ensembleDim) ? null : ensembleDim);
        var registry = ActiveRegistry;
        var factory = ReaderFactory;
        try
        {
            // Coordinates are read on a worker; registering stays on the main thread.
            var dataset = await JobRunner.Run(Jobs, "Importing dataset",
                $"Reading {System.IO.Path.GetFileName(path.TrimEnd('/', '\\'))}",
                (ct, progress) =>
                {
                    using var reader = factory();
                    return registry.Build(reader, path, options);
                }, dialog);
            registry.Add(dataset);
        }
        catch (OperationCanceledException)
        {
            dialog.ShowError("Import cancelled.");
            return;
        }
        catch (Exception e)
        {
            dialog.ShowError(e.Message);
            return;
        }
        dialog.QueueFree();
        Refresh();
        _appState?.NotifyDatasetsChanged();
        EmitSignal(SignalName.DatasetsChanged);
    }

    private void OnRemovePressed()
    {
        var selected = _list.GetSelectedItems();
        if (selected.Length == 0) return;
        int idx = selected[0];
        string id = (string)_list.GetItemMetadata(idx);
        ActiveRegistry.Remove(id);
        Refresh();
        _appState?.NotifyDatasetsChanged();
        EmitSignal(SignalName.DatasetsChanged);
    }

    private void Refresh()
    {
        if (_list == null) return;
        _list.Clear();
        foreach (var ds in ActiveRegistry.Datasets)
        {
            string tag = ds.Kind switch
            {
                DatasetKind.GroundTruth => "[GT]",
                DatasetKind.DeterministicForecast => "[DET]",
                _ => "[ENS]",
            };
            int idx = _list.AddItem($"{tag} {ds.Name}  ({ds.ValidStart:g}..{ds.ValidEnd:g})");
            _list.SetItemMetadata(idx, ds.Id);
        }
    }

    private static IZarrReader CreateDefaultReader()
    {
        try { return new NativeZarrReader(); }
        catch (Exception e)
        {
            GD.PushWarning($"Native reader unavailable, using mock: {e.Message}");
            return new ZarrBridgeMock();
        }
    }
}
