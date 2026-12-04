using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RufusMapEditor.App.Services;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.Admin.Views;

public partial class WearableAnchorView : UserControl
{
    private readonly Func<string?> _getLibraryRoot;
    private WearableCatalogSnapshot? _catalog;
    private WearableAsset? _asset;
    private WearableAnchorProfile? _profile;
    private WearableProfileStore? _store;
    private string? _profileSha, _clips, _playerExe;
    private NativeWearablePreviewSession? _session;
    private double[]? _nativeAnchor;
    private string? _anchorPath;
    private bool _updating, _dirty;
    private Point? _dragPoint;
    private Point? _pressPoint;
    private bool _hasDragged;
    private int _frameWidth, _frameHeight;
    private bool _runtimeReady, _bodyReady;
    private bool _pauseAfterReady;
    private int? _colorsBody;
    private string? _lastColorsSent;
    private string? _draftUrl;
    private readonly Dictionary<int,byte[]> _draftMovies = new();
    private int? _sentBody;
    private byte[]? _importBank;
    private WearableAssetIdentity? _importIdentity;
    private readonly Dictionary<int,string> _classNames = new();
    private CancellationTokenSource? _scanCancellation;
    private long _scanGeneration;
    private sealed record PendingPreview(NativeWearablePreviewSession Session, WearablePreviewFrame Frame);
    private PendingPreview? _pendingFrame;
    private Action<WearablePreviewFrame>? _frameReceiver;
    private Action<string,IReadOnlyDictionary<string,string>>? _eventReceiver;
    private string? _outfitContext;
    private int _frameDispatchPending;
    private const int CatalogPageSize = 12;
    private WearableAsset[] _filteredAssets = [];
    private int _catalogPage;
    private long _thumbnailGeneration;
    private CancellationTokenSource? _thumbnailCancellation;
    private NativeWearableThumbnailService? _catalogRenderer;
    private string? _catalogRendererKey;
    private DispatcherTimer? _searchDelay;
    private bool _autoLoadAttempted;

