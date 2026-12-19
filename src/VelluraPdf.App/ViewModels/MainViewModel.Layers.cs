using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Ebenen (Optional Content): Liste im Tab „Ebenen“ (nur sichtbar, wenn das Dokument welche hat). Ein- und Ausblenden
/// wirkt nur auf Anzeige, Druck und Bildexport – kein Bearbeitungsschritt, gespeichert wird die ursprüngliche Sichtbarkeit.
/// </summary>
public sealed partial class MainViewModel
{
    public const int LayersTab = 5;

    public ObservableCollection<LayerItem> Layers { get; } = [];

    [ObservableProperty] private bool _hasLayers;

    private int _layerGeneration;

    private async Task LoadLayersAsync()
    {
        int gen = ++_layerGeneration;
        IReadOnlyList<PdfLayer> list;
        try { list = await Session.GetLayersAsync(); }
        catch (Exception e) when (e is PdfException or ObjectDisposedException) { list = []; }
        if (gen != _layerGeneration) return;
        // Gleiche Ebenen: nur den Stand übernehmen (Liste und Bildlaufposition bleiben)
        if (list.Count == Layers.Count && list.Zip(Layers).All(p => p.First.Id == p.Second.Id && p.First.Name == p.Second.Name))
        {
            foreach (var (layer, item) in list.Zip(Layers)) item.Sync(layer.Visible);
        }
        else
        {
            Layers.Clear();
            foreach (var layer in list) Layers.Add(new LayerItem(layer, ToggleLayerAsync));
        }
        HasLayers = Layers.Count > 0;
        if (!HasLayers && SidebarTab == LayersTab) SidebarTab = 0;
    }

    private void ClearLayers()
    {
        _layerGeneration++;
        Layers.Clear();
        HasLayers = false;
        if (SidebarTab == LayersTab) SidebarTab = 0;
    }

    private async Task ToggleLayerAsync(LayerItem item, bool visible)
    {
        if (!HasDocument || !item.CanToggle) return;
        await FormKillFocusAsync();
        var error = await Session.SetLayerVisibleAsync(item.Id, visible);
        if (error is not null)
        {
            item.Sync(!visible);
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Layers_Title, error);
            return;
        }
        StatusText = string.Format(visible ? Strings.Layers_Shown : Strings.Layers_Hidden, item.Name);
        await LoadLayersAsync();
    }
}
