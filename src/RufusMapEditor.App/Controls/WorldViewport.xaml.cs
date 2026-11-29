using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Domain.World;
using RufusMapEditor.LegacyCompatibility.World;
using RufusMapEditor.Rendering;

namespace RufusMapEditor.App.Controls;

public partial class WorldViewport : UserControl
{
    private readonly ViewportCamera _camera = new();
    private WorldViewModel? _vm;
    private bool _panning;
    private bool _draggingMap;
    private bool _marquee;
    private bool _pendingAddMap;
    private bool _viewPanPending;
    private int _pendingAddMapX;
    private int _pendingAddMapY;
    private Point _panLast;
    private Point _marqueeStart;
    private Point _leftPressPos;
    private string? _dragKey;
    private string? _hoveredMapKey;
    private Point _mapPressPos;
    private bool _mapDragMoved;
    private (int X, int Y)? _dragTargetCell;
    private bool _spaceDown;
    private bool _editStroking;
    private bool _editErasing;
    private bool _editRectDragging;
    private bool _combinedSelectPending;
    private WorldCellHit? _combinedPendingCell;
    private bool _combinedAltMapPending;
    private string? _combinedAltMapKey;
    private bool _movePending;
    private bool _movingSelection;
    private int? _moveGrabCellId;
    private string? _moveDocKey;
    private Point _strokeOriginViewport;
    private bool _strokeDragArmed;
    private double _contentOffsetX;
    private double _contentOffsetY;
    private const double ContentPadding = 80;
    private const double PanDragThreshold = 4;
    private const string DragPreviewTag = "DragPreview";
    private const string MapCloseBtnTag = "MapCloseBtn";
    private const string MapEditBtnTag = "MapEditBtn";
    private const string MapFinishEditBtnTag = "MapFinishEditBtn";
    private const double GridChromeBtnSize = 18;
    private const double GridChromeGap = 4;
    private const string GridLineChromeTag = "GridLineChrome";
    private const double MapCloseBtnSize = 22;
    private const double MapEditBtnSize = 22;
    private const double MapCloseBtnMargin = 6;

    /// <summary>Only the MAPA combinado viewport. World floating windows must stay independent.</summary>
    public bool IsCombinedMapsSurface { get; set; }

    private bool IsCombinedMapsInteraction =>
        IsCombinedMapsSurface && _vm?.EditorHost?.IsMapCombinedMode == true;

    private static readonly SolidColorBrush SelectionStroke = new(Color.FromArgb(255, 255, 200, 40));
    // Stroke-only selection — do not wash/dim the thumbnail.
    private static readonly SolidColorBrush SelectionFill = new(Color.FromArgb(0, 0, 0, 0));
    private static readonly SolidColorBrush MarqueeStroke = new(Color.FromArgb(200, 100, 180, 255));
    private static readonly SolidColorBrush MarqueeFill = new(Color.FromArgb(30, 100, 180, 255));
    private static readonly SolidColorBrush CellHoverFill = new(Color.FromArgb(60, 64, 160, 255));
    private static readonly SolidColorBrush CellHoverStroke = new(Color.FromArgb(220, 80, 180, 255));
    private static readonly SolidColorBrush DragPreviewFill = new(Color.FromArgb(50, 64, 160, 255));
    private static readonly SolidColorBrush DragSwapFill = new(Color.FromArgb(50, 255, 160, 40));
    private static readonly SolidColorBrush DragInvalidFill = new(Color.FromArgb(40, 255, 80, 80));
    private static readonly SolidColorBrush DragSwapStroke = new(Color.FromArgb(240, 255, 180, 40));
    private static readonly SolidColorBrush DragInvalidStroke = new(Color.FromArgb(240, 255, 90, 90));
    private static readonly SolidColorBrush MoveValidFill = new(Color.FromArgb(90, 70, 200, 120));
    private static readonly SolidColorBrush MoveValidStroke = new(Color.FromArgb(230, 80, 220, 140));
    private static readonly SolidColorBrush MoveOutsideFill = new(Color.FromArgb(110, 220, 50, 50));
    private static readonly SolidColorBrush MoveOutsideStroke = new(Color.FromArgb(255, 255, 70, 70));
    private static readonly SolidColorBrush GfxBoundsStroke = new(Color.FromArgb(255, 255, 255, 255));

    static WorldViewport()
    {
        SelectionStroke.Freeze();
        SelectionFill.Freeze();
        MarqueeStroke.Freeze();
        MarqueeFill.Freeze();
        CellHoverFill.Freeze();
        CellHoverStroke.Freeze();
        DragPreviewFill.Freeze();
        DragSwapFill.Freeze();
        DragInvalidFill.Freeze();
        DragSwapStroke.Freeze();
        DragInvalidStroke.Freeze();
        MoveValidFill.Freeze();
        MoveValidStroke.Freeze();
        MoveOutsideFill.Freeze();
        MoveOutsideStroke.Freeze();
        GfxBoundsStroke.Freeze();
    }

    public WorldViewport()
    {
        InitializeComponent();
        _visibleRefresh.Tick += (_, _) => { _visibleRefresh.Stop(); RedrawAll(); };
        Focusable = true;
        AllowDrop = true;
        DragOver += Viewport_DragOver;
        Drop += Viewport_Drop;
        DataContextChanged += (_, _) => BindVm(DataContext as WorldViewModel);
        SizeChanged += (_, _) =>
        {
            _camera.SetViewportSize(ActualWidth, ActualHeight);
            ApplyTransform();
        };
        Loaded += (_, _) =>
        {
            _camera.SetViewportSize(ActualWidth, ActualHeight);
            RestoreCameraFromWorld();
            ApplyTransform();
            RedrawAll();
        };
        LostMouseCapture += (_, _) => CancelPointerStroke(finish: true);
    }

    private void BindVm(WorldViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.RequestRedraw -= RedrawAll;
            _vm.RequestFitAll -= FitAll;
            _vm.RequestFitSelection -= FitSelection;
            _vm.WorldChanged -= OnWorldChanged;
            _vm.RequestOverlayRedraw -= RedrawMultiMapOverlays;
        }

