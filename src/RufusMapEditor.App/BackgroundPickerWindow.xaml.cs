using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RufusMapEditor.App.Services;
using RufusMapEditor.Domain.Gfx;
using RufusMapEditor.Rendering;
using RufusMapEditor.LegacyCompatibility.Gfx;

namespace RufusMapEditor.App;

public partial class BackgroundPickerWindow : Window
{
    private readonly ObservableCollection<BackgroundItemVm> _filtered = new();
    private readonly GfxThumbnailCache _thumbs;
    private readonly List<BackgroundItemVm> _all;

    public int? SelectedBackgroundId { get; private set; }

    public BackgroundPickerWindow(AstriaLibraryService library, int currentBackgroundId, GfxThumbnailCache? thumbs = null)
    {
        InitializeComponent();
        ThemeService.ApplyToWindow(this);
        _thumbs = thumbs ?? new GfxThumbnailCache();

        // Mostrar IDs al instante; miniaturas en Loaded (reutiliza caché del editor).
        _all = library.Catalog!.Enumerate(GfxCategory.Background)
            .Select(r => new BackgroundItemVm(r))
            .OrderBy(x => x.Id)
            .ToList();

        BackgroundList.ItemsSource = _filtered;
        foreach (var item in _all)
            _filtered.Add(item);

        CountText.Text = $"{_all.Count} fondos";
        SearchBox.Tag = _all;

        if (currentBackgroundId > 0)
            BackgroundList.SelectedItem = _all.FirstOrDefault(x => x.Id == currentBackgroundId);

        Loaded += OnWindowLoaded;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        // Diferir un frame para que el diálogo se pinte antes de decodificar PNG.
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var item in _all)
            {
                if (item.Thumbnail is not null) continue;
                item.Thumbnail = _thumbs.GetThumbnail(item.Resource, 96);
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBox.Tag is not List<BackgroundItemVm> all) return;
        var q = SearchBox.Text.Trim();
        _filtered.Clear();
        foreach (var item in all)
        {
            if (string.IsNullOrEmpty(q) || item.Id.ToString().Contains(q, StringComparison.Ordinal))
                _filtered.Add(item);
        }

        CountText.Text = $"{_filtered.Count} / {all.Count} fondos";
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => ConfirmSelection();

    private void Clear_Click(object sender,RoutedEventArgs e)
    { SelectedBackgroundId=0;DialogResult=true; }

    private void BackgroundList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ConfirmSelection();

    private void ConfirmSelection()
    {
        if (BackgroundList.SelectedItem is BackgroundItemVm item)
        {
            SelectedBackgroundId = item.Id;
            DialogResult = true;
        }
    }

    public sealed class BackgroundItemVm : INotifyPropertyChanged
    {
        private ImageSource? _thumbnail;

        public BackgroundItemVm(GfxResource resource)
        {
            Resource = resource;
            Id = resource.Id;
            Label = $"BG {resource.Id}";
            var disk=GfxImageDimensions.TryRead(resource.FilePath);
            SizeLabel=FormatSize(disk?.Width ?? resource.PixelWidth,disk?.Height ?? resource.PixelHeight);
        }

        public GfxResource Resource { get; }
        public int Id { get; }
        public string Label { get; }
        public string SizeLabel { get; }

        public ImageSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (ReferenceEquals(_thumbnail, value)) return;
                _thumbnail = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        private static string FormatSize(int? pixelWidth, int? pixelHeight)
        {
            if (pixelWidth is not int w || pixelHeight is not int h || w <= 0 || h <= 0)
                return "";
            var fit = GuessMapSize(w, h);
            return string.IsNullOrEmpty(fit) ? $"{w}Ã—{h}" : $"{w}Ã—{h} Â· {fit}";
        }

        private static string GuessMapSize(int w, int h)
        {
            foreach (var (mw, mh) in new[] { (15, 17), (19, 22) })
            {
                var (cw, ch) = IsoGeometry.ExportImageSize(mw, mh);
                var (fw, fh) = IsoGeometry.FullCanvasSize(mw, mh);
                if (Near(w, h, cw, ch) || Near(w, h, fw, fh))
                    return $"{mw}Ã—{mh}";
            }

            return w >= 900 && h >= 520 ? "grande" : "pequeÃ±o";
        }

        private static bool Near(int w, int h, int tw, int th) =>
            Math.Abs(w - tw) <= 40 && Math.Abs(h - th) <= 40;
    }
}
