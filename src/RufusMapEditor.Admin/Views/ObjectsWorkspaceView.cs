using System.Windows.Controls;

namespace RufusMapEditor.Admin.Views;

/// <summary>Keeps map placement tools intact, alongside independent wearable authoring.</summary>
public sealed class ObjectsWorkspaceView : UserControl
{
    public ObjectsWorkspaceView(Func<string?> getLibraryRoot, Func<Task> refreshMaps)
    {
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Objetos del mapa", Content = new ObjectPlacementView(getLibraryRoot, refreshMaps) });
        tabs.Items.Add(new TabItem { Header = "Sombreros, capas y mascotas", Content = new WearableAnchorView(getLibraryRoot) });
        Content = tabs;
    }
}
