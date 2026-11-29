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

    public ObjectPlacementView(Func<string?> getRoot, Func<Task> refreshMaps)
    {
        _getRoot = getRoot;
        _refreshMaps = refreshMaps;
        InitializeComponent();
    }

    private async void LoadCatalog(object sender, RoutedEventArgs e)
    {
        try
        {
            var root = _getRoot() ?? throw new InvalidOperationException("Selecciona la biblioteca en Mapas.");
            if (root == _root && _catalog is not null)
                return;
            Status.Text = "Cargando catálogo de Objects…";
            var result = await Task.Run(() => AstriaGfxCatalogBuilder.Build(root, applyObjectPlacements: false));
            _root = root;
            _catalog = result.Catalog;
            Objects.ItemsSource = _catalog.Enumerate(GfxCategory.Object).Select(item => item.Id).Order().ToArray();
            Status.Text = "Escribe un ID o arrastra un objeto desde el catálogo flotante.";
            SearchObject(SearchId, null!);
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
    }

    private void SearchObject(object sender, TextChangedEventArgs e)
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

    private void SelectObject(object sender, SelectionChangedEventArgs e)
    {
        _source = null;
        _bitmap = null;
        _edit = null;
        try
        {
            if (_root is null || Objects.SelectedItem is not int id
                || _catalog?.TryGetObject(id, out var source) != true || source is null)
                return;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            using var stream = File.OpenRead(source.FilePath);
            _sourceHash = SHA256.HashData(stream);
            stream.Position = 0;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            var path = ObjectPlacementOverride.ProfilePath(_root, id);
            _loadedProfile = File.Exists(path) ? File.ReadAllText(path) : null;
            var (x, y) = GfxPlacementMath.ResolveAnchor(source.Anchor?.X, source.Anchor?.Y,
                source.PlacementWidth, source.PlacementHeight);
            _edit = _loadedProfile is null ? new(x, y, 0, 0, 0, x, y, 0, 0, Guid.Empty)
                : JsonSerializer.Deserialize<ObjectPlacementOverride>(_loadedProfile)
                  ?? throw new InvalidDataException("Perfil de colocación inválido.");
            _bitmap = bitmap;
            _source = source;
            WriteFields();
            Status.Text = $"GFX {id} · {source.Folder} · {source.PlacementWidth} × {source.PlacementHeight}";
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
        }
        finally
        {
            DrawPreview();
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

    private void DrawPreview()
    {
        if (Preview is null)
            return;
        Preview.Children.Clear();
        if (_source is null || _bitmap is null || _edit is not { } edit)
            return;

        _zoom = Math.Clamp(Math.Min(Preview.ActualWidth, Preview.ActualHeight)
            / Math.Max(300, Math.Max(SourceRect.Width, SourceRect.Height) * 2.4), 0.02, 2);
        var cells = IsoGeometry.BuildCellCorners(21, 21);
        var middle = cells[cells.Length / 2];
        var origin = GfxPlacementMath.CalculateDrawPlacement(middle, 1, 1, 0, 0, false, 0, true);
        _center = new Point(Preview.ActualWidth / 2, Preview.ActualHeight / 2);
        Point Screen(IsoGeometry.Point point) =>
            new(_center.X + (point.X - origin.X) * _zoom, _center.Y + (point.Y - origin.Y) * _zoom);
        var geometry = new StreamGeometry();
        using (var grid = geometry.Open())
        {
            foreach (var cell in cells)
            {
                grid.BeginFigure(Screen(cell.A), false, true);
                grid.PolyLineTo(new[] { Screen(cell.B), Screen(cell.C), Screen(cell.D) }, true, false);
            }
        }
        Preview.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = Brushes.SlateGray, Opacity = 0.45 });

        var placement = Placement(edit);
        placement.Scale(_zoom, _zoom);
        placement.Translate(_center.X, _center.Y);
        Preview.Children.Add(new Image
        {
            Source = _bitmap, Width = SourceRect.Width, Height = SourceRect.Height,
            Stretch = Stretch.Fill, RenderTransform = new MatrixTransform(placement),
            Cursor = Cursors.SizeAll,
        });
        var pivot = placement.Transform(new Point(edit.AnchorX, edit.AnchorY));
        if ((pivot - _center).Length > 1)
            AddGuide(new LineGeometry(_center, pivot), Brushes.White, 1.5);

        var cellRing = new EllipseGeometry(_center, 15, 15);
        AddGuide(cellRing, Brushes.Black, 5);
        AddGuide(cellRing, Brushes.DeepSkyBlue, 2.5);

        var cross = new GeometryGroup();
        cross.Children.Add(new LineGeometry(
            pivot - new Vector(10, 0), pivot + new Vector(10, 0)));
        cross.Children.Add(new LineGeometry(
            pivot - new Vector(0, 10), pivot + new Vector(0, 10)));
        AddGuide(cross, Brushes.Black, 6);
        AddGuide(cross, Brushes.Orange, 3);
    }

    private void AddGuide(Geometry geometry, Brush color, double thickness)
    {
        Preview.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geometry,
            Stroke = color,
            StrokeThickness = thickness,
            IsHitTestVisible = false,
        });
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