    private sealed class CatalogTile(WearableAsset asset) : INotifyPropertyChanged
    {
        public WearableAsset Asset { get; } = asset;
        public string Detail => Asset.SearchText;
        private ImageSource? _thumbnail;
        private string _previewStatus = "Cargando vista previa…";
        public ImageSource? Thumbnail { get => _thumbnail; set { _thumbnail = value; Changed(); } }
        public string PreviewStatus { get => _previewStatus; set { _previewStatus = value; Changed(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
    }

    public WearableAnchorView(Func<string?> getLibraryRoot)
    {
        InitializeComponent(); _getLibraryRoot = getLibraryRoot;
        Directions.ItemsSource = Enumerable.Range(0, 8).ToArray(); Directions.SelectedIndex = 0;
        var pf86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86); var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); _playerExe = new[] { Path.Combine(pf86,"Adobe","Adobe Flash CS6","Players","FlashPlayer.exe"), Path.Combine(pf,"Adobe","Adobe Flash CS6","Players","FlashPlayer.exe"), Path.Combine(pf86,"Adobe Flash CS6","Players","FlashPlayer.exe"), Path.Combine(pf,"Adobe Flash CS6","Players","FlashPlayer.exe") }.FirstOrDefault(File.Exists); PlayerInfo.Text = _playerExe is null ? "No se detectó Flash Player. Usa Cambiar reproductor para seleccionarlo." : $"Flash Player detectado automáticamente: {Path.GetFileName(_playerExe)}";
        Loaded += (_, _) =>
        {
            if (_autoLoadAttempted || _catalog is not null) return;
            _autoLoadAttempted = true;
            try { if (Directory.Exists(AppSettingsStore.Load().ClipsRootPath)) Scan_Click(this, new RoutedEventArgs()); }
            catch (Exception ex) { ShowError(ex); }
        };
        Unloaded += (_, _) => { _scanGeneration++; _scanCancellation?.Cancel(); _searchDelay?.Stop(); StopCatalogRenderer(release:true); ScanButton.IsEnabled = true; Stop(); };
    }
    private WearableBody? Body => Bodies.SelectedItem as WearableBody;
    private string Animation => Animations.SelectedItem as string ?? "";
    private string Direction => Directions.SelectedItem?.ToString() ?? "";
    private void ShowError(Exception ex) => Status.Text = ex.Message;
    private bool ConfirmDiscard() => !_dirty || MessageBox.Show("Hay ajustes locales sin guardar. ¿Descartarlos?", "Apariencias", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        try
        {
            StopCatalogRenderer(release:true); Stop();
            _asset = null; _profile = null; _profileSha = null; _dirty = false;
            long generation = ++_scanGeneration; _scanCancellation?.Cancel(); _scanCancellation?.Dispose(); _scanCancellation = new CancellationTokenSource(); var token = _scanCancellation.Token; ScanButton.IsEnabled = false;
            _clips = AppSettingsStore.Load().ClipsRootPath;
            if (string.IsNullOrWhiteSpace(_clips) || !Directory.Exists(_clips)) throw new IOException("Configura una carpeta clips válida en Configuración.");
            string? library = _getLibraryRoot();
            if (string.IsNullOrWhiteSpace(library)) throw new IOException("Selecciona una biblioteca local antes de editar.");
            _store = new WearableProfileStore(library);
            Status.Text = "Leyendo metadatos de accesorios y movimientos…";
            string clips = _clips; var catalog = await Task.Run(() => WearableNameCatalog.Enrich(WearableAssetCatalog.Scan(clips, token), clips, library, token), token);
            if (generation != _scanGeneration || token.IsCancellationRequested) return; _catalog = catalog;
            _classNames.Clear();
            string index = Path.Combine(_clips, "sprites", "sprites.xml");
            if (File.Exists(index))
            {
                WearableAssetCatalog.ValidateReadPath(_clips, index);
                foreach (var sprite in XDocument.Load(index).Descendants("type").Where(t => (string?)t.Attribute("name") == "Classes").Elements("sprite"))
                    if (int.TryParse((string?)sprite.Attribute("id"), out int id)) _classNames[id] = (string?)sprite.Attribute("name") ?? id.ToString();
            }
            BodyFilter_Click(this, new RoutedEventArgs());
            Filter(); int named = _catalog.Assets.Count(a => a.NameSources.Count > 0);
            Status.Text = $"{_catalog.Assets.Count} apariencias · {named} con nombre de catálogo · {_catalog.Assets.Count - named} identificadas por su enlace · {_catalog.Issues.Count} avisos. Busca por nombre o abre el catálogo.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowError(ex); }
        finally { ScanButton.IsEnabled = true; }
    }
    private void BodyFilter_Click(object sender, RoutedEventArgs e)
    {
        if (_catalog is null) return;
        _updating = true;
        Bodies.ItemsSource = _catalog.Bodies.Where(b => AllBodies.IsChecked == true || _classNames.ContainsKey(b.BodyGfx)).Select(b => b with { DisplayName = _classNames.TryGetValue(b.BodyGfx, out string? label) ? b.BodyGfx + " · " + label : b.BodyGfx.ToString() }).ToArray();
        Bodies.SelectedItem = Bodies.Items.Cast<WearableBody>().FirstOrDefault(b => b.BodyGfx == 10) ?? Bodies.Items.Cast<WearableBody>().FirstOrDefault();
        _updating = false; Context_Changed(Bodies, new SelectionChangedEventArgs(Selector.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
    }
    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        try
        {
            if (_store is null)
            {
                string? library = _getLibraryRoot();
                if (string.IsNullOrWhiteSpace(library)) throw new IOException("Selecciona una biblioteca local antes de importar.");
                _store = new WearableProfileStore(library);
            }
            var dialog = new OpenFileDialog { Title="Abrir SWF en memoria (sin copiarlo al cliente)", Filter="Película Flash|*.swf", CheckFileExists=true };
            if (dialog.ShowDialog() != true) return;
            if (new FileInfo(dialog.FileName).Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("SWF demasiado grande.");
            byte[] raw = File.ReadAllBytes(dialog.FileName); var doc = WearableSwfDocument.Read(raw);
            var exports = doc.Exports.Where(x => x.Key.Split('_').Length == 2 && new[]{"16","17","18","131","134"}.Contains(x.Key.Split('_')[0])).ToArray();
            if (exports.Length == 0) throw new InvalidDataException("No hay enlaces de sombrero, capa o mascota. No se inventará una identidad.");
            var list = new ListBox { ItemsSource=exports.Select(x=>x.Key).ToArray(), Margin=new Thickness(12), MinWidth=320, MinHeight=160 };
            var choose = new Button { Content="Elegir enlace", Margin=new Thickness(12), Padding=new Thickness(12,5,12,5) };
            var panel = new DockPanel(); DockPanel.SetDock(choose,Dock.Bottom); panel.Children.Add(choose);panel.Children.Add(list);
            var window = new Window { Owner=Window.GetWindow(this),Title="Elegir enlace del SWF importado",Content=panel,SizeToContent=SizeToContent.WidthAndHeight,WindowStartupLocation=WindowStartupLocation.CenterOwner };
            choose.Click+=(_,_)=>{if(list.SelectedItem is not null)window.DialogResult=true;};
            if(window.ShowDialog()!=true||list.SelectedItem is not string name)return;
            _importBank=raw;_importIdentity=new("sprites/accessories/imported/"+Path.GetFileName(dialog.FileName),doc.Sha256,name,Path.GetFullPath(dialog.FileName));
            var asset=new WearableAsset(_importIdentity,doc.Exports[name],doc.SpriteLabels.GetValueOrDefault(doc.Exports[name])??[]);
            _catalog = new WearableCatalogSnapshot((_catalog?.Assets??[]).Append(asset).ToArray(),_catalog?.Bodies??[],_catalog?.Issues??[]);
            Filter(); Assets.SelectedItem=asset;Status.Text="SWF abierto sólo en memoria. El paquete exportado puede conservar su fuente; no se ha copiado al cliente.";
        }
        catch(Exception ex){ShowError(ex);}
    }
    private void Filter()
    {
        if (_catalog is null) return;
        string search = Search.Text.Trim();
        var types = AssetType.SelectedIndex switch {1 => new[]{"17"}, 2 => new[]{"18","131"}, 3 => new[]{"16","134","17","18","131"}, _ => new[]{"16","134"}};
        var selected = Assets.SelectedItem as WearableAsset;
        _filteredAssets = _catalog.Assets.Where(a => types.Contains(a.Identity.ExportName.Split('_')[0]) &&
            CultureInfo.CurrentCulture.CompareInfo.IndexOf(a.SearchText, search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)
            .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Identity.BankRelativePath, StringComparer.Ordinal).ToArray();
        _updating = true;
        try { Assets.ItemsSource = _filteredAssets; if (selected is not null && _filteredAssets.Contains(selected)) Assets.SelectedItem = selected; }
        finally { _updating = false; }
        _catalogPage = 0; RefreshCatalogPage();
    }
    private void Type_Changed(object sender, SelectionChangedEventArgs e) { if (Assets is not null) Filter(); }
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (Assets is null || _catalog is null) return;
        _searchDelay ??= CreateSearchDelay(); _searchDelay.Stop(); _searchDelay.Start();
    }
    private DispatcherTimer CreateSearchDelay()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) => { timer.Stop(); Filter(); }; return timer;
    }
    private void OpenCatalog_Click(object sender, RoutedEventArgs e) => PreviewTabs.SelectedIndex = 1;
    private void PreviewTabs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, PreviewTabs) || CatalogCards is null) return;
        if (PreviewTabs.SelectedIndex == 1) { Stop(); RefreshCatalogPage(); }
        else StopCatalogRenderer();
    }
    private void PreviousCatalogPage_Click(object sender, RoutedEventArgs e) { if (_catalogPage > 0) { _catalogPage--; RefreshCatalogPage(); } }
    private void NextCatalogPage_Click(object sender, RoutedEventArgs e) { if ((_catalogPage + 1) * CatalogPageSize < _filteredAssets.Length) { _catalogPage++; RefreshCatalogPage(); } }
    private void RefreshCatalogPage()
    {
        if (CatalogCards is null) return;
        int pages = Math.Max(1, (_filteredAssets.Length + CatalogPageSize - 1) / CatalogPageSize);
        _catalogPage = Math.Clamp(_catalogPage, 0, pages - 1);
        var tiles = _filteredAssets.Skip(_catalogPage * CatalogPageSize).Take(CatalogPageSize).Select(a => new CatalogTile(a)).ToArray();
        CatalogCards.ItemsSource = tiles;
        CatalogPageInfo.Text = $"{_catalogPage + 1} / {pages} · {_filteredAssets.Length} elementos";
        PreviousCatalogPage.IsEnabled = _catalogPage > 0; NextCatalogPage.IsEnabled = _catalogPage + 1 < pages;
        _thumbnailCancellation?.Cancel(); _thumbnailCancellation?.Dispose(); _thumbnailCancellation = new();
        long generation = ++_thumbnailGeneration;
        if (PreviewTabs.SelectedIndex == 1) _ = RenderCatalogPageAsync(tiles, generation, _thumbnailCancellation.Token);
    }
    private async Task RenderCatalogPageAsync(CatalogTile[] tiles, long generation, CancellationToken token)
    {
        try
        {
            if (_clips is null || Body is null || string.IsNullOrWhiteSpace(_playerExe) || !File.Exists(_playerExe))
            { foreach (var tile in tiles) tile.PreviewStatus = "Elige personaje y reproductor para ver la miniatura."; return; }
            var body = Body;
            string key = _clips + "|" + _playerExe + "|" + body.BodyGfx + "|" + body.Sha256;
            if (_catalogRendererKey != key)
            {
                _catalogRenderer?.Dispose(); _catalogRenderer = new(_clips, _playerExe, body); _catalogRendererKey = key;
            }
            var renderer = _catalogRenderer!;
            foreach (var tile in tiles)
            {
                token.ThrowIfCancellationRequested();
                var rule = _store?.Load(tile.Asset.Identity)?.Profile.Resolve(body, "static", "2");
                byte[]? png;
                using (var cardDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cardDeadline.CancelAfter(TimeSpan.FromSeconds(8));
                    try { png = await renderer.RenderAsync(tile.Asset, 128, cardDeadline.Token, rule); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    { tile.PreviewStatus = "Vista previa no disponible"; continue; }
                }
                if (generation != _thumbnailGeneration || token.IsCancellationRequested) return;
                if (png is null) { tile.PreviewStatus = "Vista previa no disponible"; continue; }
                using var stream = new MemoryStream(png, false);
                var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                tile.Thumbnail = bitmap; tile.PreviewStatus = "";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (generation != _thumbnailGeneration) return;
            foreach (var tile in tiles.Where(t => t.Thumbnail is null)) tile.PreviewStatus = "Vista previa no disponible";
            ShowError(ex);
        }
    }
    private void StopCatalogRenderer(bool release = false)
    {
        _thumbnailGeneration++; _thumbnailCancellation?.Cancel(); _thumbnailCancellation?.Dispose(); _thumbnailCancellation = null;
        if (release) { _catalogRenderer?.Dispose(); _catalogRenderer = null; _catalogRendererKey = null; }
        else _catalogRenderer?.Stop();
    }
    private void CatalogCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WearableAsset asset }) return;
        SelectAndPreview(asset);
    }
    private void Asset_ListClick(object sender, MouseButtonEventArgs e)
    {
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null && !ReferenceEquals(node, Assets);
             node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ListBoxItem) { if (Assets.SelectedItem is WearableAsset asset) SelectAndPreview(asset); break; }
    }
    private void SelectAndPreview(WearableAsset asset)
    {
        Assets.SelectedItem = asset;
        if (!ReferenceEquals(_asset, asset)) return;
        PreviewTabs.SelectedIndex = 0;
        if (_session is null) Start_Click(this, new RoutedEventArgs());
    }
    private void Player_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Seleccionar reproductor Flash independiente", Filter = "Ejecutable Flash|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog() == true) { _playerExe = dialog.FileName; PlayerInfo.Text = $"Reproductor elegido: {Path.GetFileName(_playerExe)}"; Status.Text = "Reproductor seleccionado. La vista previa se inicia sólo al pulsar Iniciar."; }
    }
    private void Asset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Assets.SelectedItem is not WearableAsset selected) return;
        if (!ConfirmDiscard()) { _updating = true; Assets.SelectedItem = _asset; _updating = false; return; }
        try
        {
            _asset = selected; var saved = _store?.Load(selected.Identity);
            _profile = saved?.Profile ?? new WearableAnchorProfile { Asset = selected.Identity };
            _profileSha = saved?.FileSha256; _dirty = false;

            ClearAnchor(); LoadRule(); SendContext();
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private void Context_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        try
        {
            if (ReferenceEquals(sender, Bodies) || ReferenceEquals(sender, Directions)) RefreshAnimations();
            ClearAnchor(); LoadRule(); SendContext();
            if (ReferenceEquals(sender, Bodies) && PreviewTabs.SelectedIndex == 1) RefreshCatalogPage();
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private string NativeSide => Direction switch { "0" or "4" => "S", "1" or "3" => "R", "2" => "F", "5" or "7" => "L", "6" => "B", _ => "" };
    private bool HasNativeAnimation => Body is { } body && NativeSide.Length != 0 && Animation.Length != 0 && body.AnimationLabels.Contains(Animation + NativeSide, StringComparer.Ordinal);
    private void RefreshAnimations()
    {
        string previous = Animation, side = NativeSide;
        var available = side.Length == 0 ? [] : Body?.AnimationLabels.Where(label => label.Length > 1 && label.EndsWith(side, StringComparison.Ordinal)).Select(label => label[..^1]).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        bool before = _updating; _updating = true;
        try
        {
            Animations.ItemsSource = available;
            Animations.SelectedItem = available.FirstOrDefault(value => value == previous) ?? available.FirstOrDefault(value => value == "static") ?? available.FirstOrDefault();
        }
        finally { _updating = before; }
    }
    private void ClearAnchor() { _nativeAnchor = null; _anchorPath = null; AnchorInfo.Text = "Esperando anclaje nativo…"; AnchorInfo.ToolTip = null; SaveButton.IsEnabled = false; }
    private void LoadRule()
    {
        var rule = Body is { } body ? _profile?.Resolve(body, Animation, Direction) : null;
        var m = rule?.AdjustmentMatrix ?? [1d, 0, 0, 1, 0, 0];
        bool wasUpdating=_updating;_updating=true;
        try { OffsetX.Text = Format(m[4]); OffsetY.Text = Format(m[5]);
        Scale.Text = Format(Math.Sqrt(m[0] * m[0] + m[1] * m[1]) * 100); ScaleY.Text = Format(Math.Sqrt(m[2] * m[2] + m[3] * m[3]) * 100);
        Rotation.Text = Format(Math.Atan2(m[1], m[0]) * 180 / Math.PI); } finally {_updating=wasUpdating;}
    }
    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (PreviewTabs.SelectedIndex == 1) PreviewTabs.SelectedIndex = 0;
        if (_session is not null) return;
        try
        {
            if (_asset is null || Body is null || string.IsNullOrWhiteSpace(_clips)) throw new InvalidOperationException("Carga el catálogo y elige un accesorio y un personaje.");
            if (!HasNativeAnimation) throw new InvalidOperationException("Este cuerpo no exporta movimientos compatibles con esta dirección.");
            if (string.IsNullOrWhiteSpace(_playerExe)) throw new InvalidOperationException("Selecciona primero el reproductor Flash independiente.");
            StartButton.IsEnabled = false;
            var session = new NativeWearablePreviewSession(_clips, _playerExe);
            _session = session;
            _frameReceiver = frame => OnFrame(session,frame); _eventReceiver = (kind,values) => OnNativeEvent(session,kind,values);
            session.FrameReceived += _frameReceiver;
            session.EventReceived += _eventReceiver;
            await session.StartAsync();
            if (!ReferenceEquals(_session, session)) return;
            PreviewHint.Visibility = Visibility.Collapsed;
            Status.Text = "Vista previa local activa. Arrastra sobre el personaje o introduce un ajuste; guarda el perfil al terminar.";
        }
        catch (Exception ex) { Stop(); ShowError(ex); }
        finally { StartButton.IsEnabled = true; }
    }
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        StopCatalogRenderer(); Stop();
        foreach (var tile in CatalogCards.Items.OfType<CatalogTile>().Where(t => t.Thumbnail is null)) tile.PreviewStatus = "Vista detenida";
    }
    private void Stop()
    {
        var session = _session; _session = null; _runtimeReady = _bodyReady = _pauseAfterReady = false; _sentBody = _colorsBody = null; _draftUrl = null; _lastColorsSent = null;
        if (session is not null) { session.FrameReceived -= _frameReceiver; session.EventReceived -= _eventReceiver; session.Dispose(); }
        Preview.ReleaseMouseCapture(); _dragPoint = _pressPoint = null; _hasDragged = false; ClearAnchor();
        PreviewHint.Visibility = Visibility.Visible; StartButton.IsEnabled = true;
    }
    private void OnFrame(NativeWearablePreviewSession source, WearablePreviewFrame frame)
    {
        if (!ReferenceEquals(_session,source)) return;
        Interlocked.Exchange(ref _pendingFrame, new PendingPreview(source,frame));
        if (Interlocked.Exchange(ref _frameDispatchPending, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var pending = Interlocked.Exchange(ref _pendingFrame, null); var latest=pending?.Frame;
                if (pending is null || !ReferenceEquals(_session,pending.Session) || latest is null || latest.Width <= 0 || latest.Height <= 0 || latest.Bgra.Length != checked(latest.Width * latest.Height * 4)) return;
                _frameWidth = latest.Width; _frameHeight = latest.Height;
                var bitmap = BitmapSource.Create(latest.Width, latest.Height, 96, 96, PixelFormats.Bgra32, null, latest.Bgra, latest.Width * 4);
                bitmap.Freeze(); Preview.Source = bitmap;
            }
            finally { Interlocked.Exchange(ref _frameDispatchPending, 0); }
        });
    }
    private void OnNativeEvent(NativeWearablePreviewSession source,string kind, IReadOnlyDictionary<string, string> values)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_session,source)) return;
            try
            {
                if (kind is "error" or "bodyError" or "draftError" or "missingPose"
                    || (kind == "command" && values.GetValueOrDefault("ok") is "false" or "0"))
                {
                    ClearAnchor();
                    if (kind == "bodyError") { _bodyReady = false; _sentBody = null; }
                    string action = new string((values.GetValueOrDefault("action") ?? "").Where(char.IsAsciiLetterOrDigit).Take(32).ToArray());
                    Status.Text = kind switch
                    {
                        "bodyError" => "No se pudo cargar el personaje. Recarga el catálogo y vuelve a elegirlo.",
                        "draftError" => "No se pudo cargar la apariencia seleccionada. Comprueba el SWF fuente.",
                        "missingPose" => "Este personaje no dispone del movimiento elegido en esta dirección.",
                        "command" => "La vista previa rechazó la acción " + action + ". El perfil no se ha guardado.",
                        _ => "La vista previa encontró un error. El perfil no se ha guardado.",
                    };
                    System.Diagnostics.Trace.WriteLine("Wearable preview: " + kind + "; action=" + action);
                    return;
                }
                if (kind == "runtimeReady") { _runtimeReady = true; SendContext(); return; }
                if (kind == "bodyReady")
                {
                    if (Body is null || values.GetValueOrDefault("url") != Body.RelativePath) return;
                    _bodyReady = true; SendContext(); return;
                }
                if (kind != "capture" || !_bodyReady || Body is null || values.GetValueOrDefault("body") != Body.RelativePath || values.GetValueOrDefault("animation") != Animation || values.GetValueOrDefault("direction") != Direction) return;
                string prefix = "anchor" + Slot + "_";
                string? loaded = values.GetValueOrDefault(prefix+"loaded");
                if (_draftUrl is null || values.GetValueOrDefault(prefix+"draftUrl") != _draftUrl || (loaded != "true" && loaded != "1")) { ClearAnchor(); return; }
                if (!new[]{"artWidth","artHeight"}.All(axis => double.TryParse(values.GetValueOrDefault(prefix+axis), NumberStyles.Float, CultureInfo.InvariantCulture, out double dimension) && double.IsFinite(dimension) && dimension > 0)) return;
                if (!new[] { "a", "b", "c", "d", "tx", "ty", "sourcePath" }.All(k => values.ContainsKey(prefix+k))) { ClearAnchor(); AnchorInfo.Text="Este movimiento no expone un anclaje para el accesorio elegido."; return; }
                var m = new[] { "a", "b", "c", "d", "tx", "ty" }.Select(k => double.Parse(values[prefix + k], CultureInfo.InvariantCulture)).ToArray();
                string path = values.GetValueOrDefault(prefix + "sourcePath") ?? "";
                if (m.Any(v => !double.IsFinite(v)) || string.IsNullOrWhiteSpace(path)) return;
                _nativeAnchor = m; _anchorPath = path; AnchorInfo.Text = "X: " + Format(m[4]) + " · Y: " + Format(m[5]); AnchorInfo.ToolTip = path; SaveButton.IsEnabled = true;
                if (_pauseAfterReady && Playing.IsChecked != true)
                {
                    _pauseAfterReady = false;
                    source.SendCommand(new Dictionary<string,string>{{"action","play"},{"play","0"}});
                    source.SendCommand(new Dictionary<string,string>{{"action","capture"}});
                }
            }
            catch (Exception ex) { ClearAnchor(); _bodyReady = false; _sentBody = null; ShowError(ex); }
        });
    }
    private byte[] ReadBank()
    {
        if (_asset is null || _clips is null) throw new InvalidOperationException("No hay banco seleccionado.");
        if (_asset.Identity == _importIdentity && _importBank is not null) return _importBank;
        if (_asset.Identity.SourceFilePath is { } imported) { byte[] original = File.ReadAllBytes(imported); if (WearableSwfDocument.Hash(original) != _asset.Identity.BankSha256) throw new IOException("La fuente importada ha cambiado."); return original; }
        string path = Path.Combine(_clips, _asset.Identity.BankRelativePath.Replace('/', Path.DirectorySeparatorChar));
        WearableAssetCatalog.ValidateReadPath(_clips, path);
        byte[] bytes = File.ReadAllBytes(path);
        if (WearableSwfDocument.Hash(bytes) != _asset.Identity.BankSha256) throw new IOException("El banco ha cambiado. Recarga el catálogo.");
        return bytes;
    }
    private int Slot => _asset?.Identity.ExportName.Split('_')[0] switch { "16" or "134" => 1, "17" => 2, "18" or "131" => 3, _ => -1 };
    private void SendContext()
    {
        if (_session is null || !_runtimeReady || _asset is null || Body is null || !HasNativeAnimation) return;
        // A cold body/pose must execute its native timeline before it can be paused.
        // Stop only after a capture reports this exact loaded appearance and anchor.
        _pauseAfterReady = Playing.IsChecked != true;
        _session.SendCommand(new Dictionary<string,string>{{"action","play"},{"play","1"}});
        if (_sentBody != Body.BodyGfx)
        {
            _session.PinBody(Body); _sentBody = Body.BodyGfx; _bodyReady = false;
            _session.SendCommand(new Dictionary<string,string>{{"action","body"},{"body",Body.RelativePath}}); return;
        }
        if (!_bodyReady) return;
        string context=Body.BodyGfx+"/"+Animation+"/"+Direction;
        if(_outfitContext!=context)
        {
            foreach(int other in _draftMovies.Keys.Where(x=>x!=Slot).ToArray())
            {
                _session.SendCommand(new Dictionary<string,string>{{"action","accessory"},{"slot",other.ToString()},{"gfx",""}});
                _draftMovies.Remove(other);
            }
            _outfitContext=context;
        }
        _draftMovies[Slot] = WearableDraftMovie.Build(ReadBank(), _asset.CharacterId);
        foreach (var entry in _draftMovies)
        {
            string url = _session.SetDraft(entry.Key,entry.Value); if(entry.Key==Slot)_draftUrl=url;
            _session.SendCommand(new Dictionary<string,string>{{"action","draft"},{"slot",entry.Key.ToString()},{"url",url}});
        }
        _session.SendCommand(new Dictionary<string,string>{{"action","pose"},{"name",Animation},{"direction",Direction}});
        _session.SendCommand(new Dictionary<string,string>{{"action","view"},{"x","256"},{"y","360"},{"zoom",Format(ZoomValue())}});
        if(_colorsBody!=Body.BodyGfx){Colors_Changed(this,new RoutedEventArgs());_colorsBody=Body.BodyGfx;}
        Apply(markDirty:false);
    }
    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private double[] Adjustment()
    {
        double x = double.Parse(OffsetX.Text, CultureInfo.InvariantCulture), y = double.Parse(OffsetY.Text, CultureInfo.InvariantCulture);
        double scaleY = double.Parse(ScaleY.Text, CultureInfo.InvariantCulture) / 100;
        double scale = double.Parse(Scale.Text, CultureInfo.InvariantCulture) / 100, angle = double.Parse(Rotation.Text, CultureInfo.InvariantCulture) * Math.PI / 180;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(scale) || !double.IsFinite(angle) || scale <= 0 || !double.IsFinite(scaleY) || scaleY <= 0) throw new InvalidDataException("Introduce posiciones y ángulo finitos y una escala mayor que cero.");
        return [Math.Cos(angle) * scale, Math.Sin(angle) * scale, -Math.Sin(angle) * scaleY, Math.Cos(angle) * scaleY, x, y];
    }
    private Dictionary<string, string> TransformFields()
    {
        var matrix = Adjustment(); return new() { ["action"]="transform",["slot"]=Slot.ToString(),["x"]=Format(matrix[4]),["y"]=Format(matrix[5]),["scaleX"]=Scale.Text,["scaleY"]=ScaleY.Text,["rotation"]=Rotation.Text };
    }
    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try { Adjustment(); Apply(); SaveCurrentProfile(); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void Transform_Changed(object sender, RoutedEventArgs e) { if (!_updating) Apply(); }
    private void Apply(bool markDirty = true)
    {
        try
        {
            Adjustment(); if(markDirty)_dirty = true;
            if (markDirty && _nativeAnchor is not null && _profile is not null && Body is not null) _profile = CurrentProfile();
            if (_session is not null) { _session.SendCommand(TransformFields()); _session.SendCommand(new Dictionary<string,string>{{"action","capture"}}); }
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private void Playing_Click(object sender, RoutedEventArgs e)
    {
        _pauseAfterReady = Playing.IsChecked != true && _nativeAnchor is null;
        if (_session is not null) _session.SendCommand(new Dictionary<string,string>{{"action","play"},{"play",Playing.IsChecked == true || _pauseAfterReady ? "1" : "0"}});
    }
    private void Colors_Changed(object sender, RoutedEventArgs e)
    {
        try
        {
            var colors=Colors.Text.Split(',');
            if(colors.Length!=3) throw new InvalidDataException("Introduce tres colores #RRGGBB separados por comas.");
            var command = new Dictionary<string,string>{{"action","colors"}};
            for(int ci=0;ci<3;ci++)
            {
                if(!int.TryParse(colors[ci].Trim().TrimStart('#'),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int rgb)||rgb<0||rgb>0xffffff) throw new InvalidDataException("Color #RRGGBB no valido.");
                command["color"+(ci+1)]=rgb.ToString(CultureInfo.InvariantCulture);
            }
            string canonical=string.Join(",",Enumerable.Range(1,3).Select(i=>command["color"+i]));
            if(_session is not null && (_lastColorsSent!=canonical || _colorsBody!=Body?.BodyGfx)){_session.SendCommand(command);_lastColorsSent=canonical;_colorsBody=Body?.BodyGfx;}
        }
        catch(Exception ex){ShowError(ex);}
    }
    private double ZoomValue()
    {
        if (!double.TryParse(Zoom.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value) || value < 100 || value > 1000) throw new InvalidDataException("El zoom debe estar entre 100 y 1000%.");
        return value;
    }
    private void Zoom_Changed(object sender, RoutedEventArgs e)
    {
        try { double zoom=ZoomValue(); if (_session is not null) _session.SendCommand(new Dictionary<string,string>{{"action","view"},{"x","256"},{"y","360"},{"zoom",Format(zoom)}}); }
        catch(Exception ex){ShowError(ex);}
    }
    private void Reset_Click(object sender, RoutedEventArgs e) { _updating=true;try{OffsetX.Text = OffsetY.Text = Rotation.Text = "0"; Scale.Text = ScaleY.Text = "100";}finally{_updating=false;} Apply(); }
    private void Preview_Down(object sender, MouseButtonEventArgs e)
    {
        if (_session is null || Preview.Source is null) return;
        _pressPoint = _dragPoint = e.GetPosition(Preview); _hasDragged = false;
        Preview.CaptureMouse(); e.Handled = true;
    }
    private void Preview_Move(object sender, MouseEventArgs e)
    {
        if (_dragPoint is not { } previous || e.LeftButton != MouseButtonState.Pressed) return;
        Point now = e.GetPosition(Preview);
        if (!_hasDragged && _pressPoint is { } start)
        {
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _hasDragged = true;
        }
        if (_nativeAnchor is not { } m) { _dragPoint = now; return; }
        double ratio = Math.Min(Preview.ActualWidth / _frameWidth, Preview.ActualHeight / _frameHeight);
        double det = m[0] * m[3] - m[1] * m[2]; if (!double.IsFinite(ratio) || ratio <= 0 || Math.Abs(det) < 1e-12) return;
        double dx = (now.X - previous.X) / ratio / (ZoomValue() / 100), dy = (now.Y - previous.Y) / ratio / (ZoomValue() / 100);
        try { var edit = Adjustment(); _updating=true;try{ OffsetX.Text = Format(edit[4] + (m[3] * dx - m[2] * dy) / det); OffsetY.Text = Format(edit[5] + (-m[1] * dx + m[0] * dy) / det); _dragPoint = now;}finally{_updating=false;} Apply(); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void Preview_Up(object sender, MouseButtonEventArgs e)
    {
        Point point = e.GetPosition(Preview);
        FinishPreviewGesture(Preview.IsMouseCaptured, point.X >= 0 && point.Y >= 0 && point.X <= Preview.ActualWidth && point.Y <= Preview.ActualHeight);
        e.Handled = true;
    }
    private void FinishPreviewGesture(bool wasCaptured, bool inside)
    {
        bool rotate = _pressPoint is not null && !_hasDragged && wasCaptured && inside;
        _dragPoint = _pressPoint = null; _hasDragged = false; Preview.ReleaseMouseCapture();
        if (rotate) RotatePreview();
    }
    private void ChangeFace_Click(object sender, RoutedEventArgs e)
    {
        if (Directions.Items.Count != 8) return;
        // El ajuste guardado tras cambiar se asocia a esta dirección, no a todas.
        AllPoses.IsChecked = false;
        RotatePreview();
        Status.Text = $"Vista nativa {Direction} seleccionada. Ajusta y guarda para esta dirección.";
    }    private void RotatePreview()
    { if (Directions.Items.Count == 8) Directions.SelectedIndex = (Math.Max(0, Directions.SelectedIndex) + 1) % 8; }
    private WearableAnchorProfile CurrentProfile()
    {
        if (_profile is null || Body is null || _nativeAnchor is null || _anchorPath is null) throw new InvalidOperationException("Espera a que el personaje muestre un anclaje real antes de guardar.");
        var rule = new WearableAnchorRule { BodyGfx = Body.BodyGfx, BodySha256 = Body.Sha256, Animation = AllPoses.IsChecked == true ? "*" : Animation, Direction = AllPoses.IsChecked == true ? "*" : Direction, RealSourceAnchor = _anchorPath, NativeAnchorMatrix = _nativeAnchor.ToArray(), AdjustmentMatrix = Adjustment() };
        return _profile with { ItemIds = _profile.ItemIds.Concat(_asset?.ItemIds ?? []).Distinct().Order().ToArray(), Rules = _profile.Rules.Where(r => r.BodyGfx != rule.BodyGfx || r.Animation != rule.Animation || r.Direction != rule.Direction).Append(rule).ToArray() };
    }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try { SaveCurrentProfile(); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void SaveCurrentProfile()
    {
        if (_store is null) throw new InvalidOperationException("Carga una biblioteca local antes de guardar el ajuste.");
        _ = ReadBank();
        var profile = CurrentProfile();
        _profileSha = _store.Save(profile, _profileSha); _profile = profile; _dirty = false;
        Status.Text = "Ajuste aplicado y guardado. La regla actual sustituye a la anterior; las demás se conservan.";
    }
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = _nativeAnchor is not null ? CurrentProfile() : _profile ?? throw new InvalidOperationException("Selecciona un accesorio primero."); byte[] bytes = WearableProfileStore.ExportPackage(profile, ReadBank());
            var dialog = new SaveFileDialog { Title = "Exportar perfil local y banco fuente intacto", Filter = "Paquete local de apariencia|*.zip", FileName = profile.Asset.ExportName + "_perfil.zip", OverwritePrompt = true };
            if (dialog.ShowDialog() == true) { File.WriteAllBytes(dialog.FileName, bytes); Status.Text = "Paquete local exportado: JSON + SWF fuente sin modificar. No es un SWF ajustado para instalar."; }
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
