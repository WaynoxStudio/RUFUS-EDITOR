using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RufusMapEditor.Domain.Gfx;
using RufusMapEditor.LegacyCompatibility.Gfx;
using RufusMapEditor.Rendering;
using RufusMapEditor.App;
using Path = System.IO.Path;

namespace RufusMapEditor.Admin.Views;

public partial class ObjectPlacementView : UserControl
{
    private readonly Func<string?> _getRoot;
    private readonly Func<Task> _refreshMaps;
    private IGfxCatalog? _catalog;
    private string? _root;
    private GfxResource? _source;
    private BitmapImage? _bitmap;
    private ObjectPlacementOverride? _edit;
    private string? _loadedProfile;
    private byte[]? _sourceHash;
    private ObjectPlacementOverride? _dragStart;
    private Point _mouseStart;
    private Point _center;
    private double _zoom = 1;
    private bool _updating;

    private readonly DispatcherTimer _searchDebounce = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly Dictionary<string, Task<GfxCatalogBuildResult>> _catalogLoads = new(StringComparer.OrdinalIgnoreCase);
    private long _catalogVersion;
    private long _selectionVersion;
    private CancellationTokenSource? _selectionCancellation;
    private readonly object _imageCacheGate = new();
    private readonly Dictionary<ImageKey, LinkedListNode<CachedImage>> _imageCache = new();
    private readonly LinkedList<CachedImage> _imageLru = new();
    private long _imageCacheBytes;
    private const long ImageCacheLimit = 64L * 1024 * 1024;
    private const int ImageCacheCount = 8;
    private readonly record struct ImageKey(string Path, long Length, long WriteTicks);
    private sealed record CachedImage(ImageKey Key, BitmapImage Bitmap, byte[] Sha256, long Bytes);
    private sealed record SelectionPayload(CachedImage Image, string? Profile);
    private Image? _previewImage;
    private System.Windows.Shapes.Path? _gridPath;
    private readonly MatrixTransform _imageTransform = new();
    private readonly List<System.Windows.Shapes.Path> _guides = new();
    private (double Width, double Height, double Zoom)? _gridLayout;

