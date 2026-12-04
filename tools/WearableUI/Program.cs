using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Xml.Linq;
using RufusMapEditor.Admin.Views;
using RufusMapEditor.LegacyCompatibility.Wearables;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--catalog-render") return WearableCatalogRender.Run(args[1], args[2], args[3]);
        if (args.Length == 2 && args[0] == "--check") return WearableViewChecks.Run(args[1]);
        if (args.Length == 2 && args[0] == "--catalog-check") return WearableCatalogChecks.Run(args[1]);
        if (args.Length is not (2 or 3) || !File.Exists(args[0])) { Console.Error.WriteLine("Uso: WearableUI <PNG nativo aprobado> <PNG interfaz destino> [clips para metadatos reales]"); return 2; }
        // Layout/render only: no Window.Show, no session start, no input automation and no game access.
        // Initialize only the real App BAML resources. Never Run/OnStartup or create MainWindow.
        var app = new RufusMapEditor.Admin.App();
        app.InitializeComponent();
        // WPF rejects null StartupUri. Replace the MainWindow URI with an inert URI;
        // no Run is called, so neither startup URI nor startup handler executes.
        app.StartupUri = new Uri("about:blank", UriKind.Absolute);
        if (app.Windows.Count != 0 || app.Resources.MergedDictionaries.Count < 3)
            throw new InvalidOperationException("El tema Admin no se cargó de forma aislada.");
        var view = new WearableAnchorView(() => null) { Width = 1200, Height = 850 };
        view.SetResourceReference(Control.BackgroundProperty, "Panel");
        view.SetResourceReference(Control.ForegroundProperty, "Text");
        view.SetResourceReference(Control.FontFamilyProperty, "AppFont");
        if (args.Length == 3) PopulateApprovedReview(view, args[2]);
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(Path.GetFullPath(args[0])); image.EndInit(); image.Freeze();
        ((Image)view.FindName("Preview")).Source = image;
        ((TextBlock)view.FindName("PreviewHint")).Visibility = Visibility.Collapsed;
        ((TextBlock)view.FindName("Status")).Text = "Composición aislada del editor con fotograma nativo aprobado. No hay sesión activa; los controles no acreditan interacción con ese fotograma.";
        view.Measure(new Size(1200, 850)); view.Arrange(new Rect(0, 0, 1200, 850)); view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1200, 850, 96, 96, PixelFormats.Pbgra32); bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = new FileStream(Path.GetFullPath(args[1]), FileMode.Create, FileAccess.Write)) encoder.Save(file);
        if (app.Windows.Count != 0) throw new InvalidOperationException("La revisión no debe abrir ventanas.");
        app.Shutdown(); Console.WriteLine("WPF render only: 1200x850; real Admin App BAML/Panel/Text resources; no window or native runtime launched."); return 0;
    }

    private static void PopulateApprovedReview(WearableAnchorView view, string clips)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(WearableAnchorView).GetField(name, flags)!.SetValue(view, value);
        string bodyPath = Path.Combine(clips, "sprites", "10.swf"), bankPath = Path.Combine(clips, "sprites", "accessories", "a1.swf");
        WearableAssetCatalog.ValidateReadPath(clips, bodyPath); WearableAssetCatalog.ValidateReadPath(clips, bankPath);
        var body = WearableSwfDocument.Read(File.ReadAllBytes(bodyPath));
        var bank = WearableSwfDocument.Read(File.ReadAllBytes(bankPath));
        if (!bank.Exports.TryGetValue("16_1", out ushort id)) throw new InvalidDataException("No existe el enlace 16_1 en el banco fuente actual.");
        var nativeBody = new WearableBody(10, "sprites/10.swf", body.Sha256, body.Exports.Keys.ToArray());
        var asset = new WearableAsset(new("sprites/accessories/a1.swf", bank.Sha256, "16_1"), id, bank.SpriteLabels.GetValueOrDefault(id) ?? []);
        var names = (Dictionary<int,string>)typeof(WearableAnchorView).GetField("_classNames", flags)!.GetValue(view)!;
        string index = Path.Combine(clips, "sprites", "sprites.xml"); WearableAssetCatalog.ValidateReadPath(clips, index);
        foreach (var row in XDocument.Load(index).Descendants("type").Where(t => (string?)t.Attribute("name") == "Classes").Elements("sprite"))
            if (int.TryParse((string?)row.Attribute("id"), out int gfx)) names[gfx] = (string?)row.Attribute("name") ?? gfx.ToString();
        Set("_catalog", new WearableCatalogSnapshot([asset], [nativeBody], []));
        typeof(WearableAnchorView).GetMethod("BodyFilter_Click", flags)!.Invoke(view, [view, new RoutedEventArgs()]);
        typeof(WearableAnchorView).GetMethod("Filter", flags)!.Invoke(view, []);
        ((ListBox)view.FindName("Assets")).SelectedItem = asset;
        ((ComboBox)view.FindName("Directions")).SelectedItem = 2;
        if ((string?)((ComboBox)view.FindName("Animations")).SelectedItem != "static") throw new InvalidDataException("El cuerpo actual no permite la pose staticF aprobada.");
        Console.WriteLine("Read-only metadata: body10/static/direction2; 16_1 exact a1 export; no runtime start.");
    }
}
