using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.LegacyCompatibility.Database;
using RufusMapEditor.LegacyCompatibility.World;

namespace RufusMapEditor.App;

public sealed class WorldEdgesWindow : Window
{
    private sealed record MapChoice(string Key, int Id, int X, int Y)
    {
        public override string ToString() => $"{Id}  [{X}, {Y}]";
    }

    private readonly WorldViewModel _viewModel;
    private readonly ListBox _maps = new() { SelectionMode = SelectionMode.Multiple, MaxHeight = 190 };
    private readonly DataGrid _links = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button _publish = new() { Content = "Guardar conexiones en BD", Padding = new Thickness(12, 6, 12, 6) };
    private WorldEdgePlan? _plan;

    public WorldEdgesWindow(WorldViewModel viewModel)
    {
        _viewModel = viewModel;
        Title = "Conexiones por borde · Mundo";
        Width = 760;
        Height = 650;
        MinWidth = 620;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(39, 36, 30));
        Foreground = Brushes.White;
        var root = new DockPanel { Margin = new Thickness(14) };
        Content = root;
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        top.Children.Add(new TextBlock
        {
            Text = "Selecciona los exteriores colocados en Mundo. Los vecinos se conectan por coordenadas y Map ID, con ida y vuelta. Las casas conservan sus puertas y salidas tradicionales.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        top.Children.Add(_maps);
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding());
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding("IsSelected")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1),
                Mode = System.Windows.Data.BindingMode.TwoWay
            });
        _maps.ItemTemplate = new DataTemplate { VisualTree = check };
        var bottom = new StackPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        bottom.Children.Add(_status);
        bottom.Children.Add(_publish);
        _links.Columns.Add(new DataGridTextColumn { Header = "Mapa", Binding = new System.Windows.Data.Binding("MapId") });
        _links.Columns.Add(new DataGridTextColumn { Header = "Borde", Binding = new System.Windows.Data.Binding("Side") });
        _links.Columns.Add(new DataGridTextColumn { Header = "Vecino", Binding = new System.Windows.Data.Binding("NeighborId") });
        root.Children.Add(_links);

        var world = viewModel.World!;
        var choices = world.Placements
            .Where(p => world.Documents.TryGetValue(p.DocumentKey, out var entry) && entry.Document.Outdoor == true)
            .Select(p => new MapChoice(p.DocumentKey, world.Documents[p.DocumentKey].Document.Id, p.WorldX, p.WorldY))
            .OrderBy(c => c.Y).ThenBy(c => c.X).ThenBy(c => c.Id).ToArray();
        _maps.ItemsSource = choices;
        foreach (var choice in choices)
            if (world.EdgeMapKeys is null || world.EdgeMapKeys.Contains(choice.Key))
                _maps.SelectedItems.Add(choice);
        _maps.SelectionChanged += (_, _) => Rebuild();
        _publish.Click += Publish;
        Rebuild();
    }

    private void Rebuild()
    {
        _plan = null;
        _publish.IsEnabled = false;
        try
        {
            _plan = WorldEdgePlanner.Build(_viewModel.World!, _maps.SelectedItems.Cast<MapChoice>().Select(c => c.Key).ToArray());
            _links.ItemsSource = _plan.Links;
            _status.Text = $"{_plan.Maps.Count} exteriores · {_plan.Links.Count / 2} conexiones de ida y vuelta. Publica primero los mapas con estas coordenadas. El servidor necesita el módulo de bordes y cargar el catálogo después del guardado.";
            _publish.IsEnabled = true;
        }
        catch (Exception error)
        {
            _links.ItemsSource = null;
            _status.Text = error.Message;
        }
    }

    private async void Publish(object sender, RoutedEventArgs args)
    {
        Rebuild();
        if (_plan is null) return;
        var plan = _plan;
        var settings = AppSettingsStore.Load().Database;
        var review = $"Destino {settings.Host}:{settings.Port}/{settings.Database}\n" +
            $"{plan.Maps.Count} exteriores, {plan.Links.Count / 2} conexiones de ida y vuelta.\n\n" +
            "Se actualizarán las conexiones por borde de este mundo. La selección vacía deshabilita sus conexiones. Las coordenadas y los exteriores se comprobarán en la BD.\n\n" +
            "Después, carga el catálogo en el servidor mediante RELOAD_CONFIG o su próximo arranque.";
        if (MessageBox.Show(this, review, "Revisar conexiones", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _publish.IsEnabled = false;
        _maps.IsEnabled = false;
        try
        {
            await WorldEdgeConnectionStore.SaveAsync(settings, DatabasePasswordProtector.Unprotect(settings.PasswordProtectedBase64), plan);
            _viewModel.World!.EdgeMapKeys = _maps.SelectedItems.Cast<MapChoice>().Select(c => c.Key).ToList();
            _viewModel.World.IsDirty = true;
            _viewModel.SaveWorld();
            _status.Text = $"Guardadas {plan.Links.Count / 2} conexiones de ida y vuelta. Pendiente cargar el catálogo en el servidor y guardar Mundo si cancelaste el diálogo de guardado.";
        }
        catch (Exception error)
        {
            _status.Text = "No se completó la publicación. " + error.Message;
        }
        finally
        {
            _maps.IsEnabled = true;
            _publish.IsEnabled = _plan is not null;
        }
    }
}