    public ObjectPlacementView(Func<string?> getRoot, Func<Task> refreshMaps)
    {
        _getRoot = getRoot;
        _refreshMaps = refreshMaps;
        InitializeComponent();
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); SelectSearchId(); };
        Unloaded += (_, _) =>
        {
            _searchDebounce.Stop();
            ++_catalogVersion;
            CancelSelection();
            _dragStart = null;
            if (Preview.IsMouseCaptured) Preview.ReleaseMouseCapture();
        };
    }

    private static string? NormalizeRoot(string? root) => string.IsNullOrWhiteSpace(root) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private async void LoadCatalog(object sender, RoutedEventArgs e)
    {
        var version = ++_catalogVersion;
        try
        {
            var root = NormalizeRoot(_getRoot()) ?? throw new InvalidOperationException("Selecciona la biblioteca en Mapas.");
            if (string.Equals(root, _root, StringComparison.OrdinalIgnoreCase) && _catalog is not null)
            {
                // A different pending root may have cleared the previous preview.
                // Restore this root's selection without rebuilding its catalog.
                if (_source is null && Objects.SelectedItem is int)
                    SelectObject(Objects, null!);
                return;
            }
            CancelSelection();
            ClearSelectionState();
            Objects.IsEnabled = false;
            Status.Text = "Cargando catálogo de Objects…";
            // Loaded can fire repeatedly while the same scan is still running.
            // Share that scan, but only the newest request may publish it.
            if (!_catalogLoads.TryGetValue(root, out var pending))
            {
                pending = Task.Run(() => AstriaGfxCatalogBuilder.Build(root, applyObjectPlacements: false));
                _catalogLoads.Add(root, pending);
            }
            GfxCatalogBuildResult result;
            try { result = await pending; }
            finally
            {
                if (_catalogLoads.TryGetValue(root, out var current) && ReferenceEquals(current, pending))
                    _catalogLoads.Remove(root);
            }
            if (version != _catalogVersion || !string.Equals(root, NormalizeRoot(_getRoot()), StringComparison.OrdinalIgnoreCase))
                return;
            _root = root;
            _catalog = result.Catalog;
            Objects.ItemsSource = _catalog.Enumerate(GfxCategory.Object).Select(item => item.Id).Order().ToArray();
            Status.Text = "Escribe un ID o arrastra un objeto desde el catálogo flotante.";
            SelectSearchId();
        }
        catch (Exception ex)
        {
            if (version == _catalogVersion) Status.Text = ex.Message;
        }
        finally
        {
            if (version == _catalogVersion) Objects.IsEnabled = true;
        }
    }

    private void SearchObject(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Stop();
        if (_catalog is not null) _searchDebounce.Start();
    }

    private void SelectSearchId()
    {
        if (_catalog is not null && int.TryParse(SearchId.Text, out var id)
            && _catalog.TryGetObject(id, out _))
            Objects.SelectedItem = id;
    }

    private void CatalogDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(FloatingCatalogWindow.ObjectDragFormat) is int id
            && _catalog?.TryGetObject(id, out _) == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void CatalogDrop(object sender, DragEventArgs e)
    {
        CatalogDragOver(sender, e);
        if (e.Effects == DragDropEffects.Copy && e.Data.GetData(FloatingCatalogWindow.ObjectDragFormat) is int id)
        {
            Objects.SelectedItem = id;
            SearchId.Text = id.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void CancelSelection()
    {
        ++_selectionVersion;
        _selectionCancellation?.Cancel();
        _selectionCancellation?.Dispose();
        _selectionCancellation = null;
    }

    private CachedImage LoadImage(GfxResource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(source.FilePath);
        var key = new ImageKey(Path.GetFullPath(source.FilePath).ToUpperInvariant(), info.Length, info.LastWriteTimeUtc.Ticks);
        lock (_imageCacheGate)
        {
            if (_imageCache.TryGetValue(key, out var hit))
            {
                _imageLru.Remove(hit);
                _imageLru.AddFirst(hit);
                return hit.Value;
            }
        }
        using var stream = File.OpenRead(source.FilePath);
        var checksum = SHA256.HashData(stream);
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        token.ThrowIfCancellationRequested();
        info.Refresh();
        if (info.Length != key.Length || info.LastWriteTimeUtc.Ticks != key.WriteTicks)
            throw new IOException("La imagen cambió mientras se cargaba. Vuelve a seleccionarla.");
        var image = new CachedImage(key, bitmap, checksum, checked((long)bitmap.PixelWidth * bitmap.PixelHeight * 4));
        if (image.Bytes <= ImageCacheLimit)
        {
            lock (_imageCacheGate)
            {
                if (_imageCache.TryGetValue(key, out var existing)) return existing.Value;
                var node = _imageLru.AddFirst(image);
                _imageCache.Add(key, node);
                _imageCacheBytes += image.Bytes;
                while (_imageCache.Count > ImageCacheCount || _imageCacheBytes > ImageCacheLimit)
                {
                    var last = _imageLru.Last!;
                    _imageLru.RemoveLast();
                    _imageCache.Remove(last.Value.Key);
                    _imageCacheBytes -= last.Value.Bytes;
                }
            }
        }
        return image;
    }

    private void ClearSelectionState()
    {
        _source = null;
        _bitmap = null;
        _edit = null;
        _loadedProfile = null;
        _sourceHash = null;
        _dragStart = null;
        if (Preview.IsMouseCaptured) Preview.ReleaseMouseCapture();
        DrawPreview();
    }

    private async void SelectObject(object sender, SelectionChangedEventArgs e)
    {
        CancelSelection();
        var version = _selectionVersion;
        ClearSelectionState();
        try
        {
            if (_root is not { } root || Objects.SelectedItem is not int id
                || _catalog?.TryGetObject(id, out var source) != true || source is null)
                return;
            var cancellation = new CancellationTokenSource();
            _selectionCancellation = cancellation;
            var token = cancellation.Token;
            Status.Text = $"Cargando GFX {id}…";
            var loaded = await Task.Run(() =>
            {
                var image = LoadImage(source, token);
                token.ThrowIfCancellationRequested();
                var path = ObjectPlacementOverride.ProfilePath(root, id);
                var profile = File.Exists(path) ? File.ReadAllText(path) : null;
                token.ThrowIfCancellationRequested();
                return new SelectionPayload(image, profile);
            }, token);
            if (token.IsCancellationRequested || version != _selectionVersion || Objects.SelectedItem is not int currentId
                || currentId != id || !string.Equals(root, _root, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(root, NormalizeRoot(_getRoot()), StringComparison.OrdinalIgnoreCase))
                return;
            var (x, y) = GfxPlacementMath.ResolveAnchor(source.Anchor?.X, source.Anchor?.Y,
                source.PlacementWidth, source.PlacementHeight);
            var edit = loaded.Profile is null ? new ObjectPlacementOverride(x, y, 0, 0, 0, x, y, 0, 0, Guid.Empty)
                : JsonSerializer.Deserialize<ObjectPlacementOverride>(loaded.Profile)
                  ?? throw new InvalidDataException("Perfil de colocación inválido.");
            _loadedProfile = loaded.Profile;
            _sourceHash = loaded.Image.Sha256;
            _edit = edit;
            _bitmap = loaded.Image.Bitmap;
            _source = source;
            WriteFields();
            Status.Text = $"GFX {id} · {source.Folder} · {source.PlacementWidth} × {source.PlacementHeight}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (version == _selectionVersion) Status.Text = ex.Message;
        }
        finally
        {
            if (version == _selectionVersion) DrawPreview();
        }
    }

    private void WriteFields()
    {
        if (_edit is not { } edit)
            return;
        _updating = true;
        AnchorX.Text = edit.AnchorX.ToString(CultureInfo.CurrentCulture);
        AnchorY.Text = edit.AnchorY.ToString(CultureInfo.CurrentCulture);
        OffsetX.Text = edit.OffsetX.ToString(CultureInfo.CurrentCulture);
        OffsetY.Text = edit.OffsetY.ToString(CultureInfo.CurrentCulture);
        Angle.Text = edit.Angle.ToString("0.##", CultureInfo.CurrentCulture);
        _updating = false;
    }

    private void ReadFields(object sender, TextChangedEventArgs e)
    {
        if (!_updating && TryReadFields())
            DrawPreview();
    }

    private bool TryReadFields()
    {
        if (_edit is not { } edit || !TryPixel(AnchorX.Text, out var ax)
            || !TryPixel(AnchorY.Text, out var ay) || !TryPixel(OffsetX.Text, out var x)
            || !TryPixel(OffsetY.Text, out var y) || !double.TryParse(Angle.Text, out var angle)
            || !double.IsFinite(angle))
            return false;
        _edit = edit with { AnchorX = ax, AnchorY = ay, OffsetX = x, OffsetY = y, Angle = angle % 360 };
        return true;
    }

    private static bool TryPixel(string text, out int value) =>
        int.TryParse(text, out value) && value is >= -100000 and <= 100000;

    private Rect SourceRect => new(0, 0, _source!.PlacementWidth, _source.PlacementHeight);

    private static Matrix Placement(ObjectPlacementOverride edit)
    {
        var matrix = Matrix.Identity;
        matrix.Translate(-edit.AnchorX, -edit.AnchorY);
        matrix.Rotate(edit.Angle);
        matrix.Translate(edit.OffsetX, edit.OffsetY);
        return matrix;
    }

    private void RefreshPreview(object sender, SizeChangedEventArgs e) => DrawPreview();

    private void EnsurePreviewVisuals()
    {
        if (_previewImage is not null) return;
        _gridPath = new System.Windows.Shapes.Path { Stroke = Brushes.SlateGray, Opacity = 0.45, IsHitTestVisible = false };
        _previewImage = new Image { Stretch = Stretch.Fill, RenderTransform = _imageTransform, Cursor = Cursors.SizeAll };
        Preview.Children.Add(_gridPath);
        Preview.Children.Add(_previewImage);
        foreach (var (color, width) in new[] { (Brushes.White, 1.5), (Brushes.Black, 5.0), (Brushes.DeepSkyBlue, 2.5), (Brushes.Black, 6.0), (Brushes.Orange, 3.0) })
        {
            var guide = new System.Windows.Shapes.Path { Stroke = color, StrokeThickness = width, IsHitTestVisible = false };
            _guides.Add(guide);
            Preview.Children.Add(guide);
        }
    }

    private void DrawPreview()
    {
        if (Preview is null) return;
        EnsurePreviewVisuals();
        var visible = _source is not null && _bitmap is not null && _edit is not null;
        _previewImage!.Visibility = _gridPath!.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (var guide in _guides) guide.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible || _edit is not { } edit)
        {
            _previewImage.Source = null;
            return;
        }
        _zoom = Math.Clamp(Math.Min(Preview.ActualWidth, Preview.ActualHeight)
            / Math.Max(300, Math.Max(SourceRect.Width, SourceRect.Height) * 2.4), 0.02, 2);
        _center = new Point(Preview.ActualWidth / 2, Preview.ActualHeight / 2);
        var layout = (Preview.ActualWidth, Preview.ActualHeight, _zoom);
        if (_gridLayout != layout)
        {
            var cells = IsoGeometry.BuildCellCorners(21, 21);
            var middle = cells[cells.Length / 2];
            var origin = GfxPlacementMath.CalculateDrawPlacement(middle, 1, 1, 0, 0, false, 0, true);
            Point Screen(IsoGeometry.Point point) =>
                new(_center.X + (point.X - origin.X) * _zoom, _center.Y + (point.Y - origin.Y) * _zoom);
            var geometry = new StreamGeometry();
            using (var grid = geometry.Open())
                foreach (var cell in cells)
                {
                    grid.BeginFigure(Screen(cell.A), false, true);
                    grid.PolyLineTo(new[] { Screen(cell.B), Screen(cell.C), Screen(cell.D) }, true, false);
                }
            geometry.Freeze();
            _gridPath.Data = geometry;
            _gridLayout = layout;
        }
        var placement = Placement(edit);
        placement.Scale(_zoom, _zoom);
        placement.Translate(_center.X, _center.Y);
        _imageTransform.Matrix = placement;
        _previewImage.Source = _bitmap;
        _previewImage.Width = SourceRect.Width;
        _previewImage.Height = SourceRect.Height;
        var pivot = placement.Transform(new Point(edit.AnchorX, edit.AnchorY));
        _guides[0].Data = (pivot - _center).Length > 1 ? new LineGeometry(_center, pivot) : null;
        var ring = new EllipseGeometry(_center, 15, 15);
        _guides[1].Data = _guides[2].Data = ring;
        var cross = new GeometryGroup();
        cross.Children.Add(new LineGeometry(pivot - new Vector(10, 0), pivot + new Vector(10, 0)));
        cross.Children.Add(new LineGeometry(pivot - new Vector(0, 10), pivot + new Vector(0, 10)));
        _guides[3].Data = _guides[4].Data = cross;
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (_edit is null || e.OriginalSource is not Image)
            return;
        _dragStart = _edit;
        _mouseStart = e.GetPosition(Preview);
        if (!Preview.CaptureMouse())
            _dragStart = null;
        e.Handled = true;
    }

    private void MoveDrag(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        var mouse = e.GetPosition(Preview);
        var delta = (mouse - _mouseStart) / _zoom;
        if (DragMode.SelectedIndex == 1)
        {
            var inverse = Matrix.Identity;
            inverse.Rotate(-start.Angle);
            var local = inverse.Transform(delta);
            _edit = start with { AnchorX = start.AnchorX - Snap(local.X), AnchorY = start.AnchorY - Snap(local.Y) };
        }
        else if (DragMode.SelectedIndex == 2)
        {
            var pivot = _center + new Vector(start.OffsetX * _zoom, start.OffsetY * _zoom);
            var rotation = Vector.AngleBetween(_mouseStart - pivot, mouse - pivot);
            if (double.IsFinite(rotation))
                _edit = start with { Angle = Math.Round((start.Angle + rotation) % 360, 2) };
        }
        else
        {
            _edit = start with { OffsetX = start.OffsetX + Snap(delta.X), OffsetY = start.OffsetY + Snap(delta.Y) };
        }
        WriteFields();
        DrawPreview();
    }

    private static int Snap(double value) => (int)Math.Round(value);

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        Preview.ReleaseMouseCapture();
    }

    private void SavePlacement(object sender, RoutedEventArgs e) => SaveObject(copy: false);

    private void SaveCopy(object sender, RoutedEventArgs e) => SaveObject(copy: true);

    private void SaveObject(bool copy)
    {
        if (_root is null || _source is null || _bitmap is null)
            return;
        if (!TryReadFields() || _edit is not { } edit)
        {
            Status.Text = "Revisa las coordenadas y el ángulo.";
            return;
        }

        var sourcePath = ObjectPlacementOverride.ProfilePath(_root, _source.Id);
        try
        {
            var directory = Path.GetDirectoryName(sourcePath)!;
            Directory.CreateDirectory(directory);
            using var saveLock = new FileStream(Path.Combine(directory, "objects.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            using var source = File.OpenRead(_source.FilePath);
            var current = File.Exists(sourcePath) ? File.ReadAllText(sourcePath) : null;
            if (current != _loadedProfile || !SHA256.HashData(source).SequenceEqual(_sourceHash!))
                throw new IOException("El objeto cambió mientras lo editabas. Vuelve a seleccionarlo.");

            var id = _source.Id;
            if (copy)
            {
                var latest = AstriaGfxCatalogBuilder.Build(_root, applyObjectPlacements: false).Catalog;
                do { id = checked(id + 1); }
                while (latest.TryGetObject(id, out _) || File.Exists(ObjectPlacementOverride.ProfilePath(_root, id)));
                if (MessageBox.Show($"Se guardará el GFX {id} en {_source.Folder}. ¿Crear copia?",
                        "Crear una copia", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
            }
            var path = ObjectPlacementOverride.ProfilePath(_root, id);

            var transform = new MatrixTransform(Placement(edit));
            var bounds = transform.TransformBounds(SourceRect);
            var left = Math.Floor(Math.Round(bounds.Left, 8));
            var top = Math.Floor(Math.Round(bounds.Top, 8));
            var width = (int)(Math.Ceiling(Math.Round(bounds.Right, 8)) - left);
            var height = (int)(Math.Ceiling(Math.Round(bounds.Bottom, 8)) - top);
            var scale = Math.Max(1, Math.Max(_bitmap.PixelWidth / SourceRect.Width, _bitmap.PixelHeight / SourceRect.Height));
            if (width * scale > 8192 || height * scale > 8192)
                throw new InvalidOperationException("La imagen transformada excede 8192 píxeles por lado.");
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.PushTransform(new ScaleTransform(scale, scale));
                drawing.PushTransform(new TranslateTransform(-left, -top));
                drawing.PushTransform(transform);
                drawing.DrawImage(_bitmap, SourceRect);
                drawing.Pop();
                drawing.Pop();
                drawing.Pop();
            }
            var rendered = new RenderTargetBitmap((int)Math.Ceiling(width * scale),
                (int)Math.Ceiling(height * scale), 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            var profile = edit with
            {
                RenderAnchorX = -(int)left, RenderAnchorY = -(int)top,
                Width = width, Height = height, Revision = Guid.NewGuid(),
            };
            var image = profile.ImagePath(_root, id);
            var pending = path + "." + profile.Revision.ToString("N") + ".tmp";
            var json = JsonSerializer.Serialize(profile);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rendered));
            string? createdCopy = null;
            try
            {
                using (var stream = new FileStream(image, FileMode.CreateNew))
                    encoder.Save(stream);
                File.WriteAllText(pending, json);
                if (copy)
                {
                    var target = Path.Combine(Path.GetDirectoryName(_source.FilePath)!,
                        id.ToString(CultureInfo.InvariantCulture) + Path.GetExtension(_source.FilePath));
                    using var output = new FileStream(target, FileMode.CreateNew);
                    createdCopy = target;
                    source.Position = 0;
                    source.CopyTo(output);
                }
                if (copy || current is null)
                    File.Move(pending, path);
                else
                    File.Replace(pending, path, path + "." + profile.Revision.ToString("N") + ".bak");
            }
            catch
            {
                if (createdCopy is not null) File.Delete(createdCopy);
                File.Delete(pending);
                File.Delete(image);
                throw;
            }
            if (copy)
            {
                _root = null;
                LoadCatalog(this, new RoutedEventArgs());
            }
            else
                _loadedProfile = json;
            _ = Dispatcher.InvokeAsync(_refreshMaps);
            Status.Text = $"GFX {id} guardado en la biblioteca.";
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
    }


}
