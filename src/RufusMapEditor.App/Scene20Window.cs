using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using RufusMapEditor.LegacyCompatibility.Scene20;

namespace RufusMapEditor.App;

/// <summary>Independent-piece scene editing, deliberately separate from native cell-slot editing.</summary>
public sealed partial class Scene20Window : Window
{
    private readonly Canvas _canvas = new() { ClipToBounds = true };
    private readonly TextBlock _info = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10) };
    private readonly Rectangle _selection = new() { Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, BitmapSource> _textures = [];
    private readonly Dictionary<string, Image> _images = [];
    private Scene20Session? _session;
    private Scene20Piece? _selected;
    private Point _start;
    private bool _dragging;
    private bool _compiling;
    private readonly ScaleTransform _zoom = new(1, 1);
    public int? LoadedMapId => _session?.Document.DestinationMapId;

    public Scene20Window()
    {
        Title = "Escena 2.0 — piezas independientes"; Width = 1200; Height = 800;
        Background = new SolidColorBrush(Color.FromRgb(27, 29, 34)); Foreground = Brushes.White;
        var dock = new DockPanel(); Content = dock;
        var tools = new WrapPanel { Margin = new Thickness(8) }; DockPanel.SetDock(tools, Dock.Top); dock.Children.Add(tools);
        void Button(string label, Action action) { var b = new Button { Content = label, Margin = new Thickness(3), Padding = new Thickness(10,5,10,5), Foreground=Brushes.White, Background=new SolidColorBrush(Color.FromRgb(50,55,65)) }; b.Click += (_, _) => Guard(action); tools.Children.Add(b); }
        Button("Abrir escena 2.0…", Open); Button("Guardar", Save); Button("Deshacer", () => { _session?.Undo(); RefreshPositions(); });
        Button("Rehacer", () => { _session?.Redo(); RefreshPositions(); }); Button("Exportar prueba local…", Compile);
        Button("Exportar por celdas…", () => Compile(true));
        Button("Aplicar gráficos al 31040", ApplyPilot);
        Button("Biblioteca 2.0…", OpenSharedLibrary);
        Button("−", () => Zoom(.8)); Button("+", () => Zoom(1.25)); Button("100 %", () => { _zoom.ScaleX = _zoom.ScaleY = 1; });
        var notice = new TextBlock { Text = "Selecciona y arrastra una pieza. Ctrl+S guardar · Ctrl+Z deshacer · Ctrl+Y rehacer. Esta ventana no publica en BD.", Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(notice, Dock.Top); dock.Children.Add(notice);
        var side = new Border { Width = 235, Child = _info, Background = new SolidColorBrush(Color.FromRgb(38,41,48)) };
        DockPanel.SetDock(side, Dock.Right); dock.Children.Add(side);
        _canvas.LayoutTransform = _zoom;
        dock.Children.Add(new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _canvas.MouseLeftButtonDown += Down; _canvas.MouseMove += Move; _canvas.MouseLeftButtonUp += Up;
        _canvas.LostMouseCapture += (_, _) => { if (_dragging) { _dragging = false; RefreshPositions(); } };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.S) { Guard(Save); e.Handled = true; }
            if (e.Key == Key.Z) { _session?.Undo(); RefreshPositions(); e.Handled = true; }
            if (e.Key == Key.Y) { _session?.Redo(); RefreshPositions(); e.Handled = true; }
        };
        Closing += OnClosing;
        _info.Text = "Abre un proyecto .scene20.json. Los GFX compartidos permanecen separados de sus colocaciones.";
    }

    private void Guard(Action action)
    {
        try { action(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Escena 2.0", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
    private bool MayDiscard()
    {
        if (_session?.HasChanges != true) return true;
        var result = MessageBox.Show(this,"Hay cambios sin guardar. ¿Quieres guardarlos?","Escena 2.0",MessageBoxButton.YesNoCancel);
        if(result==MessageBoxResult.Cancel)return false;
        if(result==MessageBoxResult.Yes) { _session.Save(); UpdateInfo(); }
        return true;
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        try { e.Cancel = !MayDiscard(); } catch(Exception ex) { e.Cancel=true; MessageBox.Show(this,ex.Message,"No se pudo guardar"); }
    }
    private void Open()
    {
        var dialog = new OpenFileDialog { Filter = "Escena DOFUS 2 (*.scene20.json)|*.scene20.json" };
        if (dialog.ShowDialog(this)==true && MayDiscard()) LoadScene(dialog.FileName);
    }
    public void LoadScene(string path)
    {
        var session=Scene20Session.Load(path); var textures=new Dictionary<string,BitmapSource>();
        foreach(var (key,asset) in session.Document.Assets)
        {
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad;
            image.UriSource=new Uri(session.ResolveAsset(asset)); image.EndInit();
            var rgba=new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0); rgba.Freeze(); textures[key]=rgba;
        }
        _session=session;_textures.Clear();foreach(var item in textures)_textures.Add(item.Key,item.Value);
        _selected=null;_images.Clear();_canvas.Children.Clear();
        _canvas.Width=session.Document.Width;_canvas.Height=session.Document.Height;
        var bg=session.Document.Background;_canvas.Background=new SolidColorBrush(Color.FromRgb((byte)(bg>>16),(byte)(bg>>8),(byte)bg));
        foreach(var piece in session.Document.Pieces.OrderBy(p=>p.Layer).ThenBy(p=>p.NativeCell??p.SourceCell).ThenBy(p=>p.Order))
        {
            var image=new Image { Source=_textures[piece.Asset],Width=piece.Width,Height=piece.Height,IsHitTestVisible=false,Stretch=Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            _images.Add(piece.Id,image);_canvas.Children.Add(image);
        }
        _canvas.Children.Add(_selection);RefreshPositions();
    }
    private void Save() { _session?.Save();UpdateInfo(); }
    private void Compile() => Compile(false);
    private async void Compile(bool streaming)
    {
        try
        {
            if(_session is null||_compiling)return;_compiling=true;Save();
            var script=System.IO.Path.Combine(AppContext.BaseDirectory,"tools/MapClientPublish/"+(streaming?"compile_scene20_stream.py":"compile_scene20.py"));
            if(!File.Exists(script))throw new FileNotFoundException("Falta el compilador de escenas 2.0.",script);
            var mapKey=_session.Document.DestinationMapId??_session.Document.SourceMapId;
            var output=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_session.FilePath)!,streaming?"Streaming":"Bancos",mapKey.ToString());
            var start=new System.Diagnostics.ProcessStartInfo("python") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
            foreach(var arg in new[]{script,_session.FilePath,"--output",output})start.ArgumentList.Add(arg);
            if(streaming) { start.ArgumentList.Add("--asset-url");start.ArgumentList.Add("clips/map20/"+mapKey+"/assets.swf"); }
            using var process=System.Diagnostics.Process.Start(start)??throw new InvalidOperationException("No se pudo iniciar el compilador.");
            var text=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();var report=await text;var error=await errors;
            if(process.ExitCode!=0)throw new InvalidOperationException(report+error);
              MessageBox.Show(this,"Prueba local exportada en:\n"+output+"\n\nNo se ha instalado en el cliente ni publicado en BD.","Escena 2.0");
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"No se pudo exportar",MessageBoxButton.OK,MessageBoxImage.Error); }
        finally { _compiling=false; }
    }
    private void Zoom(double factor) { _zoom.ScaleX=_zoom.ScaleY=Math.Clamp(_zoom.ScaleX*factor,.25,4); }
    private async void ApplyPilot()
    {
        if (_session is null || _compiling) return;
        try
        {
            if (_session.Document.DestinationMapId != 31040)
                throw new InvalidOperationException("Esta prueba de publicación solo admite el 31040.");
            _compiling = true; Save();
            var client = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Jeifus Launchers/rufus/cliente/resources/app/retroclient");
            var script = System.IO.Path.Combine(AppContext.BaseDirectory,"tools/MapClientPublish/install_scene20_pilot.py");
            var start = new System.Diagnostics.ProcessStartInfo("python") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
            foreach(var arg in new[]{script,_session.FilePath,"--client",client})start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar la publicación.");
            var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();var report=await output;var error=await errors;
            if(process.ExitCode!=0)throw new InvalidOperationException(report+error);
            MessageBox.Show(this,"Gráficos del 31040 aplicados con copia de seguridad.\n\nCierra y vuelve a abrir el juego para ver el cambio. Las celdas y la BD permanecen intactas.","Escena 2.0");
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"No se pudo aplicar el piloto",MessageBoxButton.OK,MessageBoxImage.Error); }
        finally { _compiling=false; }
    }
    private void RefreshPositions()
    {
        if(_session is null)return;
        foreach(var p in _session.Document.Pieces) {
            if(!_textures.ContainsKey(p.Asset)){
                var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.UriSource=new Uri(_session.ResolveAsset(_session.Document.Assets[p.Asset]));bitmap.EndInit();
                var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0);converted.Freeze();_textures[p.Asset]=converted;
            }
            var textureKey=p.Asset;
            if(p.Tint.Any(v=>v!=1)){
                textureKey=p.Asset+"|"+string.Join(",",p.Tint);
                if(!_textures.ContainsKey(textureKey)){
                    var raw=_textures[p.Asset];var stride=raw.PixelWidth*4;var bytes=new byte[stride*raw.PixelHeight];raw.CopyPixels(bytes,stride,0);
                    for(var i=0;i<bytes.Length;i+=4){bytes[i]=(byte)Math.Clamp(Math.Round(bytes[i]*p.Tint[2]),0,255);bytes[i+1]=(byte)Math.Clamp(Math.Round(bytes[i+1]*p.Tint[1]),0,255);bytes[i+2]=(byte)Math.Clamp(Math.Round(bytes[i+2]*p.Tint[0]),0,255);bytes[i+3]=(byte)Math.Clamp(Math.Round(bytes[i+3]*p.Tint[3]),0,255);}
                    var tinted=BitmapSource.Create(raw.PixelWidth,raw.PixelHeight,96,96,PixelFormats.Bgra32,null,bytes,stride);tinted.Freeze();_textures[textureKey]=tinted;
                }
            }
            _images[p.Id].Source=_textures[textureKey];_images[p.Id].Width=p.Width;_images[p.Id].Height=p.Height;
            _images[p.Id].RenderTransform=PieceTransform(p);Canvas.SetLeft(_images[p.Id],p.X);Canvas.SetTop(_images[p.Id],p.Y);
        }
        _selection.RenderTransform=Transform.Identity;
        UpdateInfo();
    }
    private void UpdateInfo()
    {
        if(_session is null)return;
        var d=_session.Document;Title=$"Escena 2.0 — {d.SourceMapId}"+(_session.HasChanges?" *":"");
        _info.Text=$"Origen: {d.SourceMapId}\nPiezas: {d.Pieces.Count}\nTexturas compartidas: {d.Assets.Count}\n";
        if(_selected is null) { _selection.Visibility=Visibility.Collapsed;return; }
        var p=_selected;_info.Text+=$"\nPieza: {p.Id}\nCapa: {p.Layer}\nCelda de origen: {p.SourceCell}\nX: {p.X:0.00}\nY: {p.Y:0.00}";
        _selection.Width=p.Width;_selection.Height=p.Height;Canvas.SetLeft(_selection,p.X);Canvas.SetTop(_selection,p.Y);_selection.Visibility=Visibility.Visible;
        _selection.RenderTransform=PieceTransform(p);
    }
    private void Down(object sender,MouseButtonEventArgs e)
    {
        if(_session is null)return;Focus();_start=e.GetPosition(_canvas);_selected=null;
        foreach(var p in _session.Document.Pieces.OrderBy(p=>p.Layer).ThenBy(p=>p.NativeCell??p.SourceCell).ThenBy(p=>p.Order).Reverse())
        {
            var inverse=PieceTransform(p).Matrix;inverse.Invert();var local=inverse.Transform(new Point(_start.X-p.X,_start.Y-p.Y));
            if(local.X<0||local.Y<0||local.X>=p.Width||local.Y>=p.Height)continue;
            var image=_textures[p.Asset];int x=(int)(local.X/p.Width*image.PixelWidth),y=(int)(local.Y/p.Height*image.PixelHeight);
            var pixel=new byte[4];image.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
            if(pixel[3]<8)continue;_selected=p;break;
        }
        UpdateInfo();if(_selected is not null) { _dragging=true;_canvas.CaptureMouse(); } e.Handled=true;
    }
    private void Move(object sender,MouseEventArgs e)
    {
        if(!_dragging||_selected is null)return;
        var delta=e.GetPosition(_canvas)-_start;
        _images[_selected.Id].RenderTransform=PieceTransform(_selected,delta.X,delta.Y);
        _selection.RenderTransform=PieceTransform(_selected,delta.X,delta.Y);
    }
    private void Up(object sender,MouseButtonEventArgs e)
    {
        if(!_dragging||_selected is null||_session is null)return;
        var delta=e.GetPosition(_canvas)-_start;_dragging=false;_canvas.ReleaseMouseCapture();
        _session.Move(_selected.Id,_selected.X+delta.X,_selected.Y+delta.Y);RefreshPositions();e.Handled=true;
    }
    private static MatrixTransform PieceTransform(Scene20Piece p,double dx=0,double dy=0) =>
        new(new Matrix(p.Transform[0],p.Transform[1],p.Transform[2],p.Transform[3],dx,dy));
}