        _residentMapImages.Clear();ContentCanvas.Children.Clear();
        ResetWorldTriggerSession();
        _vm = vm;
        if (_vm is not null)
        {
            _vm.RequestRedraw += RedrawAll;
            _vm.RequestFitAll += FitAll;
            _vm.RequestFitSelection += FitSelection;
            _vm.WorldChanged += OnWorldChanged;
            _vm.RequestOverlayRedraw += RedrawMultiMapOverlays;
            RestoreCameraFromWorld();
            RedrawAll();
        }
    }

    private void OnWorldChanged()
    {
        RestoreCameraFromWorld();
        RedrawAll();
    }

    private void RestoreCameraFromWorld()
    {
        if (_vm?.World is null) return;
        var view = _vm.World.View;
        _camera.SetZoom(view.Zoom);
        _camera.SetPan(view.PanX, view.PanY);
    }

    private void PersistCameraToWorld()
    {
        if (_vm?.World is null) return;
        _vm.World.View.Zoom = _camera.Zoom;
        _vm.World.View.PanX = _camera.OffsetX;
        _vm.World.View.PanY = _camera.OffsetY;
        _vm.MarkDirtyFromView();
    }

    /// <summary>When true, encajar pone el mosaico a los bordes del viewport (maximizar).</summary>
    private bool _fillToEdges;

    public void SetFillToEdges(bool fill)
    {
        _fillToEdges = fill;
        FitAll();
    }

    public void FitAll()
    {
        ComputeContentBounds(out _, out _, out var w, out var h);
        _camera.SetContentSize(w, h);
        _camera.SetViewportSize(ActualWidth, ActualHeight);
        _camera.FitToViewport(padding: _fillToEdges ? 0 : 24);
        ApplyTransform();
        PersistCameraToWorld();
        RedrawOverlays();
    }

    /// <summary>Zoom to the selected (or first placed) map so in-world edit feels like MAPA.</summary>
    public void FitSelection()
    {
        if (_vm?.World is null) return;
        var mosaic = _vm.MosaicMode || _vm.IsMultiMapEditMode;
        var keys = _vm.SelectedKeys.Count > 0
            ? _vm.SelectedKeys
            : _vm.World.Placements.Select(p => p.DocumentKey).Take(1).ToHashSet(StringComparer.Ordinal);

        var any = false;
        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        foreach (var key in keys)
        {
            var placement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == key);
            if (placement is null || !_vm.World.Documents.TryGetValue(key, out var entry))
                continue;
            var (rx, ry, w, h) = _vm.GetSelectionRect(placement, entry.Document, mosaic);
            if (!any)
            {
                minX = rx;
                minY = ry;
                maxX = rx + w;
                maxY = ry + h;
                any = true;
            }
            else
            {
                minX = Math.Min(minX, rx);
                minY = Math.Min(minY, ry);
                maxX = Math.Max(maxX, rx + w);
                maxY = Math.Max(maxY, ry + h);
            }
        }

        if (!any)
        {
            FitAll();
            return;
        }

        var pad = 40.0;
        var cw = maxX - minX + pad * 2;
        var ch = maxY - minY + pad * 2;
        _contentOffsetX = minX - pad;
        _contentOffsetY = minY - pad;
        ContentCanvas.Width = cw;
        ContentCanvas.Height = ch;
        OverlayCanvas.Width = cw;
        OverlayCanvas.Height = ch;
        _camera.SetContentSize(cw, ch);
        _camera.SetViewportSize(ActualWidth, ActualHeight);
        _camera.FitToViewport(padding: 16);
        ApplyTransform();
        PersistCameraToWorld();
        RedrawAll();
        UpdateMapChromeButtons();
    }

    private void ComputeContentBounds(out double minX, out double minY, out double width, out double height)
    {
        minX = 0;
        minY = 0;
        width = 800;
        height = 600;
        if (_vm?.World is null) return;

        var mosaic = _vm.MosaicMode;
        var any = false;
        var boundsMinX = 0.0;
        var boundsMinY = 0.0;
        var maxX = 0.0;
        var maxY = 0.0;

        void IncludeRect(double rx, double ry, double w, double h)
        {
            if (!any)
            {
                boundsMinX = rx;
                boundsMinY = ry;
                maxX = rx + w;
                maxY = ry + h;
                any = true;
            }
            else
            {
                boundsMinX = Math.Min(boundsMinX, rx);
                boundsMinY = Math.Min(boundsMinY, ry);
                maxX = Math.Max(maxX, rx + w);
                maxY = Math.Max(maxY, ry + h);
            }
        }

        foreach (var (p, entry) in _vm.EnumeratePlaced())
        {
            var (rx, ry, w, h) = _vm.GetSelectionRect(p, entry.Document, mosaic);
            IncludeRect(rx, ry, w, h);
        }

        if (_vm.IsScratchCombined)
        {
            // Solo casillas "+" vecinas — no toda la cuadrícula (evita desplazar el mosaico a la izquierda).
            foreach (var (gx, gy) in _vm.EnumerateCombinedAddSlots())
            {
                var (rx, ry, w, h) = WorldGeometry.GetSlotRect(gx, gy, mosaic);
                IncludeRect(rx, ry, w, h);
            }
        }
        else if (_vm.World.HasGrid)
        {
            // Mosaic: fit to placed maps + adjacent empties (not the full BD bounding box of holes).
            var occupied = _vm.World.Placements.Select(p => (p.WorldX, p.WorldY)).ToHashSet();
            var slots = mosaic
                ? EnumerateAdjacentEmptySlots(_vm.World, occupied).Concat(occupied)
                : WorldGeometry.EnumerateGridCells(_vm.World);
            foreach (var (gx, gy) in slots)
            {
                var (rx, ry, w, h) = WorldGeometry.GetSlotRect(gx, gy, mosaic);
                IncludeRect(rx, ry, w, h);
            }
        }

        if (!any) return;
        minX = boundsMinX;
        minY = boundsMinY;
        var pad = _fillToEdges ? 0 : ContentPadding;
        _contentOffsetX = minX - pad;
        _contentOffsetY = minY - pad;
        width = maxX - minX + pad * 2;
        height = maxY - minY + pad * 2;
    }

    private readonly Dictionary<string, Image> _residentMapImages = new(StringComparer.Ordinal);
    private bool _redrawingWorld;
    private readonly System.Windows.Threading.DispatcherTimer _visibleRefresh = new() { Interval = TimeSpan.FromMilliseconds(80) };

    private bool IsMapVisible(double x, double y, double w, double h) =>
        (x + w) * _camera.Zoom + _camera.OffsetX >= -160 &&
        (y + h) * _camera.Zoom + _camera.OffsetY >= -160 &&
        x * _camera.Zoom + _camera.OffsetX <= ActualWidth + 160 &&
        y * _camera.Zoom + _camera.OffsetY <= ActualHeight + 160;

    private void RedrawAll()
    {
        if (_redrawingWorld) return;
        _redrawingWorld = true;
        try
        {
        // Keep visible image controls resident; only refresh their sources/positions.
        foreach (var child in ContentCanvas.Children.OfType<UIElement>().Where(c => c is not Image).ToArray()) ContentCanvas.Children.Remove(child);
        var retainedImages = new HashSet<string>(StringComparer.Ordinal);
        OverlayCanvas.Children.Clear();
        if (_vm?.World is null) return;

        var prevOx = _contentOffsetX;
        var prevOy = _contentOffsetY;
        ComputeContentBounds(out _, out _, out var cw, out var ch);
        // Si el origen del contenido se mueve (casillas +), compensar el pan para no saltar la vista.
        var dOx = _contentOffsetX - prevOx;
        var dOy = _contentOffsetY - prevOy;
        if (Math.Abs(dOx) > 0.01 || Math.Abs(dOy) > 0.01)
        {
            _camera.SetPan(_camera.OffsetX + dOx * _camera.Zoom, _camera.OffsetY + dOy * _camera.Zoom);
            PersistCameraToWorld();
            ApplyTransform();
        }

        _camera.SetContentSize(cw, ch);
        ContentCanvas.Width = cw;
        ContentCanvas.Height = ch;
        OverlayCanvas.Width = cw;
        OverlayCanvas.Height = ch;

        var mosaic = _vm.MosaicMode || _vm.IsMultiMapEditMode;
        var prominentInfo = _vm.ShowInfoOverlay;
        var renderOpts = _vm.IsMultiMapEditMode ? _vm.EditorHost?.GetMapRenderOptions() : null;

        if (_vm.World.HasGrid && !_vm.IsMultiMapEditMode)
        {
            var occupied = _vm.World.Placements.Select(p => (p.WorldX, p.WorldY)).ToHashSet();
            // Mosaic: only empty neighbors of placed maps (island shape), not the full BB of holes.
            var emptySlots = mosaic
                ? EnumerateAdjacentEmptySlots(_vm.World, occupied)
                : WorldGeometry.EnumerateGridCells(_vm.World);
            foreach (var (gx, gy) in emptySlots)
            {
                if (occupied.Contains((gx, gy))) continue;
                var slot = WorldGeometry.GetSlotRect(gx, gy, mosaic);
                if (!IsMapVisible(slot.X-_contentOffsetX, slot.Y-_contentOffsetY,slot.Width,slot.Height)) continue;
                DrawEmptyGridSlot(gx, gy, mosaic, prominentInfo);
            }
        }

        var editableKeys = _vm.IsMultiMapEditMode ? _vm.MultiMap.EditableKeys : null;
        foreach (var (p, entry) in _vm.EnumerateAllPlaced())
        {
            var (rx, ry, w, h) = _vm.GetSelectionRect(p, entry.Document, mosaic);
            var left = rx - _contentOffsetX;
            var top = ry - _contentOffsetY;
            if (!IsMapVisible(left, top, w, h)) continue;

            // Non-editable maps stay visible but dimmed so "what am I editing?" is obvious.
            var isEditable = editableKeys is null || editableKeys.Contains(entry.Key);
            retainedImages.Add(entry.Key);
            if (!_residentMapImages.TryGetValue(entry.Key, out var img))
            {
                img = new Image(); _residentMapImages[entry.Key] = img; ContentCanvas.Children.Add(img);
            }
            img.Width=w;img.Height=h;img.Stretch=Stretch.Fill;img.SnapsToDevicePixels=true;img.Tag=entry.Key;img.Opacity=isEditable?1.0:0.42;
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.LowQuality);
            var thumb = _vm.GetThumbnail(entry.Key, renderOpts, _camera.Zoom < .4 ? 256 : 640);
            if (thumb is not null)
                img.Source = _vm.IsMultiMapEditMode ? PrepareScene20GridPreview(entry.Document, thumb) : thumb;

            Canvas.SetLeft(img, left);
            Canvas.SetTop(img, top);

            DrawPlacedMapChrome(p, entry, left, top, w, h);

            var labelX = entry.Document.WorldCoordinatesSet ? entry.Document.WorldX : p.WorldX;
            var labelY = entry.Document.WorldCoordinatesSet ? entry.Document.WorldY : p.WorldY;
            DrawMapInfoLabel(
                left, top, w, h,
                $"{entry.Document.Id}\n({labelX},{labelY})",
                prominentInfo);
        }

        foreach(var key in _residentMapImages.Keys.Where(k=>!retainedImages.Contains(k)).ToArray())
        { ContentCanvas.Children.Remove(_residentMapImages[key]);_residentMapImages.Remove(key); }
        RedrawOverlays();
        DrawWorldTriggers();
        DrawWorldScene20Selection();
        if (_vm.IsMultiMapEditMode)
            RedrawMultiMapOverlays();
        else if (_draggingMap)
            RedrawDragPreview();
        UpdateGridChrome();
        } finally { _redrawingWorld = false; }
    }

    private void DrawPlacedMapChrome(
        WorldMapPlacement p,
        WorldMapEntry entry,
        double left,
        double top,
        double w,
        double h)
    {
        if (_vm is null) return;
        var selected = _vm.SelectedKeys.Contains(entry.Key);
        // En MUNDO normal la selección la pinta RedrawOverlays; aquí solo multi-mapa / bordes.
        if (!_vm.IsMultiMapEditMode)
            return;
        if (!(_vm.ShowMapBounds || _vm.ShowSeams || selected))
            return;

        var seam = _vm.ShowSeams && !selected;
        var zoom = Math.Max(_camera.Zoom, 0.1);
        var border = new Rectangle
        {
            Width = w,
            Height = h,
            Stroke = selected
                ? SelectionStroke
                : seam
                    ? new SolidColorBrush(Color.FromArgb(180, 255, 140, 40))
                    : new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
            StrokeDashArray = seam ? [4.0 / zoom, 3.0 / zoom] : null,
            StrokeThickness = (selected ? 3.5 : seam ? 1.5 : 1) / zoom,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(border, left);
        Canvas.SetTop(border, top);
        OverlayCanvas.Children.Add(border);
    }

    private static IEnumerable<(int X, int Y)> EnumerateAdjacentEmptySlots(
        WorldDocument world,
        HashSet<(int X, int Y)> occupied)
    {
        if (occupied.Count == 0)
            yield break;

        var seen = new HashSet<(int X, int Y)>();
        foreach (var (ox, oy) in occupied)
        {
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                var x = ox + dx;
                var y = oy + dy;
                if (occupied.Contains((x, y)) || !seen.Add((x, y)))
                    continue;
                if (world.HasGrid && !WorldGeometry.IsInGrid(world, x, y))
                    continue;
                yield return (x, y);
            }
        }
    }

    private void DrawEmptyGridSlot(int gx, int gy, bool mosaic, bool prominentInfo)
    {
        var (rx, ry, w, h) = WorldGeometry.GetSlotRect(gx, gy, mosaic);
        var left = rx - _contentOffsetX;
        var top = ry - _contentOffsetY;

        var slot = new Rectangle
        {
            Width = w,
            Height = h,
            Fill = ThemeService.GetBrush("PreviewEmpty"),
            Stroke = ThemeService.GetBrush("PreviewEmptyBorder"),
            StrokeThickness = 1 / Math.Max(_camera.Zoom, 0.1),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(slot, left);
        Canvas.SetTop(slot, top);
        ContentCanvas.Children.Add(slot);

        // Empty slots stay discreet (corner only); large centered labels are for placed maps.
        DrawMapInfoLabel(left, top, w, h, $"{gx}, {gy}", prominent: false);
    }

    /// <summary>
    /// Prominent (checkbox on): large centered ID/coords. Off: small label on the top-left edge.
    /// </summary>
    private void DrawMapInfoLabel(double left, double top, double w, double h, string text, bool prominent)
    {
        var zoom = Math.Max(_camera.Zoom, 0.05);
        if (zoom < 0.08) return;

        if (prominent)
        {
            var fontSize = Math.Clamp(28.0 / zoom, 16, Math.Min(72, h * 0.32));
            var label = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Consolas"),
                FontSize = fontSize,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 4,
                    ShadowDepth = 0,
                    Opacity = 0.85,
                },
                IsHitTestVisible = false,
            };
            // No full-tile dark panel — map stays full color; ID stays readable via shadow.
            var panel = new Border
            {
                Width = w,
                Height = h,
                Background = Brushes.Transparent,
                Child = label,
                IsHitTestVisible = false,
            };
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            Canvas.SetLeft(panel, left);
            Canvas.SetTop(panel, top);
            OverlayCanvas.Children.Add(panel);
            return;
        }

        var smallSize = Math.Clamp(10.0 / zoom, 8, 13);
        var chip = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(3, 1, 3, 1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text.Replace('\n', ' '),
                Foreground = new SolidColorBrush(Color.FromArgb(220, 230, 230, 230)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = smallSize,
                IsHitTestVisible = false,
            },
        };
        var inset = 4 / zoom;
        Canvas.SetLeft(chip, left + inset);
        Canvas.SetTop(chip, top + inset);
        OverlayCanvas.Children.Add(chip);
    }

    private long _lastStrokeOverlayTick;

    /// <summary>Throttle overlay rebuild while dragging a stroke (~30 fps) to keep paint fluid.</summary>
    private void RedrawMultiMapOverlaysThrottled()
    {
        var now = Environment.TickCount64;
        if (now - _lastStrokeOverlayTick < 33)
            return;
        _lastStrokeOverlayTick = now;
        RedrawMultiMapOverlays();
    }

    private void RedrawMultiMapOverlays()
    {
        if (_vm is null || !_vm.IsMultiMapEditMode) return;
        var host = _vm.EditorHost;
        if (host is null) return;

        // Must clear first: hover/paint-target diamonds used to accumulate into a pink trail.
        OverlayCanvas.Children.Clear();

        const bool mosaic = true;
        var mm = _vm.MultiMap;

        foreach (var (p, entry) in _vm.EnumerateAllPlaced())
        {
            var (rx, ry, w, h) = WorldGeometry.GetMapRect(p.WorldX, p.WorldY, entry.Document, mosaic);
            var left = rx - _contentOffsetX;
            var top = ry - _contentOffsetY;
            DrawPlacedMapChrome(p, entry, left, top, w, h);

            if (_vm.ShowMapIds && _camera.Zoom >= 0.2)
            {
                var label = new TextBlock
                {
                    Text = $"Map {entry.Document.Id}",
                    Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    Padding = new Thickness(4, 2, 4, 2),
                };
                Canvas.SetLeft(label, left + 4);
                Canvas.SetTop(label, top + 4);
                OverlayCanvas.Children.Add(label);
            }

            if (!mm.EditableKeys.Contains(entry.Key)) continue;
            // Skip off-screen editable maps — avoids building geometry for the whole island.
            if (!IsContentRectVisible(left, top, w, h)) continue;
            var tester = mm.GetHitTester(entry.Key);
            if (tester is null) continue;
            var ox = left;
            var oy = top;

            // Grid / cell-ids only when zoomed in enough — batched into few Path elements.
            if (host.ShowGrid && _camera.Zoom >= 0.35)
                DrawMapGridBatched(tester, ox, oy);

            DrawMultiMapCellModeMarkers(host, tester, entry.Document, ox, oy);

            if (host.ShowMapExportLimit)
                DrawMultiMapExportLimit(w, h, ox, oy);

            if (host.ShowCellIds && host.ShowCellIdsEffective)
                DrawMapCellIds(tester, ox, oy);
            FixedClientViewportGuide.Draw(OverlayCanvas, entry.Document,
                new Rect(ox, oy, w, h), _camera.Zoom, playablePreview: true);
        }

        if (host.Tool is not (EditorTool.Paint or EditorTool.Erase))
        {
            foreach (var sel in mm.Selection)
            {
                var tester = mm.GetHitTester(sel.DocumentKey);
                if (tester?.TryGetCellCornersInHitSpace(sel.CellId, out var corners) != true) continue;
                var placement = _vm.World!.Placements.FirstOrDefault(x => x.DocumentKey == sel.DocumentKey);
                if (placement is null) continue;
                var doc = mm.GetDocument(sel.DocumentKey)!;
                var (rx, ry, _, _) = WorldGeometry.GetMapRect(placement.WorldX, placement.WorldY, doc, mosaic);
                var shifted = ShiftCorners(corners, rx - _contentOffsetX, ry - _contentOffsetY);
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted, SelectionFill, SelectionStroke, 2.0 / _camera.Zoom));
            }
        }

        // Hover: paint/erase target, or select-tool GFX bounds (same as single-map viewport).
        if (mm.HoveredCell is { } hover)
        {
            var tester = mm.GetHitTester(hover.DocumentKey);
            if (tester?.TryGetCellCornersInHitSpace(hover.CellId, out var corners) == true)
            {
                var placement = _vm.World!.Placements.FirstOrDefault(p => p.DocumentKey == hover.DocumentKey);
                var doc = mm.GetDocument(hover.DocumentKey);
                if (placement is not null && doc is not null)
                {
                    var (rx, ry, _, _) = WorldGeometry.GetMapRect(placement.WorldX, placement.WorldY, doc, mosaic);
                    var shifted = ShiftCorners(corners, rx - _contentOffsetX, ry - _contentOffsetY);

                    if (host.Tool is EditorTool.Paint or EditorTool.Erase)
                    {
                        if (host.Tool == EditorTool.Paint && host.SelectedGfxId is not null)
                            DrawMultiMapBrushPreview(host, hover.DocumentKey, hover.CellId, rx, ry);
                        DrawMultiMapPaintTarget(shifted);
                    }
                    else if (host.Tool.IsCellModeTool())
                    {
                        DrawMultiMapCellModeHover(host.Tool, shifted);
                    }
                    else if (host.Tool is EditorTool.Select or EditorTool.RectSelect or EditorTool.Eyedropper)
                    {
                        var selectedHere = mm.Selection.Any(s =>
                            s.DocumentKey == hover.DocumentKey && s.CellId == hover.CellId);
                        if (!selectedHere)
                        {
                            OverlayCanvas.Children.Add(CreateDiamondPolygon(
                                shifted, CellHoverFill, CellHoverStroke, 1.5 / Math.Max(_camera.Zoom, 0.1)));
                        }

                        DrawMultiMapHoverGfxBounds(host, hover.DocumentKey, hover.CellId, rx, ry);
                    }
                }
            }
        }

        if (mm.IsRectSelecting)
        {
            var b = mm.RectSelectBounds;
            var rect = new Rectangle
            {
                Width = Math.Abs(b.X1 - b.X0),
                Height = Math.Abs(b.Y1 - b.Y0),
                Stroke = MarqueeStroke,
                StrokeThickness = 1 / _camera.Zoom,
                Fill = MarqueeFill,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, Math.Min(b.X0, b.X1) - _contentOffsetX);
            Canvas.SetTop(rect, Math.Min(b.Y0, b.Y1) - _contentOffsetY);
            OverlayCanvas.Children.Add(rect);
        }

        if (_draggingMap)
            RedrawDragPreview();

        if (host.IsMovingSelection)
            DrawMultiMapSelectionMovePreview(host);
    }

    private void DrawMultiMapSelectionMovePreview(MainViewModel host)
    {
        if (host.MovePreviewItems.Count == 0 || _moveDocKey is null || _vm?.World is null)
            return;

        var tester = _vm.MultiMap.GetHitTester(_moveDocKey);
        if (tester is null) return;

        var placement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == _moveDocKey);
        var doc = _vm.MultiMap.GetDocument(_moveDocKey);
        if (placement is null || doc is null) return;

        var (rx, ry, _, _) = WorldGeometry.GetMapRect(placement.WorldX, placement.WorldY, doc, mosaicMode: true);
        var ox = rx - _contentOffsetX;
        var oy = ry - _contentOffsetY;

        var templateId = _moveGrabCellId
            ?? host.PrimarySelectedCellId
            ?? (host.SelectedCellIds.Count > 0 ? host.SelectedCellIds[0] : (int?)null);
        if (templateId is null || !tester.TryGetCellCornersInHitSpace(templateId.Value, out var template))
            return;

        var tox = (template.A.X + template.C.X) / 2.0;
        var toy = (template.B.Y + template.D.Y) / 2.0;
        var thickness = 2.2 / _camera.Zoom;

        foreach (var item in host.MovePreviewItems)
        {
            var dx = item.CenterX - tox;
            var dy = item.CenterY - toy;
            var shifted = ShiftCorners(template, ox + dx, oy + dy);

            if (item.IsOutside)
            {
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted, MoveOutsideFill, MoveOutsideStroke, thickness));
            }
            else if (item.TargetCellId is int tid &&
                     tester.TryGetCellCornersInHitSpace(tid, out var realCorners))
            {
                OverlayCanvas.Children.Add(CreateDiamondPolygon(
                    ShiftCorners(realCorners, ox, oy), MoveValidFill, MoveValidStroke, thickness));
            }
            else
            {
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted, MoveValidFill, MoveValidStroke, thickness));
            }
        }
    }

    private void DrawMultiMapPaintTarget(IsoGeometry.CellCorners shifted)
    {
        var fill = ThemeService.GetBrush("OverlayPaintTargetFill");
        var stroke = ThemeService.GetBrush("OverlayPaintTargetStroke");
        var thickness = 2.8 / _camera.Zoom;
        OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted, fill, stroke, thickness));
        OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted, Brushes.Transparent, stroke, thickness * 0.45));
    }

    private void DrawMultiMapBrushPreview(MainViewModel host, string documentKey, int cellId, double mapRx, double mapRy)
    {
        if (host.Tool != EditorTool.Paint || host.SelectedGfxId is null)
            return;
        if (!host.TryGetMultiMapBrushPreviewVisual(documentKey, cellId, out var visual))
            return;

        var ox = mapRx - _contentOffsetX + visual.Bounds.X;
        var oy = mapRy - _contentOffsetY + visual.Bounds.Y;
        var img = new Image
        {
            Source = visual.Image,
            Width = visual.Bounds.Width,
            Height = visual.Bounds.Height,
            Stretch = Stretch.Fill,
            Opacity = 0.82,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        Canvas.SetLeft(img, ox);
        Canvas.SetTop(img, oy);
        OverlayCanvas.Children.Add(img);
    }

    private void DrawMultiMapHoverGfxBounds(
        MainViewModel host,
        string documentKey,
        int cellId,
        double mapRx,
        double mapRy)
    {
        if (host.Tool is not (EditorTool.Select or EditorTool.RectSelect or EditorTool.Eyedropper))
            return;

        DrawMultiMapLayerBounds(host, documentKey, cellId, PaintLayer.Ground, mapRx, mapRy);
        DrawMultiMapLayerBounds(host, documentKey, cellId, PaintLayer.Object1, mapRx, mapRy);
        DrawMultiMapLayerBounds(host, documentKey, cellId, PaintLayer.Object2, mapRx, mapRy);
    }

    private void DrawMultiMapLayerBounds(
        MainViewModel host,
        string documentKey,
        int cellId,
        PaintLayer layer,
        double mapRx,
        double mapRy)
    {
        if (!host.TryGetMultiMapCellLayerVisual(documentKey, cellId, layer, out var visual))
            return;

        var thickness = 1.0 / Math.Max(_camera.Zoom, 0.1);
        var rect = new Rectangle
        {
            Width = Math.Max(1, visual.Bounds.Width),
            Height = Math.Max(1, visual.Bounds.Height),
            Stroke = GfxBoundsStroke,
            StrokeThickness = thickness,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(rect, mapRx - _contentOffsetX + visual.Bounds.X);
        Canvas.SetTop(rect, mapRy - _contentOffsetY + visual.Bounds.Y);
        OverlayCanvas.Children.Add(rect);
    }

    private void DrawMapGridBatched(IsoHitTester tester, double offsetX, double offsetY)
    {
        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            for (var id = 0; id < tester.Corners.Count; id++)
            {
                if (!tester.TryGetCellCornersInHitSpace(id, out var c)) continue;
                ctx.BeginFigure(new Point(c.A.X + offsetX, c.A.Y + offsetY), isFilled: false, isClosed: true);
                ctx.LineTo(new Point(c.B.X + offsetX, c.B.Y + offsetY), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(c.C.X + offsetX, c.C.Y + offsetY), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(c.D.X + offsetX, c.D.Y + offsetY), isStroked: true, isSmoothJoin: false);
            }
        }
        geo.Freeze();
        OverlayCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = new SolidColorBrush(Color.FromArgb(80, 200, 200, 200)),
            StrokeThickness = 1 / Math.Max(_camera.Zoom, 0.1),
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
        });
    }

    /// <summary>Content-space AABB vs current camera frustum (with small pad).</summary>
    private bool IsContentRectVisible(double left, double top, double w, double h)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || _camera.Zoom <= 0) return true;
        var pad = 64;
        var vx0 = (0 - _camera.OffsetX) / _camera.Zoom - pad;
        var vy0 = (0 - _camera.OffsetY) / _camera.Zoom - pad;
        var vx1 = (ActualWidth - _camera.OffsetX) / _camera.Zoom + pad;
        var vy1 = (ActualHeight - _camera.OffsetY) / _camera.Zoom + pad;
        return !(left + w < vx0 || left > vx1 || top + h < vy0 || top > vy1);
    }

    private void DrawMapCellIds(IsoHitTester tester, double offsetX, double offsetY)
    {
        if (_camera.Zoom < 0.35) return;
        for (var id = 0; id < tester.Corners.Count; id++)
        {
            if (!tester.TryGetCellCornersInHitSpace(id, out var c)) continue;
            var (cx, cy) = IsoGeometry.GetCellCenter(c);
            cx += offsetX;
            cy += offsetY;
            var tb = new TextBlock
            {
                Text = id.ToString(),
                FontSize = 9,
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Consolas"),
            };
            Canvas.SetLeft(tb, cx - 8);
            Canvas.SetTop(tb, cy - 6);
            OverlayCanvas.Children.Add(tb);
        }
    }

    private static IsoGeometry.CellCorners ShiftCorners(IsoGeometry.CellCorners c, double dx, double dy) => new()
    {
        A = new IsoGeometry.Point((int)Math.Round(c.A.X + dx), (int)Math.Round(c.A.Y + dy)),
        B = new IsoGeometry.Point((int)Math.Round(c.B.X + dx), (int)Math.Round(c.B.Y + dy)),
        C = new IsoGeometry.Point((int)Math.Round(c.C.X + dx), (int)Math.Round(c.C.Y + dy)),
        D = new IsoGeometry.Point((int)Math.Round(c.D.X + dx), (int)Math.Round(c.D.Y + dy)),
    };

    private static Polygon CreateDiamondPolygon(
        IsoGeometry.CellCorners c,
        SolidColorBrush fill,
        SolidColorBrush stroke,
        double thickness) =>
        new()
        {
            Points =
            [
                new Point(c.A.X, c.A.Y),
                new Point(c.B.X, c.B.Y),
                new Point(c.C.X, c.C.Y),
                new Point(c.D.X, c.D.Y),
            ],
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = thickness,
            IsHitTestVisible = false,
        };

    private static Brush OverlayBrush(string key) =>
        ThemeService.GetBrush(key);

    private void DrawMultiMapCellModeMarkers(
        MainViewModel host,
        IsoHitTester tester,
        MapDocument map,
        double offsetX,
        double offsetY)
    {
        var showUnwalkable = host.ShowUnwalkableMarkers;
        var showLos = host.ShowLosBlockMarkers;
        var showFight = host.ShowFightMarkers;
        if (!showUnwalkable && !showLos && !showFight) return;
        // Far zoom: skip per-cell markers entirely (island overview stays fluid).
        if (_camera.Zoom < 0.22) return;

        // Batch every diamond/cross into a few StreamGeometry Paths (not thousands of Shape FEs).
        // This is what keeps multi-map edit from freezing/crashing WPF.
        var drawCrosses = _camera.Zoom >= 0.45;
        StreamGeometry? unwalkFill = null;
        StreamGeometryContext? unwalkFillCtx = null;
        StreamGeometry? unwalkCross = null;
        StreamGeometryContext? unwalkCrossCtx = null;
        StreamGeometry? losFill = null;
        StreamGeometryContext? losFillCtx = null;
        StreamGeometry? fight1Fill = null;
        StreamGeometryContext? fight1FillCtx = null;
        StreamGeometry? fight2Fill = null;
        StreamGeometryContext? fight2FillCtx = null;

        void Ensure(ref StreamGeometry? geo, ref StreamGeometryContext? ctx)
        {
            if (geo is not null) return;
            geo = new StreamGeometry { FillRule = FillRule.Nonzero };
            ctx = geo.Open();
        }

        var cells = map.Cells;
        for (var id = 0; id < tester.Corners.Count && id < cells.Count; id++)
        {
            var cell = cells[id];
            var needUnwalkable = showUnwalkable && cell.Movement == MovementType.Unwalkable;
            var needLos = showLos && !cell.LineOfSight;
            var needFight1 = showFight && cell.FightCell == 1;
            var needFight2 = showFight && cell.FightCell == 2;
            if (!needUnwalkable && !needLos && !needFight1 && !needFight2) continue;
            if (!tester.TryGetCellCornersInHitSpace(id, out var corners)) continue;

            var ax = corners.A.X + offsetX;
            var ay = corners.A.Y + offsetY;
            var bx = corners.B.X + offsetX;
            var by = corners.B.Y + offsetY;
            var cx = corners.C.X + offsetX;
            var cy = corners.C.Y + offsetY;
            var dx = corners.D.X + offsetX;
            var dy = corners.D.Y + offsetY;

            void AddDiamond(ref StreamGeometry? geo, ref StreamGeometryContext? ctx)
            {
                Ensure(ref geo, ref ctx);
                ctx!.BeginFigure(new Point(ax, ay), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(bx, by), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(cx, cy), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(dx, dy), isStroked: true, isSmoothJoin: false);
            }

            if (needUnwalkable)
            {
                AddDiamond(ref unwalkFill, ref unwalkFillCtx);
                if (drawCrosses)
                {
                    Ensure(ref unwalkCross, ref unwalkCrossCtx);
                    var midX = (ax + bx + cx + dx) * 0.25;
                    var midY = (ay + by + cy + dy) * 0.25;
                    var half = Math.Max(4, (bx - ax) / 6.0);
                    unwalkCrossCtx!.BeginFigure(new Point(midX - half, midY - half / 2), false, false);
                    unwalkCrossCtx.LineTo(new Point(midX + half, midY + half / 2), true, false);
                    unwalkCrossCtx.BeginFigure(new Point(midX + half, midY - half / 2), false, false);
                    unwalkCrossCtx.LineTo(new Point(midX - half, midY + half / 2), true, false);
                }
            }

            if (needLos)
                AddDiamond(ref losFill, ref losFillCtx);
            if (needFight1)
                AddDiamond(ref fight1Fill, ref fight1FillCtx);
            if (needFight2)
                AddDiamond(ref fight2Fill, ref fight2FillCtx);
        }

        void CloseAndAdd(
            StreamGeometry? geo,
            StreamGeometryContext? ctx,
            Brush fill,
            Brush stroke,
            double thickness)
        {
            if (geo is null || ctx is null) return;
            ctx.Close();
            geo.Freeze();
            OverlayCanvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = geo,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = thickness,
                IsHitTestVisible = false,
            });
        }

        var zt = 1.0 / Math.Max(_camera.Zoom, 0.1);
        CloseAndAdd(unwalkFill, unwalkFillCtx,
            OverlayBrush("OverlayUnwalkableFill"), OverlayBrush("OverlayUnwalkableStroke"), 1.5 * zt);
        if (unwalkCross is not null && unwalkCrossCtx is not null)
        {
            unwalkCrossCtx.Close();
            unwalkCross.Freeze();
            OverlayCanvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = unwalkCross,
                Stroke = OverlayBrush("OverlayUnwalkableStroke"),
                StrokeThickness = 1.5 * zt,
                IsHitTestVisible = false,
            });
        }

        CloseAndAdd(losFill, losFillCtx,
            OverlayBrush("OverlayLosBlockFill"), OverlayBrush("OverlayLosBlockStroke"), 1.2 * zt);
        CloseAndAdd(fight1Fill, fight1FillCtx,
            OverlayBrush("OverlayFight1Fill"), OverlayBrush("OverlayFight1Stroke"), 1.5 * zt);
        CloseAndAdd(fight2Fill, fight2FillCtx,
            OverlayBrush("OverlayFight2Fill"), OverlayBrush("OverlayFight2Stroke"), 1.5 * zt);
    }

    private void DrawMultiMapCellModeHover(EditorTool tool, IsoGeometry.CellCorners shifted)
    {
        switch (tool)
        {
            case EditorTool.Unwalkable:
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted,
                    (SolidColorBrush)OverlayBrush("OverlayUnwalkableFill"),
                    (SolidColorBrush)OverlayBrush("OverlayUnwalkableStroke"), 2.0 / _camera.Zoom));
                DrawMultiMapUnwalkableCross(shifted);
                break;
            case EditorTool.LineOfSight:
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted,
                    (SolidColorBrush)OverlayBrush("OverlayLosBlockFill"),
                    (SolidColorBrush)OverlayBrush("OverlayLosBlockStroke"), 2.0 / _camera.Zoom));
                DrawMultiMapLosInnerDiamond(shifted);
                break;
            case EditorTool.FightCell1:
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted,
                    (SolidColorBrush)OverlayBrush("OverlayFight1Fill"),
                    (SolidColorBrush)OverlayBrush("OverlayFight1Stroke"), 2.0 / _camera.Zoom));
                DrawMultiMapCellModeLabel(shifted, "1", OverlayBrush("OverlayFightLabel"));
                break;
            case EditorTool.FightCell2:
                OverlayCanvas.Children.Add(CreateDiamondPolygon(shifted,
                    (SolidColorBrush)OverlayBrush("OverlayFight2Fill"),
                    (SolidColorBrush)OverlayBrush("OverlayFight2Stroke"), 2.0 / _camera.Zoom));
                DrawMultiMapCellModeLabel(shifted, "2", OverlayBrush("OverlayFightLabel"));
                break;
        }
    }

    private void DrawMultiMapExportLimit(double width, double height, double offsetX, double offsetY)
    {
        var brush = Application.Current.TryFindResource("MapBoundaryBrush") as Brush
                    ?? new SolidColorBrush(Color.FromArgb(220, 200, 120, 48));
        var rect = new Rectangle
        {
            Width = Math.Max(0, width - 1),
            Height = Math.Max(0, height - 1),
            Stroke = brush,
            StrokeThickness = 2 / _camera.Zoom,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(rect, offsetX + 0.5);
        Canvas.SetTop(rect, offsetY + 0.5);
        OverlayCanvas.Children.Add(rect);
    }

    private void DrawMultiMapUnwalkableCross(IsoGeometry.CellCorners c)
    {
        var (cx, cy) = IsoGeometry.GetCellCenter(c);
        var half = Math.Max(4, (c.B.X - c.A.X) / 6.0);
        var stroke = OverlayBrush("OverlayUnwalkableStroke");
        OverlayCanvas.Children.Add(new Line
        {
            X1 = cx - half, Y1 = cy - half / 2,
            X2 = cx + half, Y2 = cy + half / 2,
            Stroke = stroke, StrokeThickness = 1.5 / _camera.Zoom, IsHitTestVisible = false,
        });
        OverlayCanvas.Children.Add(new Line
        {
            X1 = cx + half, Y1 = cy - half / 2,
            X2 = cx - half, Y2 = cy + half / 2,
            Stroke = stroke, StrokeThickness = 1.5 / _camera.Zoom, IsHitTestVisible = false,
        });
    }

    private void DrawMultiMapLosInnerDiamond(IsoGeometry.CellCorners c)
    {
        var (cx, cy) = IsoGeometry.GetCellCenter(c);
        var w = Math.Max(3, (c.B.X - c.A.X) / 5.0);
        var h = Math.Max(2, (c.D.Y - c.A.Y) / 6.0);
        var losStroke = OverlayBrush("OverlayLosBlockStroke");
        OverlayCanvas.Children.Add(new Polygon
        {
            Points = [new Point(cx, cy - h), new Point(cx + w, cy), new Point(cx, cy + h), new Point(cx - w, cy)],
            Fill = Brushes.Transparent,
            Stroke = losStroke,
            StrokeThickness = 1.4 / _camera.Zoom,
            IsHitTestVisible = false,
        });
    }

    private void DrawMultiMapCellModeLabel(IsoGeometry.CellCorners c, string text, Brush foreground)
    {
        var (cx, cy) = IsoGeometry.GetCellCenter(c);
        var label = new TextBlock
        {
            Text = text,
            Foreground = foreground,
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, cx - 5);
        Canvas.SetTop(label, cy - 8);
        OverlayCanvas.Children.Add(label);
    }

    private void RedrawOverlays()
    {
        if (_vm?.IsMultiMapEditMode == true) return;
        OverlayCanvas.Children.RemoveWhere(c =>
            (c is Rectangle or System.Windows.Shapes.Path) && !IsDragPreview(c));
        if (_vm?.World is null) return;

        var mosaic = _vm.MosaicMode;
        var zoom = Math.Max(_camera.Zoom, 0.1);
        foreach (var (p, entry) in _vm.EnumeratePlaced())
        {
            if (!_vm.SelectedKeys.Contains(entry.Key)) continue;
            var (rx, ry, w, h) = _vm.GetSelectionRect(p, entry.Document, mosaic);
            var left = rx - _contentOffsetX;
            var top = ry - _contentOffsetY;

            // Contorno exterior oscuro + trazo amarillo: se ve bien sobre arena y mapas negros.
            var outline = new Rectangle
            {
                Width = w,
                Height = h,
                Stroke = new SolidColorBrush(Color.FromArgb(220, 20, 20, 20)),
                StrokeThickness = 5.0 / zoom,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(outline, left);
            Canvas.SetTop(outline, top);
            OverlayCanvas.Children.Add(outline);

            var rect = new Rectangle
            {
                Width = w,
                Height = h,
                Stroke = SelectionStroke,
                StrokeThickness = 3.0 / zoom,
                Fill = SelectionFill,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rect, left);
            Canvas.SetTop(rect, top);
            OverlayCanvas.Children.Add(rect);
        }
    }

    private static bool IsDragPreview(UIElement element) =>
        element is FrameworkElement { Tag: DragPreviewTag };

    private void ClearDragPreview()
    {
        _dragTargetCell = null;
        OverlayCanvas.Children.RemoveWhere(IsDragPreview);
    }

    private void RedrawDragPreview()
    {
        OverlayCanvas.Children.RemoveWhere(IsDragPreview);
        if (!_draggingMap || _dragKey is null || _vm?.World is null || _dragTargetCell is not { } target)
            return;

        if (!_vm.TryGetPlacementCoords(_dragKey, out var ax, out var ay))
            return;

        var dx = target.X - ax;
        var dy = target.Y - ay;
        if (dx == 0 && dy == 0) return;

        var mosaic = _vm.MosaicMode || _vm.IsMultiMapEditMode;
        var keys = _vm.SelectedKeys.Contains(_dragKey)
            ? _vm.SelectedKeys.ToList()
            : new List<string> { _dragKey };

        foreach (var key in keys)
        {
            if (!_vm.TryGetPlacementCoords(key, out var sx, out var sy)) continue;
            if (!_vm.World.Documents.TryGetValue(key, out var entry)) continue;

            var nx = sx + dx;
            var ny = sy + dy;
            var valid = _vm.CanPlaceAt(nx, ny);
            var occupied = valid && !_vm.IsCellEmpty(nx, ny);
            if (occupied)
            {
                var occKey = _vm.World.Placements
                    .FirstOrDefault(p => p.WorldX == nx && p.WorldY == ny)?.DocumentKey;
                if (occKey is not null &&
                    (occKey == _dragKey || _vm.SelectedKeys.Contains(occKey)))
                    occupied = false;
            }

            var (rx, ry, w, h) = WorldGeometry.GetMapRect(nx, ny, entry.Document, mosaic);
            var left = rx - _contentOffsetX;
            var top = ry - _contentOffsetY;

            var fill = !valid ? DragInvalidFill : occupied ? DragSwapFill : DragPreviewFill;
            var stroke = !valid ? DragInvalidStroke : occupied ? DragSwapStroke : CellHoverStroke;

            var slot = new Rectangle
            {
                Width = w,
                Height = h,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 2 / Math.Max(_camera.Zoom, 0.1),
                StrokeDashArray = occupied ? [6.0 / _camera.Zoom, 4.0 / _camera.Zoom] : null,
                IsHitTestVisible = false,
                Tag = DragPreviewTag,
            };
            Canvas.SetLeft(slot, left);
            Canvas.SetTop(slot, top);
            OverlayCanvas.Children.Add(slot);

            var thumb = _vm.GetThumbnail(key);
            if (thumb is null) continue;
            var img = new Image
            {
                Width = w,
                Height = h,
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true,
                Source = thumb,
                Opacity = valid ? 0.55 : 0.3,
                IsHitTestVisible = false,
                Tag = DragPreviewTag,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            Canvas.SetLeft(img, left);
            Canvas.SetTop(img, top);
            OverlayCanvas.Children.Add(img);
        }

        var n = keys.Count;
        _vm.HoverText = n > 1
            ? $"Mover {n} mapas → Δ({dx},{dy})"
            : _vm.CanPlaceAt(target.X, target.Y)
                ? $"Mover → ({target.X},{target.Y})"
                : $"Fuera de cuadrícula ({target.X},{target.Y})";
    }

    private void ApplyTransform()
    {
        WorldScale.ScaleX = _camera.Zoom;
        WorldScale.ScaleY = _camera.Zoom;
        WorldTranslate.X = _camera.OffsetX;
        WorldTranslate.Y = _camera.OffsetY;
        if (!_redrawingWorld && !_visibleRefresh.IsEnabled) _visibleRefresh.Start();
        UpdateGridChrome();
    }

    private void UpdateGridChrome()
    {
        GridChromeCanvas.Children.Clear();
        if (_vm?.World is null)
        {
            _hoveredMapKey = null;
            return;
        }

        if (_vm.IsScratchCombined && _vm.IsMultiMapEditMode)
        {
            UpdateCombinedAddSlots();
            return;
        }

        if (_vm.IsMultiMapEditMode)
        {
            _hoveredMapKey = null;
            return;
        }

        if (_vm.World.HasGrid)
        {
            var world = _vm.World;
            var mosaic = _vm.MosaicMode;
            var x0 = world.OriginX;
            var y0 = world.OriginY;
            var x1 = x0 + world.GridWidth - 1;
            var y1 = y0 + world.GridHeight - 1;

            for (var x = x0; x <= x1; x++)
            {
                var colX = x;
                var (l, t, r, _) = SlotViewportRect(colX, y0, mosaic);
                PlaceAxisChrome(
                    midX: (l + r) * 0.5,
                    midY: t - GridChromeGap,
                    horizontal: true,
                    plusTip: $"Insertar columna vacía en X={colX}",
                    minusTip: world.GridWidth > 1
                        ? $"Eliminar columna X={colX}"
                        : "Tamaño mínimo (1 columna)",
                    onPlus: () => _vm.InsertGridColumnAt(colX),
                    onMinus: () => _vm.DeleteGridColumnAt(colX),
                    canMinus: world.GridWidth > 1,
                    side: GridChromeSide.Above);
            }

            for (var y = y0; y <= y1; y++)
            {
                var rowY = y;
                var (l, t, _, b) = SlotViewportRect(x0, rowY, mosaic);
                PlaceAxisChrome(
                    midX: l - GridChromeGap,
                    midY: (t + b) * 0.5,
                    horizontal: false,
                    plusTip: $"Insertar fila vacía en Y={rowY}",
                    minusTip: world.GridHeight > 1
                        ? $"Eliminar fila Y={rowY}"
                        : "Tamaño mínimo (1 fila)",
                    onPlus: () => _vm.InsertGridRowAt(rowY),
                    onMinus: () => _vm.DeleteGridRowAt(rowY),
                    canMinus: world.GridHeight > 1,
                    side: GridChromeSide.Left);
            }

            // Outer expand/shrink on the right and bottom edges of the whole grid.
            var (_, _, rightEdge, _) = SlotViewportRect(x1, y0, mosaic);
            var (_, _, _, bottomEdge) = SlotViewportRect(x0, y1, mosaic);
            var (_, midTop, _, midBottom) = SlotViewportRect(x0, (y0 + y1) / 2, mosaic);
            var (midLeft, _, midRight, _) = SlotViewportRect((x0 + x1) / 2, y0, mosaic);

            PlaceAxisChrome(
                midX: rightEdge + GridChromeGap,
                midY: (midTop + midBottom) * 0.5,
                horizontal: false,
                plusTip: "Añadir columna vacía a la derecha",
                minusTip: world.GridWidth > 1
                    ? "Quitar la columna derecha"
                    : "Tamaño mínimo (1 columna)",
                onPlus: () => _vm.ExpandGrid(WorldGridEdge.East),
                onMinus: () => _vm.ShrinkGrid(WorldGridEdge.East),
                canMinus: world.GridWidth > 1,
                side: GridChromeSide.Right);

            PlaceAxisChrome(
                midX: (midLeft + midRight) * 0.5,
                midY: bottomEdge + GridChromeGap,
                horizontal: true,
                plusTip: "Añadir fila vacía abajo",
                minusTip: world.GridHeight > 1
                    ? "Quitar la fila inferior"
                    : "Tamaño mínimo (1 fila)",
                onPlus: () => _vm.ExpandGrid(WorldGridEdge.South),
                onMinus: () => _vm.ShrinkGrid(WorldGridEdge.South),
                canMinus: world.GridHeight > 1,
                side: GridChromeSide.Below);
        }

        UpdateMapChromeButtons();
    }

    private const string CombinedAddSlotTag = "CombinedAddSlot";

    private void UpdateCombinedAddSlots()
    {
        if (_vm is null) return;

        var mosaic = true;
        foreach (var (gx, gy) in _vm.EnumerateCombinedAddSlots())
        {
            var (l, t, r, b) = SlotViewportRect(gx, gy, mosaic);
            var w = Math.Max(24, r - l);
            var h = Math.Max(24, b - t);
            var x = gx;
            var y = gy;

            var slot = new Border
            {
                Width = w,
                Height = h,
                Cursor = Cursors.Hand,
                Focusable = false,
                AllowDrop = true,
                Tag = CombinedAddSlotTag,
                ToolTip = $"Clic = añadir mapa · Arrastrar = mover vista · o suelta un mapa de MAPAS",
                Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(55, 200, 200, 200)),
                BorderThickness = new Thickness(1),
                Opacity = 0.9,
                Child = new TextBlock
                {
                    Text = "+",
                    FontSize = Math.Clamp(Math.Min(w, h) * 0.28, 18, 42),
                    FontWeight = FontWeights.Light,
                    Foreground = new SolidColorBrush(Color.FromArgb(120, 230, 230, 230)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                },
            };
            Canvas.SetLeft(slot, l);
            Canvas.SetTop(slot, t);
            // Clic corto = añadir; arrastrar = pan (misma lógica que el mosaico vía _pendingAddMap).
            slot.PreviewMouseLeftButtonDown += (_, e) =>
            {
                Focus();
                _pendingAddMap = true;
                _pendingAddMapX = x;
                _pendingAddMapY = y;
                _leftPressPos = e.GetPosition(this);
                _mapPressPos = _leftPressPos;
                _combinedSelectPending = false;
                _combinedPendingCell = null;
                CaptureMouse();
                e.Handled = true;
            };
            slot.DragOver += (_, e) =>
            {
                if (e.Data.GetDataPresent(MainViewModel.MapIdDragFormat))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                }
            };
            slot.Drop += (_, e) =>
            {
                if (!TryGetDraggedMapId(e.Data, out var mapId))
                    return;
                _ = _vm.EditorHost?.AddMapToCombinedAtAsync(mapId, x, y);
                e.Handled = true;
            };
            GridChromeCanvas.Children.Add(slot);
        }
    }

    private static bool TryGetDraggedMapId(IDataObject data, out int mapId)
    {
        mapId = 0;
        if (data.GetDataPresent(MainViewModel.MapIdDragFormat) &&
            data.GetData(MainViewModel.MapIdDragFormat) is int id)
        {
            mapId = id;
            return true;
        }

        return false;
    }

    private void Viewport_DragOver(object sender, DragEventArgs e)
    {
        // Combinado usa casillas "+"; el drop directo es para MUNDO.
        if (IsCombinedMapsSurface)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (_vm?.World is not null && TryGetDraggedMapId(e.Data, out _))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Viewport_Drop(object sender, DragEventArgs e)
    {
        if (IsCombinedMapsSurface || _vm?.World is null)
            return;
        if (!TryGetDraggedMapId(e.Data, out var mapId))
            return;

        var pos = e.GetPosition(this);
        var (wx, wy) = ToWorldPixel(pos);
        var cell = HitWorldCell(wx, wy);
        if (cell is { } c)
            _vm.PlaceLibraryMapAt(mapId, c.X, c.Y);
        else
            _vm.PlaceLibraryMapAt(mapId);

        e.Handled = true;
    }

    private void SetHoveredMapKey(string? key)
    {
        if (_hoveredMapKey == key) return;
        _hoveredMapKey = key;
        UpdateMapChromeButtons();
    }

    private void UpdateMapChromeButtons()
    {
        GridChromeCanvas.Children.RemoveWhere(IsMapChromeButton);

        if (_vm?.World is null || _draggingMap || _panning)
            return;

        if (_vm.IsMultiMapEditMode)
        {
            var finish = CreateFinishEditButton();
            Canvas.SetLeft(finish, 10);
            Canvas.SetTop(finish, 10);
            GridChromeCanvas.Children.Add(finish);
            return;
        }

        // Prefer hover; if not, show on the single selected map.
        var chromeKey = _hoveredMapKey
                        ?? (_vm.HasSingleSelection ? _vm.SelectedKeys.FirstOrDefault() : null);
        if (chromeKey is null)
            return;

        var placement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == chromeKey);
        if (placement is null || !_vm.World.Documents.TryGetValue(chromeKey, out var entry))
            return;

        var mosaic = _vm.MosaicMode;
        var (rx, ry, w, _) = _vm.GetSelectionRect(placement, entry.Document, mosaic);
        var (right, top) = ContentToViewport(rx + w - _contentOffsetX, ry - _contentOffsetY);

        var close = CreateMapCloseButton(chromeKey);
        Canvas.SetLeft(close, right - MapCloseBtnSize - MapCloseBtnMargin);
        Canvas.SetTop(close, top + MapCloseBtnMargin);
        GridChromeCanvas.Children.Add(close);

        var edit = CreateMapEditButton(chromeKey);
        Canvas.SetLeft(edit, right - MapCloseBtnSize - MapEditBtnSize - MapCloseBtnMargin * 2);
        Canvas.SetTop(edit, top + MapCloseBtnMargin);
        GridChromeCanvas.Children.Add(edit);
    }

    private Button CreateMapEditButton(string documentKey)
    {
        var btn = new Button
        {
            Content = "✎",
            Width = MapEditBtnSize,
            Height = MapEditBtnSize,
            Padding = new Thickness(0),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            ToolTip = "Editar este mapa aquí (herramientas de MAPA en MUNDO)",
            Cursor = Cursors.Hand,
            Focusable = false,
            Tag = MapEditBtnTag,
            Background = ThemeService.GetBrush("Accent"),
            Foreground = Brushes.White,
            BorderBrush = ThemeService.GetBrush("Border"),
            BorderThickness = new Thickness(1),
        };
        btn.Click += (_, e) =>
        {
            _vm?.EnterMultiMapEditForDocument(documentKey);
            e.Handled = true;
        };
        return btn;
    }

    private Button CreateFinishEditButton()
    {
        var btn = new Button
        {
            Content = "Dejar de editar",
            Padding = new Thickness(12, 6, 12, 6),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            ToolTip = "Guarda los cambios en Library (sin publicar a BD) y vuelve a herramientas de mundo",
            Cursor = Cursors.Hand,
            Focusable = false,
            Tag = MapFinishEditBtnTag,
            Background = ThemeService.GetBrush("Accent"),
            Foreground = Brushes.White,
            BorderBrush = ThemeService.GetBrush("Border"),
            BorderThickness = new Thickness(1),
        };
        btn.Click += (_, e) =>
        {
            _vm?.FinishMultiMapEdit();
            e.Handled = true;
        };
        return btn;
    }

    private Button CreateMapCloseButton(string documentKey)
    {
        var btn = new Button
        {
            Content = "×",
            Width = MapCloseBtnSize,
            Height = MapCloseBtnSize,
            Padding = new Thickness(0),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            ToolTip = _vm?.IsScratchCombined == true ? "Quitar del combinado" : "Quitar del mundo",
            Cursor = Cursors.Hand,
            Focusable = false,
            Tag = MapCloseBtnTag,
            Background = ThemeService.GetBrush("ElevatedSurface"),
            Foreground = ThemeService.GetBrush("TextPrimary"),
            BorderBrush = ThemeService.GetBrush("Border"),
            BorderThickness = new Thickness(1),
        };
        btn.Click += (_, e) =>
        {
            _vm?.RemoveMap(documentKey);
            SetHoveredMapKey(null);
            e.Handled = true;
        };
        return btn;
    }

    private static bool IsOverGridLineChrome(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { Tag: GridLineChromeTag })
                return true;
            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static bool IsMapChromeButton(UIElement element) =>
        element is FrameworkElement { Tag: MapCloseBtnTag or MapEditBtnTag or MapFinishEditBtnTag };

    private static bool IsOverMapChromeButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { Tag: MapCloseBtnTag or MapEditBtnTag or MapFinishEditBtnTag })
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool IsOverMapCloseButton(DependencyObject? source) =>
        IsOverMapChromeButton(source);

    private (double Left, double Top, double Right, double Bottom) SlotViewportRect(int gx, int gy, bool mosaic)
    {
        var (rx, ry, w, h) = WorldGeometry.GetSlotRect(gx, gy, mosaic);
        var (l, t) = ContentToViewport(rx - _contentOffsetX, ry - _contentOffsetY);
        var (r, b) = ContentToViewport(rx + w - _contentOffsetX, ry + h - _contentOffsetY);
        return (l, t, r, b);
    }

    private (double X, double Y) ContentToViewport(double contentX, double contentY) =>
        _camera.ContentToViewport(contentX, contentY);

    private enum GridChromeSide { Above, Below, Left, Right }

    private void PlaceAxisChrome(
        double midX,
        double midY,
        bool horizontal,
        string plusTip,
        string minusTip,
        Action onPlus,
        Action onMinus,
        bool canMinus,
        GridChromeSide side)
    {
        var stack = new StackPanel
        {
            Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
            Background = Brushes.Transparent,
            Tag = GridLineChromeTag,
        };
        stack.Children.Add(CreateGridChromeButton("+", plusTip, onPlus, enabled: true));
        stack.Children.Add(CreateGridChromeButton("−", minusTip, onMinus, enabled: canMinus));
        stack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var sz = stack.DesiredSize;

        var (left, top) = side switch
        {
            GridChromeSide.Above => (midX - sz.Width * 0.5, midY - sz.Height),
            GridChromeSide.Below => (midX - sz.Width * 0.5, midY),
            GridChromeSide.Left => (midX - sz.Width, midY - sz.Height * 0.5),
            GridChromeSide.Right => (midX, midY - sz.Height * 0.5),
            _ => (midX, midY),
        };

        Canvas.SetLeft(stack, left);
        Canvas.SetTop(stack, top);
        GridChromeCanvas.Children.Add(stack);
    }

    private Button CreateGridChromeButton(string text, string tip, Action action, bool enabled)
    {
        var btn = new Button
        {
            Content = text,
            Width = GridChromeBtnSize,
            Height = GridChromeBtnSize,
            Margin = new Thickness(2),
            Padding = new Thickness(0),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            ToolTip = tip,
            Cursor = Cursors.Hand,
            IsEnabled = enabled,
            Tag = GridLineChromeTag,
            Background = ThemeService.GetBrush("ElevatedSurface"),
            Foreground = ThemeService.GetBrush("TextPrimary"),
            BorderBrush = ThemeService.GetBrush("Border"),
            BorderThickness = new Thickness(1),
            Focusable = false,
        };
        btn.Click += (_, e) =>
        {
            action();
            e.Handled = true;
        };
        return btn;
    }

    private (double X, double Y) ToWorldPixel(Point viewportPos)
    {
        var (cx, cy) = _camera.ViewportToContent(viewportPos.X, viewportPos.Y);
        return (cx + _contentOffsetX, cy + _contentOffsetY);
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm?.World is null) return;
        var pos = e.GetPosition(this);
        _camera.ZoomByFactorAt(pos.X, pos.Y, e.Delta > 0 ? 1.1 : 1.0 / 1.1);
        ApplyTransform();
        PersistCameraToWorld();
        RedrawAll();
        e.Handled = true;
    }

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.World is null) return;
        if (IsInsideTriggerToolbar(e.OriginalSource as DependencyObject)) return;
        Focus();
        if (_worldTriggerMode && e.ChangedButton == MouseButton.Left && !WantsImmediateViewPan()
            && !IsInsideTriggerToolbar(e.OriginalSource as DependencyObject))
        { HandleWorldTriggerClick(e.GetPosition(this), (Keyboard.Modifiers & ModifierKeys.Shift) != 0); e.Handled=true;return; }

        // Close button handles its own click; don't start drag/pan/select.
        if (IsOverMapCloseButton(e.OriginalSource as DependencyObject)
            || IsOverGridLineChrome(e.OriginalSource as DependencyObject))
            return;

        if (e.ChangedButton == MouseButton.Middle ||
            (e.ChangedButton == MouseButton.Left && WantsImmediateViewPan()))
        {
            SetHoveredMapKey(null);
            _combinedSelectPending = false;
            _panning = true;
            _panLast = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.Hand;
            e.Handled = true;
            return;
        }

        if (TryWorldScene20Down(e)) return;

        if (e.ChangedButton == MouseButton.Right)
        {
            var rightPos = e.GetPosition(this);
            var (rwx, rwy) = ToWorldPixel(rightPos);

            if (_vm.IsMultiMapEditMode && TryBeginCombinedErase(rightPos, rwx, rwy))
            {
                e.Handled = true;
                return;
            }

            var rightKey = _vm.HitTestDocumentKey(rwx, rwy);
            if (rightKey is not null && !_vm.IsMultiMapEditMode)
            {
                // Right-click on a placed map → edit world coordinates.
                _vm.SelectKey(rightKey);
                _vm.PromptChangeCoordinates(rightKey);
            }
            else
            {
                ShowContextMenu(rightPos);
            }

            e.Handled = true;
            return;
        }

        if (e.ChangedButton != MouseButton.Left) return;

        var pos = e.GetPosition(this);
        var (wx, wy) = ToWorldPixel(pos);
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (_vm.IsMultiMapEditMode)
        {
            HandleMultiMapMouseDown(wx, wy, ctrl);
            e.Handled = true;
            return;
        }

        var key = _vm.HitTestDocumentKey(wx, wy);

        if (key is not null)
        {
            if (e.ClickCount >= 2)
            {
                // Combinado activo: el clic (mouseup) pregunta izquierda/derecha.
                // Sin combinado: doble clic abre el mapa en MAPA.
                if (_vm.EditorHost?.IsMapCombinedMode != true || _vm.IsScratchCombined)
                {
                    _vm.SelectKey(key);
                    _ = _vm.OpenSelectedMapAsync();
                    e.Handled = true;
                    return;
                }
            }

            // Arrastrar un mapa = mover / intercambiar. Pan = hueco vacío, Space, rueda o herramienta Mano.
            if (ctrl)
                _vm.SelectKey(key, additive: true);
            else if (!_vm.SelectedKeys.Contains(key))
                _vm.SelectKey(key, additive: false);
            else
                _vm.EnsureKeySelected(key);

            SetHoveredMapKey(null);
            _dragKey = key;
            _draggingMap = true;
            _mapDragMoved = false;
            _mapPressPos = pos;
            _dragTargetCell = null;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        var cell = HitWorldCell(wx, wy);
        if (ctrl)
        {
            _marquee = true;
            _marqueeStart = pos;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (cell is { } emptyCell && _vm.IsCellEmpty(emptyCell.X, emptyCell.Y) && !_vm.IsScratchCombined)
        {
            _pendingAddMap = true;
            _pendingAddMapX = emptyCell.X;
            _pendingAddMapY = emptyCell.Y;
            _leftPressPos = pos;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (!ctrl)
            _vm.ClearSelection();

        BeginPan(pos);
        CaptureMouse();
        e.Handled = true;
    }

    /// <summary>
    /// Space / middle / hand tool always pan. Alt pans except in combinado+Seleccionar,
    /// where Alt+arrastrar mueve el mapa en el mosaico.
    /// </summary>
    private bool WantsImmediateViewPan()
    {
        if (Keyboard.IsKeyDown(Key.Space) || _spaceDown)
            return true;
        var tool = _vm?.EditorHost?.Tool ?? EditorTool.Select;
        if (tool == EditorTool.Pan)
            return true;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != ModifierKeys.Alt)
            return false;
        if (!IsCombinedMapsInteraction)
            return true;
        return tool is not (EditorTool.Select or EditorTool.RectSelect);
    }

    private void BeginPan(Point viewportPos)
    {
        _viewPanPending = false;
        _panning = true;
        _panLast = viewportPos;
        Cursor = Cursors.Hand;
    }

    private static bool ExceededPanDragThreshold(Point from, Point to) =>
        Math.Abs(to.X - from.X) >= PanDragThreshold || Math.Abs(to.Y - from.Y) >= PanDragThreshold;

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (TryWorldScene20Up(e)) return;
        if (_editErasing && e.ChangedButton == MouseButton.Right)
        {
            CancelPointerStroke(finish: true);
            RedrawAll();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left && _viewPanPending)
        {
            var clicked = !ExceededPanDragThreshold(_mapPressPos, e.GetPosition(this));
            _viewPanPending = false;
            ReleaseMouseCapture();
            if (clicked)
                _ = _vm?.EditorHost?.TryOfferAddWorldSelectionToCombinedAsync(_vm);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left && _movingSelection)
        {
            _movingSelection = false;
            _movePending = false;
            _moveGrabCellId = null;
            _moveDocKey = null;
            _vm?.EditorHost?.CommitSelectionMove();
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            RedrawAll();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left && _movePending)
        {
            var grabId = _moveGrabCellId;
            var grabKey = _moveDocKey;
            _movePending = false;
            _moveGrabCellId = null;
            _moveDocKey = null;
            ReleaseMouseCapture();
            if (grabId is int id && grabKey is not null)
            {
                var pos = e.GetPosition(this);
                var (wx, wy) = ToWorldPixel(pos);
                double? lx = null;
                double? ly = null;
                if (TryWorldToMapLocal(grabKey, wx, wy, out var localX, out var localY))
                {
                    lx = localX;
                    ly = localY;
                }

                _vm?.EditorHost?.FocusOpenMapFromWorldDocumentKey(grabKey);
                _vm?.EditorHost?.InspectCellGfx(id, lx, ly);
                RedrawAll();
            }

            e.Handled = true;
            return;
        }

        if (_panning)
        {
            _panning = false;
            _combinedSelectPending = false;
            _combinedAltMapPending = false;
            _combinedAltMapKey = null;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            PersistCameraToWorld();
            e.Handled = true;
            return;
        }

        if (_combinedAltMapPending && e.ChangedButton == MouseButton.Left)
        {
            var mapKey = _combinedAltMapKey;
            _combinedAltMapPending = false;
            _combinedAltMapKey = null;
            ReleaseMouseCapture();

            if (mapKey is not null && !ExceededPanDragThreshold(_mapPressPos, e.GetPosition(this)))
            {
                var host = _vm.EditorHost;
                if (host?.IsCombinedMapsMultiSelect == true)
                    _vm.SelectKey(mapKey, additive: true);
                else
                    _vm.SelectKey(mapKey);

                if (_vm.SelectedKeys.Contains(mapKey))
                    host?.FocusOpenMapFromWorldDocumentKey(mapKey);
                host?.NotifyFocusGfxUi();
                RedrawAll();
            }

            e.Handled = true;
            return;
        }

        if (_combinedSelectPending && e.ChangedButton == MouseButton.Left)
        {
            var moved = ExceededPanDragThreshold(_mapPressPos, e.GetPosition(this));
            var pending = _combinedPendingCell;
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            _combinedSelectPending = false;
            _combinedPendingCell = null;
            ReleaseMouseCapture();

            if (!moved)
            {
                if (pending is WorldCellHit cellHit)
                {
                    _vm.DispatchMultiMapCellClick(
                        new WorldCellRef(cellHit.DocumentKey, cellHit.CellId),
                        isDrag: false,
                        ctrl,
                        cellHit.LocalX,
                        cellHit.LocalY);
                    RedrawAll();
                }
                else if ((_vm.EditorHost?.Tool ?? EditorTool.Select) is EditorTool.Select or EditorTool.RectSelect)
                {
                    _vm.MultiMap.ClearSelection();
                    _vm.EditorHost?.SyncUiFromMultiMapSelection();
                    RedrawMultiMapOverlays();
                }
            }

            e.Handled = true;
            return;
        }

        if (_editStroking && e.ChangedButton == MouseButton.Left)
        {
            CancelPointerStroke(finish: true);
            // One full refresh after the stroke (GFX thumbs + overlays).
            RedrawAll();
            e.Handled = true;
            return;
        }

        if (_editRectDragging && e.ChangedButton == MouseButton.Left)
        {
            var pos = e.GetPosition(this);
            var (wx, wy) = ToWorldPixel(pos);
            _vm.DispatchMultiMapEndRectSelect(wx, wy);
            _editRectDragging = false;
            ReleaseMouseCapture();
            RedrawMultiMapOverlays();
            e.Handled = true;
            return;
        }

        if (_draggingMap && _dragKey is not null && e.ChangedButton == MouseButton.Left)
        {
            var pos = e.GetPosition(this);
            var key = _dragKey;
            var moved = _mapDragMoved || ExceededPanDragThreshold(_mapPressPos, pos);
            _draggingMap = false;
            _dragKey = null;
            ClearDragPreview();
            ReleaseMouseCapture();

            if (moved)
            {
                var (wx, wy) = ToWorldPixel(pos);
                var target = HitWorldCell(wx, wy);
                if (target is not null)
                    _vm.MoveSelectionAnchoredAt(key, target.Value.X, target.Value.Y);
            }
            // Clic simple: solo selección (abrir mapa = doble clic / menú / Enter).

            RedrawAll();
            e.Handled = true;
            return;
        }

        if (_pendingAddMap && e.ChangedButton == MouseButton.Left)
        {
            _pendingAddMap = false;
            ReleaseMouseCapture();
            if (_vm?.IsScratchCombined == true && _vm.EditorHost?.IsMapCombinedMode == true)
                _ = _vm.EditorHost.PromptAddMapToCombinedAtAsync(_pendingAddMapX, _pendingAddMapY);
            else if (_vm?.EditorHost is { } host)
                _ = host.PromptLoadMapIdFromDatabaseAtAsync(_pendingAddMapX, _pendingAddMapY, _vm);
            else
                _vm?.AddMapFromLibrary(_pendingAddMapX, _pendingAddMapY);
            e.Handled = true;
            return;
        }

        if (_marquee && e.ChangedButton == MouseButton.Left)
        {
            var pos = e.GetPosition(this);
            var (x0, y0) = ToWorldPixel(_marqueeStart);
            var (x1, y1) = ToWorldPixel(pos);
            _vm.SelectInRect(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
            _marquee = false;
            ReleaseMouseCapture();
            RedrawOverlays();
            e.Handled = true;
        }
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (TryWorldScene20Move(e)) return;
        var pos = e.GetPosition(this);

        if (_pendingAddMap && e.LeftButton == MouseButtonState.Pressed)
        {
            if (ExceededPanDragThreshold(_leftPressPos, pos))
            {
                _pendingAddMap = false;
                BeginPan(pos);
            }
            else
            {
                return;
            }
        }

        if (_viewPanPending && e.LeftButton == MouseButtonState.Pressed)
        {
            if (ExceededPanDragThreshold(_mapPressPos, pos))
            {
                _viewPanPending = false;
                BeginPan(_mapPressPos);
                _camera.PanBy(pos.X - _panLast.X, pos.Y - _panLast.Y);
                _panLast = pos;
                ApplyTransform();
            }

            return;
        }

        if (_panning)
        {
            _camera.PanBy(pos.X - _panLast.X, pos.Y - _panLast.Y);
            _panLast = pos;
            ApplyTransform();
            return;
        }

        if (_vm?.World is null) return;
        var (wx, wy) = ToWorldPixel(pos);

        if (_vm.IsMultiMapEditMode)
        {
            if (_movingSelection && e.LeftButton == MouseButtonState.Pressed && _vm.EditorHost is { } moveHost)
            {
                if (TryWorldToMapLocal(_moveDocKey, wx, wy, out var mlx, out var mly))
                    moveHost.UpdateSelectionMove(mlx, mly);
                RedrawMultiMapOverlays();
                return;
            }

            if (_movePending && e.LeftButton == MouseButtonState.Pressed)
            {
                if (ExceededPanDragThreshold(_mapPressPos, pos) &&
                    _moveGrabCellId is int grabId &&
                    _moveDocKey is not null &&
                    _vm.EditorHost is { } host)
                {
                    host.FocusOpenMapFromWorldDocumentKey(_moveDocKey);
                    host.SyncUiFromMultiMapSelection(_moveDocKey);
                    if (host.TryBeginSelectionMove(grabId))
                    {
                        _movePending = false;
                        _movingSelection = true;
                        Cursor = Cursors.SizeAll;
                        if (TryWorldToMapLocal(_moveDocKey, wx, wy, out var lx, out var ly))
                            host.UpdateSelectionMove(lx, ly);
                        RedrawMultiMapOverlays();
                    }
                    else
                    {
                        _movePending = false;
                        _moveGrabCellId = null;
                        _moveDocKey = null;
                        BeginPan(_mapPressPos);
                        _camera.PanBy(pos.X - _panLast.X, pos.Y - _panLast.Y);
                        _panLast = pos;
                        ApplyTransform();
                    }
                }

                return;
            }

            if (_combinedAltMapPending && e.LeftButton == MouseButtonState.Pressed)
            {
                if (ExceededPanDragThreshold(_mapPressPos, pos))
                {
                    var mapKey = _combinedAltMapKey;
                    _combinedAltMapPending = false;
                    _combinedAltMapKey = null;
                    if (mapKey is null)
                    {
                        BeginPan(_mapPressPos);
                        _camera.PanBy(pos.X - _panLast.X, pos.Y - _panLast.Y);
                        _panLast = pos;
                        ApplyTransform();
                    }
                    else
                    {
                        _vm.EnsureKeySelected(mapKey);
                        _vm.EditorHost?.FocusOpenMapFromWorldDocumentKey(mapKey);
                        SetHoveredMapKey(null);
                        _dragKey = mapKey;
                        _draggingMap = true;
                        _mapDragMoved = true;
                        _dragTargetCell = HitWorldCell(wx, wy);
                        RedrawAll();
                        RedrawDragPreview();
                    }
                }

                return;
            }

            if (_combinedSelectPending && e.LeftButton == MouseButtonState.Pressed)
            {
                if (ExceededPanDragThreshold(_mapPressPos, pos))
                {
                    _combinedSelectPending = false;
                    BeginPan(_mapPressPos);
                    _camera.PanBy(pos.X - _panLast.X, pos.Y - _panLast.Y);
                    _panLast = pos;
                    ApplyTransform();
                }
                return;
            }

            if (_draggingMap && e.LeftButton == MouseButtonState.Pressed)
            {
                if (ExceededPanDragThreshold(_mapPressPos, pos))
                    _mapDragMoved = true;
                _dragTargetCell = HitWorldCell(wx, wy);
                RedrawAll();
                RedrawDragPreview();
                return;
            }

            if (_editRectDragging)
            {
                _vm.DispatchMultiMapUpdateRectSelect(wx, wy);
                RedrawMultiMapOverlays();
                return;
            }

            // Paint/Erase only while the left button is held (same as floating MAPA).
            // If the stroke is stuck without a press, cancel — never paint on bare hover.
            if (_editErasing)
            {
                if (Mouse.RightButton != MouseButtonState.Pressed)
                {
                    CancelPointerStroke(finish: true);
                    RedrawMultiMapOverlays();
                    return;
                }

                if (!_strokeDragArmed)
                {
                    if (ExceededPanDragThreshold(_strokeOriginViewport, pos))
                        _strokeDragArmed = true;
                    else
                    {
                        _vm.DispatchMultiMapHover(wx, wy);
                        RedrawMultiMapOverlays();
                        return;
                    }
                }

                _vm.DispatchMultiMapContinueStroke(wx, wy);
                // Overlays only during drag — full thumbnail redraw is deferred to stroke end.
                RedrawMultiMapOverlaysThrottled();
                return;
            }

            if (_editStroking)
            {
                if (!IsLeftStrokeActive())
                {
                    CancelPointerStroke(finish: true);
                    RedrawMultiMapOverlays();
                    return;
                }

                if (!_strokeDragArmed)
                {
                    if (ExceededPanDragThreshold(_strokeOriginViewport, pos))
                        _strokeDragArmed = true;
                    else
                    {
                        _vm.DispatchMultiMapHover(wx, wy);
                        RedrawMultiMapOverlays();
                        return;
                    }
                }

                _vm.DispatchMultiMapContinueStroke(wx, wy);
                // Overlays only during drag — full thumbnail redraw is deferred to stroke end.
                RedrawMultiMapOverlaysThrottled();
                return;
            }

            _vm.DispatchMultiMapHover(wx, wy);
            RedrawMultiMapOverlays();
            return;
        }

        if (_draggingMap && e.LeftButton == MouseButtonState.Pressed)
        {
            if (ExceededPanDragThreshold(_mapPressPos, pos))
                _mapDragMoved = true;
            _dragTargetCell = HitWorldCell(wx, wy);
            RedrawDragPreview();
            if (_dragTargetCell is { } cell)
            {
                var valid = _vm.CanPlaceAt(cell.X, cell.Y);
                var occupied = valid && !_vm.IsCellEmpty(cell.X, cell.Y);
                _vm.HoverText = !valid
                    ? $"Fuera de cuadrícula ({cell.X},{cell.Y})"
                    : occupied
                        ? $"Intercambiar → ({cell.X},{cell.Y})"
                        : $"Mover → ({cell.X},{cell.Y})";
            }
            else
            {
                _vm.HoverText = "";
            }
            return;
        }

        // Keep close button visible while the pointer is over it.
        if (IsOverMapCloseButton(e.OriginalSource as DependencyObject) && _hoveredMapKey is not null)
        {
            var hoverKey = _hoveredMapKey;
            if (_vm.World.Documents.TryGetValue(hoverKey, out var hoverEntry))
            {
                var hoverPlacement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == hoverKey);
                _vm.HoverText = hoverPlacement is null
                    ? $"Map {hoverEntry.Document.Id}"
                    : $"World ({hoverPlacement.WorldX},{hoverPlacement.WorldY}) | Map {hoverEntry.Document.Id} · Arrastrar = mover · hueco/Space = vista";
            }
            return;
        }

        var key = _vm.HitTestDocumentKey(wx, wy);
        SetHoveredMapKey(key);
        if (key is not null && _vm.World.Documents.TryGetValue(key, out var entry))
        {
            var placement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == key);
            _vm.HoverText = placement is null
                ? $"Map {entry.Document.Id}"
                : $"World ({placement.WorldX},{placement.WorldY}) | Map {entry.Document.Id} · Arrastrar = mover · hueco/Space = vista";
        }
        else
        {
            var cell = HitWorldCell(wx, wy);
            _vm.HoverText = cell is null ? "" : $"Celda ({cell.Value.X},{cell.Value.Y})";
        }
    }

    private void Viewport_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_vm?.IsMultiMapEditMode == true)
            _vm.DispatchMultiMapClearHover();
        else
        {
            if (_draggingMap)
            {
                _dragTargetCell = null;
                OverlayCanvas.Children.RemoveWhere(IsDragPreview);
            }
            SetHoveredMapKey(null);
            _vm!.HoverText = "";
        }
    }

    private void HandleMultiMapMouseDown(double wx, double wy, bool ctrl)
    {
        if (_vm is null) return;
        var host = _vm.EditorHost;
        var tool = host?.Tool ?? EditorTool.Select;
        var mapCombined = IsCombinedMapsInteraction;

        // In MAPA combinado:
        // - Seleccionar: clic = celda · arrastrar selección = mover GFX · arrastrar vacío = pan
        // - Ctrl+arrastrar = mover mapa · Alt+clic = alcance · Alt+arrastrar = mover mapa
        // - Pintar / resto: igual que mapa suelto
        if (mapCombined && tool == EditorTool.Select)
        {
            var alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
            _mapPressPos = Mouse.GetPosition(this);

            if (ctrl)
            {
                var mapKey = _vm.HitTestDocumentKey(wx, wy);
                if (mapKey is not null)
                {
                    if (!_vm.SelectedKeys.Contains(mapKey))
                        _vm.SelectKey(mapKey);
                    SetHoveredMapKey(null);
                    _dragKey = mapKey;
                    _draggingMap = true;
                    _mapDragMoved = false;
                    _dragTargetCell = null;
                    _combinedSelectPending = false;
                    _combinedPendingCell = null;
                    _combinedAltMapPending = false;
                    _combinedAltMapKey = null;
                    _movePending = false;
                    _moveGrabCellId = null;
                    _moveDocKey = null;
                    CaptureMouse();
                    return;
                }
            }

            if (alt)
            {
                var mapKey = _vm.HitTestDocumentKey(wx, wy);
                _combinedAltMapPending = true;
                _combinedAltMapKey = mapKey;
                _combinedSelectPending = false;
                _combinedPendingCell = null;
                _movePending = false;
                _moveGrabCellId = null;
                _moveDocKey = null;
                _draggingMap = false;
                _dragKey = null;
                _mapDragMoved = false;
                CaptureMouse();
                return;
            }

            var cellHit = _vm.MultiMap.HitTest(wx, wy, mosaicMode: true);

            // Same as floating MAPA: drag on selection moves GFX instead of panning.
            if (!ctrl &&
                cellHit is WorldCellHit selectedHit &&
                _vm.MultiMap.Selection.Any(s =>
                    s.DocumentKey == selectedHit.DocumentKey && s.CellId == selectedHit.CellId))
            {
                _movePending = true;
                _moveGrabCellId = selectedHit.CellId;
                _moveDocKey = selectedHit.DocumentKey;
                _combinedSelectPending = false;
                _combinedPendingCell = null;
                _combinedAltMapPending = false;
                _combinedAltMapKey = null;
                _draggingMap = false;
                _dragKey = null;
                CaptureMouse();
                return;
            }

            // Casilla "+" (sin mapa): clic = añadir · arrastrar = pan.
            if (cellHit is null)
            {
                var gridCell = HitWorldCell(wx, wy);
                if (gridCell is { } slot && _vm.IsCombinedAddSlot(slot.X, slot.Y))
                {
                    _pendingAddMap = true;
                    _pendingAddMapX = slot.X;
                    _pendingAddMapY = slot.Y;
                    _leftPressPos = Mouse.GetPosition(this);
                    _mapPressPos = _leftPressPos;
                    _combinedSelectPending = false;
                    _combinedPendingCell = null;
                    CaptureMouse();
                    return;
                }
            }

            _combinedPendingCell = cellHit;
            _combinedSelectPending = true;
            _combinedAltMapPending = false;
            _combinedAltMapKey = null;
            _movePending = false;
            _moveGrabCellId = null;
            _moveDocKey = null;
            _draggingMap = false;
            _dragKey = null;
            CaptureMouse();
            return;
        }

        if (tool == EditorTool.RectSelect)
        {
            _editRectDragging = true;
            _vm.DispatchMultiMapBeginRectSelect(wx, wy);
            CaptureMouse();
            return;
        }

        // Expand editable lazily when the stroke starts on a neighbor map.
        var hit = _vm.MultiMap.HitTestAnyAndEnsureEditable(wx, wy, mosaicMode: true);
        if (hit is not WorldCellHit worldHit)
        {
            // Black margins / outside maps: drag pans the mosaic (never paint).
            _mapPressPos = Mouse.GetPosition(this);
            _combinedPendingCell = null;
            _combinedSelectPending = true;
            _combinedAltMapPending = false;
            _combinedAltMapKey = null;
            _movePending = false;
            _editStroking = false;
            CaptureMouse();
            return;
        }

        var cell = new WorldCellRef(worldHit.DocumentKey, worldHit.CellId);
        if (tool is EditorTool.Paint or EditorTool.Erase)
        {
            // Paint requires an active brush — never start a stroke that could keep painting on move.
            if (tool == EditorTool.Paint && host?.SelectedGfxId is null)
                return;

            _editStroking = true;
            _strokeDragArmed = false;
            _strokeOriginViewport = Mouse.GetPosition(this);
            _vm.DispatchMultiMapBeginStroke();
            CaptureMouse();
            // Single click paints exactly one cell; drag (past threshold) continues the stroke.
            _vm.DispatchMultiMapCellClick(cell, isDrag: false, ctrl);
            RedrawAll();
            return;
        }

        if (tool.IsCellModeTool())
        {
            _editStroking = true;
            _strokeDragArmed = false;
            _strokeOriginViewport = Mouse.GetPosition(this);
            host?.BeginMultiMapCellModeStroke(erase: false);
            CaptureMouse();
            _vm.DispatchMultiMapCellClick(cell, isDrag: false, ctrl, cellModeErase: false);
            RedrawMultiMapOverlays();
            return;
        }

        // Select / eyedropper / etc.
        _vm.DispatchMultiMapCellClick(cell, isDrag: false, ctrl);
        RedrawAll();
    }

    private bool IsLeftStrokeActive() =>
        _editStroking &&
        IsMouseCaptured &&
        Mouse.LeftButton == MouseButtonState.Pressed;

    private bool TryWorldToMapLocal(string? documentKey, double worldX, double worldY, out double localX, out double localY)
    {
        localX = 0;
        localY = 0;
        if (documentKey is null || _vm?.World is null) return false;

        var placement = _vm.World.Placements.FirstOrDefault(p => p.DocumentKey == documentKey);
        var doc = _vm.MultiMap.GetDocument(documentKey);
        if (placement is null || doc is null) return false;

        var (rx, ry, _, _) = WorldGeometry.GetMapRect(placement.WorldX, placement.WorldY, doc, mosaicMode: true);
        localX = worldX - rx;
        localY = worldY - ry;
        return true;
    }

    private void CancelPointerStroke(bool finish)
    {
        _scene20WorldDragging=false;_scene20WorldDelta=default;
        if (_viewPanPending)
        {
            _viewPanPending = false;
            Cursor = Cursors.Arrow;
        }

        if (_movingSelection)
        {
            _movingSelection = false;
            _movePending = false;
            _moveGrabCellId = null;
            _moveDocKey = null;
            if (finish)
                _vm?.EditorHost?.CommitSelectionMove();
            else
                _vm?.EditorHost?.CancelSelectionMove();
            Cursor = Cursors.Arrow;
        }
        else if (_movePending)
        {
            _movePending = false;
            _moveGrabCellId = null;
            _moveDocKey = null;
        }

        if (!_editStroking && !_editErasing && !_editRectDragging && !_combinedSelectPending && !_movingSelection && !_movePending)
        {
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            return;
        }

        if (_editStroking || _editErasing)
        {
            if (finish)
                _vm?.DispatchMultiMapFinishStroke();
            _editStroking = false;
            _editErasing = false;
            _strokeDragArmed = false;
        }

        if (_editRectDragging)
            _editRectDragging = false;

        _combinedSelectPending = false;
        _combinedPendingCell = null;
        _combinedAltMapPending = false;
        _combinedAltMapKey = null;

        if (IsMouseCaptured)
            ReleaseMouseCapture();
    }

    private void Viewport_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
            _spaceDown = true;

        if (e.Key == Key.Escape && _vm?.EditorHost?.IsPasteArmed == true)
        {
            _vm.EditorHost.CancelPasteArmed();
            e.Handled = true;
            return;
        }

        if (_vm?.IsMultiMapEditMode == true)
        {
            if (e.Key == Key.Escape)
            {
                if (_movingSelection || _movePending)
                {
                    _movingSelection = false;
                    _movePending = false;
                    _moveGrabCellId = null;
                    _moveDocKey = null;
                    _vm.EditorHost?.CancelSelectionMove();
                    if (IsMouseCaptured)
                        ReleaseMouseCapture();
                    Cursor = Cursors.Arrow;
                    RedrawAll();
                    e.Handled = true;
                    return;
                }

                CancelPointerStroke(finish: true);
                RedrawAll();
                e.Handled = true;
            }
            if (e.Key == Key.Delete)
            {
                _vm.DispatchMultiMapDelete();
                RedrawAll();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Delete && _vm is not null)
        {
            _vm.RemoveCommand.Execute(null);
            e.Handled = true;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
        {
            FitAll();
            e.Handled = true;
        }
        if (e.Key == Key.Enter && _vm?.HasSingleSelection == true)
        {
            _ = _vm.OpenSelectedMapAsync();
            e.Handled = true;
        }
    }

    private void Viewport_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
            _spaceDown = false;
    }

    /// <summary>
    /// Combinado / edición multimapa + Construir/Borrar: right-click removes GFX instead of the world context menu.
    /// </summary>
    private bool TryBeginCombinedErase(Point viewportPos, double wx, double wy)
    {
        var host = _vm?.EditorHost;
        var tool = host?.Tool ?? EditorTool.Select;
        if (tool is not EditorTool.Paint and not EditorTool.Erase && !tool.IsCellModeTool())
            return false;

        var hit = _vm!.MultiMap.HitTestAnyAndEnsureEditable(wx, wy, mosaicMode: true);
        if (hit is not WorldCellHit worldHit)
            return true; // swallow the menu on empty margins

        var cell = new WorldCellRef(worldHit.DocumentKey, worldHit.CellId);
        if (tool == EditorTool.Paint)
        {
            if (host is null || !host.TryEraseActiveBrushAtWorldCell(cell))
                return true;
        }
        else if (tool.IsCellModeTool())
        {
            host?.BeginMultiMapCellModeStroke(erase: true);
            host?.HandleMultiMapCellClick(cell, isDrag: false, ctrl: false, cellModeErase: true);
        }
        else if (host is not null)
        {
            host.BeginMultiMapEraseStroke(matchBrushOnly: false);
            host.HandleMultiMapEraseClick(cell, matchBrushOnly: host.EraseOnlySelectedGfx);
        }

        _editErasing = true;
        _strokeDragArmed = false;
        _strokeOriginViewport = viewportPos;
        CaptureMouse();
        RedrawAll();
        return true;
    }

    private (int X, int Y)? HitWorldCell(double worldPixelX, double worldPixelY)
    {
        if (_vm?.World is null) return null;
        var mosaic = _vm.MosaicMode || _vm.IsMultiMapEditMode;
        if(_vm.World.HasGrid && !_vm.IsScratchCombined)
            return WorldGeometry.HitTestUnboundedGridSlot(worldPixelX,worldPixelY,mosaic);
        var entries = _vm.World.Placements
            .Where(p => _vm.World.Documents.ContainsKey(p.DocumentKey))
            .Select(p => (p.WorldX, p.WorldY, _vm.World.Documents[p.DocumentKey].Document));
        var hit = WorldGeometry.HitTestWorldCell(worldPixelX, worldPixelY, entries, mosaic);
        if (hit is not null) return hit;
        return _vm.HitTestGridCell(worldPixelX, worldPixelY)
            ?? WorldGeometry.HitTestUnboundedGridSlot(worldPixelX,worldPixelY,mosaic);
    }

    private void ShowContextMenu(Point viewportPos)
    {
        if (_vm is null) return;
        var (wx, wy) = ToWorldPixel(viewportPos);
        var key = _vm.HitTestDocumentKey(wx, wy);
        var menu = new ContextMenu();

        if (key is not null)
        {
            _vm.SelectKey(key);
            if (_vm.IsScratchCombined)
            {
                AddMenu(menu, "Quitar del combinado", () => _vm.RemoveSelected());
                AddMenu(menu, "Centrar", FitAll);
            }
            else
            {
                var occupiedPlacement=_vm.World?.Placements.FirstOrDefault(p=>p.DocumentKey==key);
                if(occupiedPlacement is not null && _vm.EditorHost is { } quickHost)
                    AddMenu(menu,"Reemplazar Map ID aqui...",async()=>await quickHost.PromptLoadMapIdFromDatabaseAtAsync(occupiedPlacement.WorldX,occupiedPlacement.WorldY,_vm));
                AddMenu(menu, "Abrir mapa", async () => await _vm.OpenSelectedMapAsync());
                AddMenu(menu, "Cambiar coordenadas...", () => _vm.PromptChangeCoordinates(key));
                AddMenu(menu, "Duplicar mapa", () => _vm.DuplicateSelected());
                AddMenu(menu, "Copiar", () => _vm.CopySelected());
                menu.Items.Add(new Separator());
                AddMenu(menu, "Quitar del Mundo", () => _vm.RemoveSelected());
                AddMenu(menu, "Centrar", FitAll);
            }
        }
        else
        {
            var empty = HitWorldCell(wx, wy);
            if (empty is { } cell
                && _vm.IsCellEmpty(cell.X, cell.Y)
                && !_vm.IsScratchCombined)
            {
                AddMenu(menu, "Cargar Map ID desde BD…",
                    async () =>
                    {
                        if (_vm.EditorHost is { } host)
                            await host.PromptLoadMapIdFromDatabaseAtAsync(cell.X, cell.Y, _vm);
                    });
                AddMenu(menu, "Crear mapa nuevo…",
                    async () =>
                    {
                        if (_vm.EditorHost is { } host)
                            await host.CreateNewMapAtWorldCellAsync(cell.X, cell.Y);
                    });
                AddMenu(menu, "Añadir mapa desde Library…",
                    () => _vm.AddMapFromLibrary(cell.X, cell.Y));
                menu.Items.Add(new Separator());
            }

            AddMenu(menu, "Pegar", () => _vm.PasteAtWorldCell(empty));
        }

        menu.IsOpen = true;
    }

    private static void AddMenu(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private static void AddMenu(ContextMenu menu, string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }
}

internal static class CanvasChildrenExtensions
{
    public static void RemoveWhere(this UIElementCollection children, Func<UIElement, bool> predicate)
    {
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (children[i] is UIElement el && predicate(el))
                children.RemoveAt(i);
        }
    }
}
