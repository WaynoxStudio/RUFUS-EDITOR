using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RufusMapEditor.App.Controls;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.LegacyCompatibility.Logging;

namespace RufusMapEditor.App;

public partial class MapsEditorView : UserControl
{
    private void OpenScene20_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Mapa importado (*.scene20.json)|*.scene20.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            try { _vm.OpenImportedMap(dialog.FileName); }
            catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "Abrir mapa"); }
        }
    }
    private readonly MainViewModel _vm;
    private readonly Dictionary<string, FloatingMapWindow> _mapWindows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FloatingWorldWindow> _worldWindows = new(StringComparer.Ordinal);
    private int _hoverMapPreviewId = -1;
    private bool _catalogCollapsed;
    private bool _mapsCollapsed;
    private bool _catalogFloating;
    private FloatingCatalogWindow? _floatingCatalog;
    private CatalogHoverPopup? _gfxHoverPopup;
    private const double MapsCollapsedWidth = 22;
    private Point _mapListDragStart;
    private MapPickerItemVm? _mapListDragItem;
    private bool _mapListDragStarted;
    private bool _suppressMapListOpen;
    private int? _contextMenuMapId;

    public MapsEditorView() : this(deferLibraryLoad: false)
    {
    }

    public MapsEditorView(bool deferLibraryLoad)
    {
        Resources["BoolToVis"] = new BooleanToVisibilityConverter();
        InitializeComponent();
        _vm = new MainViewModel(deferLibraryLoad);
        DataContext = _vm;
        _vm.DocumentOpened += OnDocumentOpened;
        _vm.DocumentClosed += OnDocumentClosed;
        _vm.DocumentActivated += OnDocumentActivated;
        _vm.WorldSessionOpened += OnWorldSessionOpened;
        _vm.WorldSessionClosed += OnWorldSessionClosed;
        _vm.WorldSessionActivated += OnWorldSessionActivated;
        _vm.MapMonsters.RequestFocusPanel += OnMonstersFocusRequested;
        _vm.RequestResetPanels += ResetPanels;
        _vm.RequestApplyLayout += ApplyLayoutFromSettings;
        _vm.ScrollCatalogToGfxId += ScrollCatalogToGfx;
        _vm.RequestFocusLayersPanel += OnLayersFocusRequested;
        _vm.PropertyChanged += VmOnPropertyChanged;
        _vm.Logs.PropertyChanged += LogsOnPropertyChanged;
        PreviewKeyDown += Window_PreviewKeyDown;
        SizeChanged += Host_SizeChanged;
        Loaded += (_, _) =>
        {
            var hostWindow = Window.GetWindow(this);
            if (hostWindow is not null)
            {
                ThemeService.ApplyToWindow(hostWindow);
                hostWindow.StateChanged -= HostWindow_StateChanged;
                hostWindow.StateChanged += HostWindow_StateChanged;
            }
            ThemeService.ThemeChanged += OnThemeChanged;
            if (deferLibraryLoad)
            {
                Dispatcher.BeginInvoke(
                    () =>
                    {
                        _vm.EnsureLibraryLoaded();
                        // After Library is ready: flush leftover crash-autosaves into Maps/ (no popup).
                        _vm.CheckRecoverableAutosavesOnStartup();
                    },
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            else
            {
                _vm.CheckRecoverableAutosavesOnStartup();
            }
            _catalogCollapsed = _vm.UiLayout.CatalogCollapsed;
            _mapsCollapsed = _vm.UiLayout.MapsCollapsed;
            ApplyLayoutFromSettings();
            ApplyLogsLayout();
            UpdateCatalogColumns();
            VisualLibraryBootstrap.ConfigurePreviewFromSettings();
            RufusLog.Info("Aplicación iniciada");
        };
        Unloaded += (_, _) =>
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            var host = Window.GetWindow(this);
            if (host is not null)
                host.StateChanged -= HostWindow_StateChanged;
        };
    }

    private async void MonstersExpander_Expanded(object sender, RoutedEventArgs e)
    {
        await _vm.MapMonsters.EnsureCatalogAsync(refreshDb: true);
        await _vm.MapMonsters.LoadNaturalMobsForCurrentMapAsync();
        _vm.MapMonsters.RefreshContextStatus();
    }

    private void OnMonstersFocusRequested()
    {
        _vm.ShowInspectorPanel = true;
        _vm.MapMonsters.PanelExpanded = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (MonstersExpander is not null)
                MonstersExpander.BringIntoView();
            InspectorScrollViewer?.ScrollToHome();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnLayersFocusRequested()
    {
        _vm.ShowInspectorPanel = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (LayersExpander is not null)
            {
                LayersExpander.IsExpanded = true;
                LayersExpander.BringIntoView();
            }

            UpdateInspectorHighlights();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnDocumentOpened(OpenMapDocument doc)
    {
        if (_mapWindows.ContainsKey(doc.DocumentId)) return;

        var window = new FloatingMapWindow();
        window.AttachDocument(_vm, doc);
        window.LayoutChanged += (_, _) => _vm.PersistUiLayout();
        window.ChromeStateChanged += (_, _) => RefreshMapTaskbar();
        MapWorkspaceCanvas.Children.Add(window);
        _mapWindows[doc.DocumentId] = window;
        RefreshAllWindowChrome();
        RefreshMapTaskbar();
        var maximize = _vm.ConsumeMaximizeNextMapWindow();
        Dispatcher.BeginInvoke(() =>
        {
            if (maximize)
                window.MaximizeToHost();
            window.Viewport.FitMap();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnDocumentClosed(OpenMapDocument doc)
    {
        if (!_mapWindows.Remove(doc.DocumentId, out var window)) return;
        MapWorkspaceCanvas.Children.Remove(window);
        RefreshAllWindowChrome();
        RefreshMapTaskbar();
    }

    private void OnDocumentActivated(OpenMapDocument doc)
    {
        if (_mapWindows.TryGetValue(doc.DocumentId, out var window))
        {
            var maxZ = MapWorkspaceCanvas.Children.OfType<UIElement>()
                .Select(Canvas.GetZIndex).DefaultIfEmpty(0).Max();
            Canvas.SetZIndex(window, maxZ + 1);
            window.RefreshActiveChrome();
            // Do not FitMap here — clicking/painting must keep the user's zoom/pan.
        }
        RefreshAllWindowChrome();
    }

    private void OnWorldSessionOpened(OpenWorldSession session)
    {
        if (_worldWindows.ContainsKey(session.SessionId)) return;

        var window = new FloatingWorldWindow();
        window.AttachSession(_vm, session);
        window.ChromeStateChanged += (_, _) => RefreshWorldTaskbar();
        WorldWorkspaceCanvas.Children.Add(window);
        _worldWindows[session.SessionId] = window;
        RefreshAllWorldWindowChrome();
        RefreshWorldTaskbar();
        Dispatcher.BeginInvoke(() =>
        {
            window.MaximizeToHost();
            window.Viewport.FitAll();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnWorldSessionClosed(OpenWorldSession session)
    {
        if (!_worldWindows.Remove(session.SessionId, out var window)) return;
        WorldWorkspaceCanvas.Children.Remove(window);
        RefreshAllWorldWindowChrome();
        RefreshWorldTaskbar();
    }

    private void OnWorldSessionActivated(OpenWorldSession session)
    {
        if (_worldWindows.TryGetValue(session.SessionId, out var window))
        {
            var maxZ = WorldWorkspaceCanvas.Children.OfType<UIElement>()
                .Select(Canvas.GetZIndex).DefaultIfEmpty(0).Max();
            Canvas.SetZIndex(window, maxZ + 1);
            window.RefreshActiveChrome();
            if (_vm.ConsumeMaximizeNextWorldWindow())
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (window.IsMinimized)
                        window.RestoreFromMinimize();
                    window.MaximizeToHost();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        RefreshAllWorldWindowChrome();
    }

    private void RefreshAllWindowChrome()
    {
        foreach (var w in _mapWindows.Values)
            w.RefreshActiveChrome();
    }

    private void RefreshAllWorldWindowChrome()
    {
        foreach (var w in _worldWindows.Values)
            w.RefreshActiveChrome();
    }

    private static Button CreateTaskbarChip(string title, Action restore)
    {
        var btn = new Button
        {
            Content = title,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 0),
            MaxWidth = 220,
            ToolTip = "Restaurar ventana",
        };
        btn.Click += (_, _) => restore();
        return btn;
    }

    private void RefreshMapTaskbar()
    {
        if (MapTaskbarPanel is null || MapTaskbarBar is null) return;
        MapTaskbarPanel.Children.Clear();
        var hasChips = false;

        if (_vm.ShowCombinedMinimizedBar)
        {
            MapTaskbarPanel.Children.Add(CreateTaskbarChip("Combinado", () =>
            {
                if (_vm.RestoreCombinedMapsCommand.CanExecute(null))
                    _vm.RestoreCombinedMapsCommand.Execute(null);
            }));
            hasChips = true;
        }

        var minimized = _mapWindows.Values.Where(w => w.IsMinimized).ToList();
        foreach (var w in minimized)
        {
            var window = w;
            MapTaskbarPanel.Children.Add(CreateTaskbarChip(window.TaskbarTitle, window.RestoreFromMinimize));
            hasChips = true;
        }

        MapTaskbarBar.Visibility = hasChips ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshWorldTaskbar()
    {
        if (WorldTaskbarPanel is null || WorldTaskbarBar is null) return;
        WorldTaskbarPanel.Children.Clear();
        var minimized = _worldWindows.Values.Where(w => w.IsMinimized).ToList();
        WorldTaskbarBar.Visibility = minimized.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var w in minimized)
        {
            var window = w;
            WorldTaskbarPanel.Children.Add(CreateTaskbarChip(window.TaskbarTitle, window.RestoreFromMinimize));
        }
    }

    private void ForEachMapWindow(Action<FloatingMapWindow> action)
    {
        foreach (var w in _mapWindows.Values)
            action(w);
    }

    private void OnThemeChanged()
    {
        var hostWindow = Window.GetWindow(this);
        if (hostWindow is not null)
            ThemeService.ApplyToWindow(hostWindow);
        UpdateCatalogColumns();
    }

    private void GfxCatalogList_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateCatalogColumns();

    private void MapList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && e.PreviousSize.Width > 8 && e.NewSize.Width + 0.5 < e.PreviousSize.Width)
            UpdateMapListTiles();
        else
            ScheduleMapListTiles();
        UpdateMapsLibraryButton();
    }

    private void HostWindow_StateChanged(object? sender, EventArgs e) => ScheduleMapListTiles();

    private const double MapTileMinWidth = 148;
    private const double MapTileLabelBand = 20;
    private const double MapThumbAspect = 416.0 / 728.0;
    private const double MapListScrollBarWidth = 16;
    // Rubén: DefaultLeftWidth 160 + ItemWidth 112 → 1 column on open.
    private const double MapsStartColumnWidth = 196;
    private const double InspectorStartWidth = 240;
    private int _mapListCols = 1;
    private bool _mapTilesScheduled;
    private bool _updatingMapTiles;
    private bool _mapsStartLayoutDone;
    private bool _inspectorStartLayoutDone;

    private void ScheduleMapListTiles()
    {
        if (_mapTilesScheduled || _updatingMapTiles) return;
        _mapTilesScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _mapTilesScheduled = false;
            UpdateMapListTiles();
        }), DispatcherPriority.Render);
    }

    private void UpdateMapListTiles()
    {
        if (_updatingMapTiles || MapList is null || MapList.ActualWidth < 8) return;
        var wrap = FindDescendant<WrapPanel>(MapList);
        if (wrap is null) return;

        // Reserve the real bar so two tiles always fit (12px bar + system slot was overflowing → empty column).
        var bar = Math.Max(MapListScrollBarWidth, SystemParameters.VerticalScrollBarWidth);
        var avail = Math.Max(8, Math.Floor(MapList.ActualWidth - bar) - 1);
        var cols = Math.Max(1, (int)Math.Floor(avail / MapTileMinWidth));
        var tileW = Math.Floor(avail / cols);
        var tileH = Math.Round(tileW * MapThumbAspect) + MapTileLabelBand;
        if (Math.Abs(wrap.ItemWidth - tileW) < 0.5 && Math.Abs(wrap.ItemHeight - tileH) < 0.5)
        {
            _mapListCols = cols;
            return;
        }

        var scroll = FindDescendant<ScrollViewer>(MapList);
        var keepTop = cols > _mapListCols && scroll is not null && wrap.ItemHeight > 1;
        var firstIndex = 0;
        if (keepTop && scroll is not null)
        {
            var firstRow = (int)Math.Floor(scroll.VerticalOffset / wrap.ItemHeight + 1e-6);
            firstIndex = Math.Max(0, firstRow * Math.Max(1, _mapListCols));
        }

        _updatingMapTiles = true;
        try
        {
            _mapListCols = cols;
            wrap.ItemWidth = tileW;
            wrap.ItemHeight = tileH;
            if (keepTop && scroll is not null)
            {
                wrap.UpdateLayout();
                scroll.ScrollToVerticalOffset((firstIndex / cols) * tileH);
            }
        }
        finally
        {
            _updatingMapTiles = false;
        }
    }

    private void UpdateMapsLibraryButton()
    {
        if (LibraryFolderButton is null || MapsPanelExpanded is null) return;
        LibraryFolderButton.Content = "Biblioteca";
        LibraryFolderButton.FontSize = 11;
        LibraryFolderButton.Padding = new Thickness(4, 2, 4, 2);
        if (MapsHeaderTitle is not null)
            MapsHeaderTitle.Visibility = MapsPanelExpanded.ActualWidth >= 176
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null) return null;
        if (root is T match) return match;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }

        return null;
    }

    private void UpdateCatalogColumns()
    {
        if (GfxCatalogList is null) return;
        _vm.SetCatalogPanelWidth(GfxCatalogList.ActualWidth);
    }

    private void ApplyLayoutFromSettings()
    {
        var layout = _vm.UiLayout;
        layout.Clamp();

        var workspaceWidth = WorkspaceGrid.ActualWidth > 0 ? WorkspaceGrid.ActualWidth : ActualWidth;

        var leftWidth = layout.ResolveLeftPanelWidth(workspaceWidth, _vm.ShowMapsPanel && !(_mapsCollapsed || layout.MapsCollapsed));
        var rightWidth = layout.ResolveRightPanelWidth(workspaceWidth, _vm.ShowInspectorPanel);
        layout.LeftPanelWidth = leftWidth;
        layout.RightPanelWidth = rightWidth;

        if (!_vm.ShowMapsPanel)
        {
            LeftCol.Width = new GridLength(0);
            LeftCol.MinWidth = 0;
            MapsSplitterCol.Width = new GridLength(0);
            MapsSplitter.Visibility = Visibility.Collapsed;
        }
        else if (_mapsCollapsed || layout.MapsCollapsed)
        {
            LeftCol.MinWidth = 0;
            LeftCol.MaxWidth = MapsCollapsedWidth;
            LeftCol.Width = new GridLength(MapsCollapsedWidth);
            MapsSplitterCol.Width = new GridLength(0);
            MapsSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (!_mapsStartLayoutDone)
            {
                leftWidth = Math.Min(leftWidth, MapsStartColumnWidth);
                layout.LeftPanelWidth = leftWidth;
                if (workspaceWidth > 8)
                    layout.LeftPanelRatio = leftWidth / workspaceWidth;
                _mapsStartLayoutDone = true;
            }

            LeftCol.MinWidth = 120;
            LeftCol.MaxWidth = 480;
            LeftCol.Width = new GridLength(leftWidth);
            MapsSplitterCol.Width = new GridLength(4);
            MapsSplitter.Visibility = Visibility.Visible;
        }

        if (!_inspectorStartLayoutDone && _vm.ShowInspectorPanel)
        {
            rightWidth = Math.Min(rightWidth, InspectorStartWidth);
            layout.RightPanelWidth = rightWidth;
            if (workspaceWidth > 8)
                layout.RightPanelRatio = rightWidth / workspaceWidth;
            _inspectorStartLayoutDone = true;
        }

        RightCol.Width = _vm.ShowInspectorPanel ? new GridLength(rightWidth) : new GridLength(0);
        InspectorSplitter.Visibility = _vm.ShowInspectorPanel ? Visibility.Visible : Visibility.Collapsed;

        var showCategoriesHost = !_catalogFloating && (_vm.ShowCategoriesPanel || _vm.ShowCatalogPanel);
        var bottomWidth = BottomSideBySideGrid.ActualWidth > 0
            ? BottomSideBySideGrid.ActualWidth
            : (LogsDockHost.ActualWidth > 0 ? LogsDockHost.ActualWidth : workspaceWidth);
        var categoriesWidth = layout.ResolveCategoriesWidth(bottomWidth, showCategoriesHost);
        CategoriesCol.Width = categoriesWidth > 0
            ? new GridLength(categoriesWidth)
            : new GridLength(0);
        CategoriesLogsSplitterCol.Width = categoriesWidth > 0 ? new GridLength(4) : new GridLength(0);
        CategoriesPanelHost.Visibility = showCategoriesHost ? Visibility.Visible : Visibility.Collapsed;
        CategoriesSplitter.Visibility = showCategoriesHost ? Visibility.Visible : Visibility.Collapsed;

        var treeCollapsed = _catalogCollapsed || layout.CatalogCollapsed;
        var showTree = _vm.ShowCategoriesPanel && !treeCollapsed;
        CategoriesTreeCol.Width = showTree ? new GridLength(148) : new GridLength(0);
        CategoriesTreeCol.MinWidth = showTree ? 100 : 0;
        CategoriesTreeSplitterCol.Width = showTree ? new GridLength(3) : new GridLength(0);
        FolderTreeView.Visibility = showTree ? Visibility.Visible : Visibility.Collapsed;

        CatalogGrid.Visibility = _vm.ShowCatalogPanel ? Visibility.Visible : Visibility.Collapsed;

        MapToolBar.Visibility = _vm.ShowToolBar ? Visibility.Visible : Visibility.Collapsed;
        MapToolSidebar.Visibility = Visibility.Visible;
        MainStatusBar.Visibility = _vm.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;

        UpdateCollapseCatalogButton();
        UpdateCollapseMapsButton();
        ApplyLogsLayout();
        ScheduleMapListTiles();
        UpdateMapsLibraryButton();
        if (_vm.HasMap)
            ForEachMapWindow(w => w.OnHostSizeChanged());
    }

    private void MapWorkspaceHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MapWorkspaceCanvas is null) return;
        MapWorkspaceCanvas.Width = e.NewSize.Width;
        MapWorkspaceCanvas.Height = e.NewSize.Height;
        if (_vm.HasMap)
            ForEachMapWindow(w => w.OnHostSizeChanged());
    }

    private void WorldWorkspaceHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WorldWorkspaceCanvas is null) return;
        WorldWorkspaceCanvas.Width = e.NewSize.Width;
        WorldWorkspaceCanvas.Height = e.NewSize.Height;
        foreach (var w in _worldWindows.Values)
            w.OnHostSizeChanged();
    }

    private void Host_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyLayoutFromSettings();
        UpdateCatalogColumns();
    }

    private void ResetPanels()
    {
        _catalogCollapsed = false;
        _mapsCollapsed = false;
        _vm.UiLayout.ResetToDefaults();
        _vm.Logs.IsExpanded = false;
        _vm.Logs.PanelHeight = UiLayoutSettings.DefaultLogsPanelHeight;
        ApplyLayoutFromSettings();
        ApplyLogsLayout();
        _vm.PersistUiLayout();
    }

    private void CollapseMaps_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.ShowMapsPanel) return;

        _mapsCollapsed = !_mapsCollapsed;
        _vm.UiLayout.MapsCollapsed = _mapsCollapsed;
        ApplyLayoutFromSettings();
        UpdateCollapseMapsButton();
        _vm.PersistUiLayout();
    }

    private void UpdateCollapseMapsButton()
    {
        if (MapsPanelExpanded is null || MapsPanelCollapsed is null) return;

        var collapsed = _mapsCollapsed || _vm.UiLayout.MapsCollapsed;
        MapsPanelExpanded.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        MapsPanelCollapsed.Visibility = collapsed && _vm.ShowMapsPanel ? Visibility.Visible : Visibility.Collapsed;

        if (CollapseMapsButton is not null)
        {
            CollapseMapsButton.Content = collapsed ? "▸" : "◂";
            CollapseMapsButton.ToolTip = collapsed ? "Mostrar mapas" : "Ocultar mapas";
        }
    }

    private void CollapseCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.ShowCategoriesPanel) return;

        _catalogCollapsed = !_catalogCollapsed;
        _vm.UiLayout.CatalogCollapsed = _catalogCollapsed;
        ApplyLayoutFromSettings();
        _vm.PersistUiLayout();
    }

    private void UndockCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (_catalogFloating && _floatingCatalog is not null)
        {
            _floatingCatalog.Activate();
            return;
        }

        _catalogFloating = true;
        ApplyLayoutFromSettings();
        ForEachMapWindow(w => w.OnHostSizeChanged());

        _floatingCatalog = new FloatingCatalogWindow(_vm)
        {
            Owner = Window.GetWindow(this),
        };
        _floatingCatalog.DockRequested += DockCatalog;
        _floatingCatalog.Show();
        _floatingCatalog.Activate();
    }

    private void DockCatalog()
    {
        if (_floatingCatalog is not null)
        {
            _floatingCatalog.DockRequested -= DockCatalog;
            _floatingCatalog = null;
        }

        if (!_catalogFloating) return;
        _catalogFloating = false;
        ApplyLayoutFromSettings();
        UpdateCatalogColumns();
        ForEachMapWindow(w => w.OnHostSizeChanged());
    }

    private void UpdateCollapseCatalogButton()
    {
        if (CollapseCatalogButton is null) return;
        var treeHidden = _catalogCollapsed || _vm.UiLayout.CatalogCollapsed || !_vm.ShowCategoriesPanel;
        CollapseCatalogButton.Content = treeHidden ? "▸" : "◂";
        CollapseCatalogButton.ToolTip = treeHidden ? "Mostrar árbol de categorías" : "Ocultar árbol de categorías";
        CollapseCatalogButton.Visibility = _vm.ShowCategoriesPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Splitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        var layout = _vm.UiLayout;
        var workspaceWidth = WorkspaceGrid.ActualWidth > 0 ? WorkspaceGrid.ActualWidth : ActualWidth;

        if (LeftCol.Width.Value > MapsCollapsedWidth + 8)
        {
            layout.LeftPanelWidth = LeftCol.Width.Value;
            if (workspaceWidth > 0)
                layout.LeftPanelRatio = LeftCol.Width.Value / workspaceWidth;
            if (_mapsCollapsed)
            {
                _mapsCollapsed = false;
                layout.MapsCollapsed = false;
                UpdateCollapseMapsButton();
            }
        }

        if (RightCol.Width.Value > 0)
        {
            layout.RightPanelWidth = RightCol.Width.Value;
            if (workspaceWidth > 0)
                layout.RightPanelRatio = RightCol.Width.Value / workspaceWidth;
        }

        if (CategoriesCol.Width.Value > 0 && BottomSideBySideGrid.ActualWidth > 0)
            layout.CategoriesPanelRatio = CategoriesCol.Width.Value / BottomSideBySideGrid.ActualWidth;

        layout.Clamp();
        _vm.PersistUiLayout();
    }

    private void LogsOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LogConsoleViewModel.IsExpanded))
        {
            ApplyLogsLayout();
            PersistLogsLayout();
        }
        else if (e.PropertyName == nameof(LogConsoleViewModel.PanelHeight)
                 && LogsContentRow is not null
                 && Math.Abs(LogsContentRow.Height.Value - _vm.Logs.PanelHeight) > 0.5)
        {
            LogsContentRow.Height = new GridLength(_vm.Logs.PanelHeight);
        }
    }

    private void ApplyLogsLayout()
    {
        if (LogsContentRow is null || LogsSplitterRow is null || LogsResizeThumb is null)
            return;

        var logs = _vm.Logs;
        var categoriesHostVisible = _vm.ShowCategoriesPanel || _vm.ShowCatalogPanel;

        // Categorías (+catálogo) y Logs comparten altura
        if (logs.IsExpanded || categoriesHostVisible)
        {
            var h = logs.PanelHeight > 0 ? logs.PanelHeight : UiLayoutSettings.DefaultLogsPanelHeight;
            if (categoriesHostVisible && h < 160)
                h = 160;
            LogsSplitterRow.Height = new GridLength(4);
            LogsContentRow.Height = new GridLength(h);
            LogsResizeThumb.Visibility = Visibility.Visible;
        }
        else
        {
            LogsSplitterRow.Height = new GridLength(0);
            LogsContentRow.Height = new GridLength(UiLayoutSettings.LogsCollapsedHeight);
            LogsResizeThumb.Visibility = Visibility.Collapsed;
        }
    }

    private void PersistLogsLayout()
    {
        _vm.UiLayout.LogsExpanded = _vm.Logs.IsExpanded;
        if (_vm.Logs.IsExpanded && LogsContentRow.Height.Value >= 80)
            _vm.UiLayout.LogsPanelHeight = LogsContentRow.Height.Value;
        _vm.PersistUiLayout();
    }

    private void LogsThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_vm.Logs.IsExpanded && !(_vm.ShowCategoriesPanel || _vm.ShowCatalogPanel))
            return;
        var h = Math.Clamp(_vm.Logs.PanelHeight - e.VerticalChange, 80, 480);
        _vm.Logs.PanelHeight = h;
        LogsContentRow.Height = new GridLength(h);
    }

    private void LogsSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_vm.Logs.IsExpanded) return;
        PersistLogsLayout();
    }

    private void WorldTray_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: WorldViewModel.WorldTrayItemVm item }) return;
        _vm.World.PlaceTrayItem(item.Key);
    }

    public MainViewModel ViewModel => _vm;

    public void SetEmbeddedHost(bool embedded) => _vm.IsEmbeddedHost = embedded;

    public bool TryConfirmClose() => _vm.ConfirmDiscardIfDirty();

    private bool _disposed;

    public void DisposeWorkspace()
    {
        if (_floatingCatalog is not null)
        {
            _floatingCatalog.DockRequested -= DockCatalog;
            _floatingCatalog.Close();
            _floatingCatalog = null;
            _catalogFloating = false;
        }
        if (_disposed) return;
        _disposed = true;
        ThemeService.ThemeChanged -= OnThemeChanged;
        _vm.DocumentOpened -= OnDocumentOpened;
        _vm.DocumentClosed -= OnDocumentClosed;
        _vm.DocumentActivated -= OnDocumentActivated;
        _vm.WorldSessionOpened -= OnWorldSessionOpened;
        _vm.WorldSessionClosed -= OnWorldSessionClosed;
        _vm.WorldSessionActivated -= OnWorldSessionActivated;
        _vm.MapMonsters.RequestFocusPanel -= OnMonstersFocusRequested;
        _vm.Logs.PropertyChanged -= LogsOnPropertyChanged;
        _vm.PropertyChanged -= VmOnPropertyChanged;
        _vm.RequestResetPanels -= ResetPanels;
        _vm.RequestApplyLayout -= ApplyLayoutFromSettings;
        _vm.ScrollCatalogToGfxId -= ScrollCatalogToGfx;
        _vm.RequestFocusLayersPanel -= OnLayersFocusRequested;
        _vm.Dispose();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox)
            return;

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        if (ctrl && e.Key == Key.Z)
        {
            if (shift)
            {
                if (_vm.RedoCommand.CanExecute(null))
                    _vm.RedoCommand.Execute(null);
            }
            else if (_vm.UndoCommand.CanExecute(null))
            {
                _vm.UndoCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Y)
        {
            if (_vm.RedoCommand.CanExecute(null))
                _vm.RedoCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.C)
        {
            if (_vm.CopyCommand.CanExecute(null))
                _vm.CopyCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.V)
        {
            if (_vm.PasteCommand.CanExecute(null))
                _vm.PasteCommand.Execute(null);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.V when !ctrl:
                _vm.Tool = EditorTool.Select;
                e.Handled = true;
                break;
            case Key.R when !ctrl:
                _vm.Tool = EditorTool.RectSelect;
                e.Handled = true;
                break;
            case Key.B when !ctrl:
                _vm.Tool = EditorTool.Paint;
                e.Handled = true;
                break;
            case Key.E when !ctrl:
                _vm.Tool = EditorTool.Erase;
                e.Handled = true;
                break;
            case Key.I when !ctrl:
                _vm.Tool = EditorTool.Eyedropper;
                e.Handled = true;
                break;
            case Key.H when !ctrl:
                _vm.Tool = EditorTool.Pan;
                e.Handled = true;
                break;
            case Key.Space:
                // Keep Space available for map pan (MapViewport tracks Space while focused).
                break;
            case Key.Escape:
                if (_vm.IsPasteArmed)
                {
                    _vm.CancelPasteArmed();
                    e.Handled = true;
                    break;
                }

                if (_vm.HasSelection && _vm.ClearMapSelectionCommand.CanExecute(null))
                {
                    _vm.ClearMapSelectionCommand.Execute(null);
                    e.Handled = true;
                }
                break;
        }
    }

    private async void MapList_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedMapId is not int id) return;
        // Apertura explícita: ir a MAPA (no al editar en MUNDO).
        if (_vm.IsWorldTab)
            _vm.WorkspaceTabIndex = 0;
        await _vm.LoadMapAsync(id);
    }

    private async void MapList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressMapListOpen)
        {
            _suppressMapListOpen = false;
            return;
        }
        if (_vm.IsLoading || _mapListDragStarted) return;
        // En combinado visible: clic selecciona para arrastrar; doble clic abre ventana.
        if (_vm.IsMapCombinedMode && !_vm.IsMapCombinedMinimized) return;
        // En MUNDO: editar en el mosaico no debe abrir ventanas MAPA (solo «Enviar a modo mapa» / doble clic).
        if (_vm.IsWorldTab) return;
        // Sync de SelectedMapId desde un doc world-/mosaic-bound tampoco debe abrir flotante.
        if (_vm.IsSilentBoundDocumentActive) return;
        if (_vm.SelectedMapId is int id && _vm.HasLibrary)
            await _vm.LoadMapAsync(id);
    }

    private void MapList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindMapPickerItem(e.OriginalSource as DependencyObject);
        _contextMenuMapId = item?.MapId;
        if (item is null)
            return;

        // Select without opening (right-click = context menu / Eliminar).
        _suppressMapListOpen = true;
        MapList.SelectedValue = item.MapId;
    }

    private void MapListContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
            return;
        foreach (var obj in menu.Items)
        {
            if (obj is MenuItem mi && mi.Header is string h && h.StartsWith("Eliminar", StringComparison.Ordinal))
                mi.IsEnabled = _contextMenuMapId is > 0;
        }
    }

    private void DeleteLibraryMap_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuMapId is not int mapId || mapId <= 0)
            return;
        _vm.DeleteLibraryMap(mapId);
        _contextMenuMapId = null;
    }

    private void MapList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mapListDragStart = e.GetPosition(null);
        _mapListDragItem = FindMapPickerItem(e.OriginalSource as DependencyObject);
        _mapListDragStarted = false;
    }

    private void MapList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_mapListDragItem is null || e.LeftButton != MouseButtonState.Pressed || _mapListDragStarted)
            return;

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _mapListDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _mapListDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        if (!(_vm.IsMapCombinedMode && !_vm.IsMapCombinedMinimized) &&
            !(_vm.IsWorldTab && _vm.World.World is not null))
            return;

        _mapListDragStarted = true;
        _hoverMapPreviewId = -1;
        MapHoverPopup.IsOpen = false;

        var data = new DataObject(MainViewModel.MapIdDragFormat, _mapListDragItem.MapId);
        DragDrop.DoDragDrop(MapList, data, DragDropEffects.Copy);
        _mapListDragItem = null;
        _mapListDragStarted = false;
    }

    private void MapList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _mapListDragItem = null;
        _mapListDragStarted = false;
    }

    private static MapPickerItemVm? FindMapPickerItem(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: MapPickerItemVm item })
                return item;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private void FolderTree_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not FolderNodeVm node) return;
        _vm.SelectFolderNode(node.Children.Count > 0 ? null : node);
    }

    private void GfxItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (IsFavoriteStarSource(e.OriginalSource as DependencyObject))
            return;

        if (sender is FrameworkElement { DataContext: GfxItemVm item })
            _vm.SelectGfx(item);
    }

    private void GfxFavoriteStar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GfxItemVm item })
            _vm.ToggleFavorite(item);
        e.Handled = true;
    }

    private static bool IsFavoriteStarSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { Tag: "FavoriteStar" })
                return true;
            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void GfxItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GfxItemVm item })
        {
            _vm.SelectGfx(item);
            _vm.ToggleFavorite(item);
            e.Handled = true;
        }
    }

    private void GfxThumb_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GfxItemVm item })
            _vm.EnsureThumbnail(item);
    }

    private async void MapThumb_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MapPickerItemVm item })
            await _vm.EnsureMapThumbnailAsync(item);
    }

    private async void MapListItem_MouseEnter(object sender, MouseEventArgs e)
    {
        try
        {
            if (sender is not Border border || border.DataContext is not MapPickerItemVm item)
                return;

            var mapId = item.MapId;
            _hoverMapPreviewId = mapId;
            MapHoverPreviewId.Text = $"Mapa {mapId}";

            var cached = _vm.TryGetMapHoverPreview(mapId);
            if (cached is not null)
            {
                MapHoverPreviewDims.Text = $"{cached.Width} × {cached.Height} celdas";
                MapHoverPreviewDims.Visibility = Visibility.Visible;
                MapHoverPreviewImage.Source = cached.Image;
                MapHoverLoading.Visibility = Visibility.Collapsed;
            }
            else
            {
                MapHoverPreviewDims.Visibility = Visibility.Collapsed;
                MapHoverPreviewImage.Source = null;
                MapHoverLoading.Text = "Cargando…";
                MapHoverLoading.Visibility = Visibility.Visible;
            }

            MapHoverPopup.PlacementTarget = border;
            MapHoverPopup.IsOpen = true;

            if (cached is not null)
                return;

            var preview = await _vm.GetMapHoverPreviewAsync(mapId);
            if (_hoverMapPreviewId != mapId)
                return;

            if (preview is null)
            {
                MapHoverLoading.Text = "Sin vista previa";
                MapHoverLoading.Visibility = Visibility.Visible;
                return;
            }

            MapHoverPreviewDims.Text = $"{preview.Width} × {preview.Height} celdas";
            MapHoverPreviewDims.Visibility = Visibility.Visible;
            MapHoverPreviewImage.Source = preview.Image;
            MapHoverLoading.Visibility = Visibility.Collapsed;

            if (!item.HasThumbnail)
            {
                item.Thumbnail = preview.Image;
                item.IsLoading = false;
            }
        }
        catch
        {
            MapHoverLoading.Text = "Sin vista previa";
            MapHoverLoading.Visibility = Visibility.Visible;
        }
    }

    private void MapListItem_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverMapPreviewId = -1;
        MapHoverPopup.IsOpen = false;
        MapHoverLoading.Text = "Cargando…";
    }

    private void GfxItem_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not GfxItemVm item)
            return;

        _gfxHoverPopup ??= new CatalogHoverPopup(GfxHoverPopup);
        if (!_gfxHoverPopup.ShouldBind(item))
            return;

        _vm.EnsureThumbnail(item);
        HoverPreviewImage.Source = _vm.GetCatalogHoverPreview(item);
        HoverPreviewId.Text = $"GfxID {item.Id}";
        var dims = _vm.FormatCatalogHoverDetails(item);
        HoverPreviewDims.Text = dims;
        HoverPreviewDims.Visibility = string.IsNullOrEmpty(dims) ? Visibility.Collapsed : Visibility.Visible;
        GfxHoverPopup.PlacementTarget = border;
        _gfxHoverPopup.Show();
    }

    private void GfxItem_MouseLeave(object sender, MouseEventArgs e)
    {
        _gfxHoverPopup?.ScheduleClose();
    }

    private void ReplaceGfx_Click(object sender, RoutedEventArgs e) =>
        OpenReplaceGfxDialog(preferWholeMap: false);

    private void ReplaceAllFocusGfx_Click(object sender, RoutedEventArgs e) =>
        OpenReplaceGfxDialog(preferWholeMap: true);

    private void OpenReplaceGfxDialog(bool preferWholeMap)
    {
        if (_vm.IsMapCombinedMode && preferWholeMap)
        {
            if (_vm.FocusGfxId is null && _vm.SelectedGfxId is null)
            {
                MessageBox.Show(
                    "Selecciona una celda con un objeto, o elige un GFX en el catálogo.",
                    "Reemplazar todos");
                return;
            }

            var combinedDlg = new ReplaceGfxWindow(
                UiDisplayLabels.LayerTarget(_vm.PaintLayer),
                suggestedFind: _vm.FocusGfxId ?? _vm.SelectedGfxId,
                brushRotation: _vm.BrushRotation,
                brushFlip: _vm.BrushFlip,
                activeLayer: _vm.PaintLayer,
                preferWholeMap: true) { Owner = Window.GetWindow(this) };
            if (combinedDlg.ShowDialog() != true) return;

            var mmCount = _vm.CountReplaceFocusAcrossCombinedMaps(
                combinedDlg.FindId,
                combinedDlg.TargetLayers);
            if (mmCount == 0)
            {
                MessageBox.Show("Ninguna instancia coincide en los mapas seleccionados.", "Reemplazar GFX");
                return;
            }

            if (MessageBox.Show(
                    $"{mmCount} instancias serán modificadas en los mapas con borde amarillo.\n\n¿Aplicar?",
                    "Reemplazar GFX",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            _vm.ApplyReplaceFocusAcrossCombinedMaps(
                combinedDlg.FindId,
                combinedDlg.ReplaceId,
                combinedDlg.TargetLayers,
                combinedDlg.ForceRotation,
                combinedDlg.ForceFlip);
            return;
        }

        if (_vm.World.IsMultiMapEditMode)
        {
            if (_vm.MultiMap.Selection.Count == 0)
            {
                MessageBox.Show("Selecciona celdas en multimap primero.", "Reemplazar GFX");
                return;
            }

            var mmDlg = new ReplaceGfxWindow(
                UiDisplayLabels.LayerTarget(_vm.PaintLayer),
                suggestedFind: _vm.FocusGfxId ?? _vm.SelectedGfxId,
                brushRotation: _vm.BrushRotation,
                brushFlip: _vm.BrushFlip,
                activeLayer: _vm.PaintLayer,
                preferWholeMap: false) { Owner = Window.GetWindow(this) };
            if (mmDlg.ShowDialog() != true) return;
            // Multimap path keeps selection-scoped replace on active layer for now.
            var mmCount = _vm.MultiMap.CountReplace(mmDlg.FindId, _vm.PaintLayer);
            if (mmCount == 0)
            {
                MessageBox.Show("Ninguna celda coincide.", "Reemplazar GFX");
                return;
            }

            if (MessageBox.Show($"{mmCount} celdas serán modificadas.\n\n¿Aplicar?", "Reemplazar GFX",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
            _vm.ApplyMultiMapReplace(mmDlg.FindId, mmDlg.ReplaceId);
            return;
        }

        if (_vm.CurrentMap is null)
        {
            MessageBox.Show("Abre un mapa primero.", "Reemplazar GFX");
            return;
        }

        if (preferWholeMap && _vm.FocusGfxId is null && _vm.SelectedGfxId is null)
        {
            MessageBox.Show(
                "Selecciona una celda que tenga un objeto (capa Suelo / Capa 1 / Capa 2),\n" +
                "o elige un GFX en el catálogo.",
                "Reemplazar todos");
            return;
        }

        var dlg = new ReplaceGfxWindow(
            UiDisplayLabels.LayerTarget(_vm.PaintLayer),
            suggestedFind: _vm.FocusGfxId ?? _vm.SelectedGfxId,
            brushRotation: _vm.BrushRotation,
            brushFlip: _vm.BrushFlip,
            activeLayer: _vm.PaintLayer,
            preferWholeMap: preferWholeMap) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        if (!dlg.WholeMap && !_vm.HasSelection)
        {
            MessageBox.Show("Selecciona celdas primero, o elige «Todo el mapa».", "Reemplazar GFX");
            return;
        }

        var count = _vm.CountReplaceGfx(dlg.FindId, dlg.ReplaceId, dlg.WholeMap, dlg.TargetLayers);
        if (count == 0)
        {
            MessageBox.Show("Ninguna instancia coincide con esos criterios.", "Reemplazar GFX");
            return;
        }

        var scope = dlg.WholeMap ? "todo el mapa" : "la selección";
        if (MessageBox.Show($"{count} instancias serán modificadas en {scope}.\n\n¿Aplicar?", "Reemplazar GFX",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        _vm.ApplyReplace(
            dlg.FindId,
            dlg.ReplaceId,
            dlg.WholeMap,
            dlg.TargetLayers,
            dlg.ForceRotation,
            dlg.ForceFlip);
    }

    private void ApplyToSelection_Click(object sender, RoutedEventArgs e) =>
        _vm.ApplyBrushToSelectionCommand.Execute(null);

    private async void RecentProject_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Header: string path })
            await _vm.OpenRecentProjectAsync(path);
    }

    private void VmOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.HighlightedInspectorLayer)
            or nameof(MainViewModel.IsInspectorGroundHighlighted)
            or nameof(MainViewModel.IsInspectorObject1Highlighted)
            or nameof(MainViewModel.IsInspectorObject2Highlighted))
        {
            UpdateInspectorHighlights();
        }

        if (e.PropertyName is nameof(MainViewModel.ShowMapsPanel)
            or nameof(MainViewModel.ShowInspectorPanel)
            or nameof(MainViewModel.ShowCatalogPanel)
            or nameof(MainViewModel.ShowCategoriesPanel)
            or nameof(MainViewModel.ShowBrushPanel)
            or nameof(MainViewModel.ShowToolBar)
            or nameof(MainViewModel.ShowStatusBar))
        {
            ApplyLayoutFromSettings();
        }

        if (e.PropertyName is nameof(MainViewModel.ShowCombinedMinimizedBar)
            or nameof(MainViewModel.IsMapCombinedMode)
            or nameof(MainViewModel.IsMapCombinedMinimized))
        {
            RefreshMapTaskbar();
            if (_vm.IsMapCombinedMode && !_vm.IsMapCombinedMinimized)
                _vm.ScheduleCombinedViewportFit();
        }
    }

    private void UpdateInspectorHighlights()
    {
        InspectorGroundBorder.BorderThickness = new Thickness(_vm.IsInspectorGroundHighlighted ? 3 : 2);
        InspectorObject1Border.BorderThickness = new Thickness(_vm.IsInspectorObject1Highlighted ? 3 : 2);
        InspectorObject2Border.BorderThickness = new Thickness(_vm.IsInspectorObject2Highlighted ? 3 : 2);
    }

    private void ScrollCatalogToGfx(int gfxId)
    {
        // Ensure categories/catalog host is visible and collapsed tree is expanded.
        _catalogCollapsed = false;
        _vm.UiLayout.CatalogCollapsed = false;
        ApplyLayoutFromSettings();

        Dispatcher.BeginInvoke(() =>
        {
            BringSelectedFolderIntoView();

            for (var rowIndex = 0; rowIndex < _vm.VisibleGfxRows.Count; rowIndex++)
            {
                var row = _vm.VisibleGfxRows[rowIndex];
                GfxItemVm? hit = null;
                foreach (var item in row.Items)
                {
                    if (item.Id != gfxId) continue;
                    hit = item;
                    break;
                }

                if (hit is null) continue;

                GfxCatalogList.SelectedIndex = rowIndex;
                GfxCatalogList.ScrollIntoView(row);
                _vm.SelectGfx(hit);
                hit.IsSelected = true;
                return;
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void BringSelectedFolderIntoView()
    {
        if (FolderTreeView is null) return;
        var selected = FindSelectedFolderNode(_vm.FolderTree);
        if (selected is null) return;

        var container = FindTreeViewItem(FolderTreeView, selected);
        container?.BringIntoView();
    }

    private static FolderNodeVm? FindSelectedFolderNode(IEnumerable<FolderNodeVm> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsSelected) return node;
            var child = FindSelectedFolderNode(node.Children);
            if (child is not null) return child;
        }

        return null;
    }

    private static TreeViewItem? FindTreeViewItem(ItemsControl parent, object item)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem direct)
            return direct;

        foreach (var childObj in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(childObj) is not TreeViewItem childItem)
                continue;

            childItem.IsExpanded = true;
            childItem.UpdateLayout();
            var found = FindTreeViewItem(childItem, item);
            if (found is not null)
                return found;
        }

        return null;
    }

    private void InspectorGround_Click(object sender, MouseButtonEventArgs e) =>
        _vm.SelectInspectorGroundCommand.Execute(null);

    private void InspectorObject1_Click(object sender, MouseButtonEventArgs e) =>
        _vm.SelectInspectorObject1Command.Execute(null);

    private void InspectorObject2_Click(object sender, MouseButtonEventArgs e) =>
        _vm.SelectInspectorObject2Command.Execute(null);
}
