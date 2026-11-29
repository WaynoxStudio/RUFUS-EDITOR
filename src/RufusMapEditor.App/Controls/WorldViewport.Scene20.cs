using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.LegacyCompatibility.World;
using RufusMapEditor.Domain.Maps;
namespace RufusMapEditor.App.Controls;
public partial class WorldViewport
{
    private string? _scene20WorldKey;
    private Scene20Piece? _scene20WorldPiece;
    private Point _scene20WorldStart, _scene20WorldBefore, _scene20WorldDelta;
    private bool _scene20WorldDragging;
    private readonly Dictionary<string, BitmapSource> _scene20WorldAlpha = [];
    private readonly System.Windows.Shapes.Polygon _scene20WorldOutline = new() { Stroke=Brushes.DeepSkyBlue, StrokeThickness=2, Fill=Brushes.Transparent, IsHitTestVisible=false };
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, BitmapSource> _scene20GridPreviews = new();
    private ImageSource PrepareScene20GridPreview(MapDocument map, ImageSource image)
    {
        if (image is not BitmapSource bitmap ||
            WorldGeometry.GetScene20PreviewCrop(map, bitmap.PixelWidth, bitmap.PixelHeight) is not { } crop)
            return image;
        return _scene20GridPreviews.GetValue(bitmap, source =>
        {
            var cropped = new CroppedBitmap(source, new Int32Rect(0, 0, crop.Width, crop.Height));
            cropped.Freeze(); return cropped;
        });
    }
    private bool TryScene20WorldPoint(string key, Point viewport, out Point scenePoint)
    {
        scenePoint=default;
        if (_vm?.World is not {} world || _vm.EditorHost is not {} host) return false;
        var placement=world.Placements.FirstOrDefault(p=>p.DocumentKey==key);
        if(placement is null || !world.Documents.TryGetValue(key,out var entry))return false;
        var document=host.OpenDocuments.FirstOrDefault(d=>ReferenceEquals(d.Map,entry.Document));
        if(document?.Scene20 is not {} scene)return false;
        var rect=_vm.GetSelectionRect(placement,entry.Document,true);
        var (x,y)=ToWorldPixel(viewport);
        scenePoint=WorldGeometry.UsesScene20GridPreview(entry.Document)
            ? new Point((x-rect.X)*53/52,(y-rect.Y)*27/26)
            : new Point((x-rect.X)*scene.Document.Width/rect.Width,(y-rect.Y)*scene.Document.Height/rect.Height);
        return true;
    }
    private bool TryWorldScene20Down(MouseButtonEventArgs e)
    {
        if (_vm?.IsMultiMapEditMode!=true || _vm.EditorHost is not {} host || e.ChangedButton is not(MouseButton.Left or MouseButton.Right) || host.IsCellModeTool || host.Tool is not(EditorTool.Select or EditorTool.Paint or EditorTool.Erase))return false;
        if((Keyboard.Modifiers&(ModifierKeys.Control|ModifierKeys.Alt))!=0)return false;
        var viewport=e.GetPosition(this);var (wx,wy)=ToWorldPixel(viewport);var key=_vm.HitTestDocumentKey(wx,wy);
        if(key is null)return false;
        host.FocusOpenMapFromWorldDocumentKey(key);
        if(host.ActiveDocument?.Scene20 is not {} scene || !TryScene20WorldPoint(key,viewport,out var point))return false;
        _vm.MultiMap.EnsureEditable(key);
        _vm.MultiMap.ClearSelection();host.SyncUiFromMultiMapSelection();
        if(_scene20WorldKey!=key)_scene20WorldAlpha.Clear();
        _scene20WorldKey=key;_scene20WorldPiece=null;_scene20WorldDelta=default;
        if(host.Tool==EditorTool.Paint && e.ChangedButton==MouseButton.Left)
        {
            var cid=host.ActiveDocument.HitTester.HitTest(point.X*52/53,point.Y*26/27);
            if(cid is int cell)host.AddScene20Brush(cell,point.X*52/53,point.Y*26/27);
            DrawWorldScene20Selection();e.Handled=true;return true;
        }
        var p=PickWorldScene20Piece(scene,point,host,out var image);
        if(p is not null)
        {
            if(host.Tool==EditorTool.Erase||e.ChangedButton==MouseButton.Right)host.DeleteScene20Piece(p);
            else{_scene20WorldPiece=p;_scene20WorldStart=point;_scene20WorldBefore=new Point(p.X,p.Y);_scene20WorldDragging=true;host.ShowScene20Piece(p,image!);CaptureMouse();}
            DrawWorldScene20Selection();e.Handled=true;return true;
        }
        host.ReportScene20Status("Sin pieza visible en esta capa. Selecciona la capa del objeto.");DrawWorldScene20Selection();e.Handled=true;return true;
    }
    private Scene20Piece? PickWorldScene20Piece(Scene20Session scene, Point point, MainViewModel host, out BitmapSource? image)
    {
        image=null;
        foreach(var p in scene.Document.Pieces.OrderBy(p=>p.Layer).ThenBy(p=>p.NativeCell??p.SourceCell).ThenBy(p=>p.Order).Reverse())
        {
            if(p.Layer<=0&&!host.ShowObject1Layer||p.Layer>0&&!host.ShowObject2Layer||p.Tint[3]<=0)continue;
            if(host.PaintLayer==PaintLayer.Object1&&p.Layer>0||host.PaintLayer==PaintLayer.Object2&&p.Layer<=0)continue;
            var t=p.Transform;var matrix=new Matrix(t[0],t[1],t[2],t[3],0,0);if(!matrix.HasInverse)continue;matrix.Invert();
            var hit=matrix.Transform(new Point(point.X-p.X,point.Y-p.Y));if(hit.X<0||hit.Y<0||hit.X>=p.Width||hit.Y>=p.Height)continue;
            var file=scene.ResolveAsset(scene.Document.Assets[p.Asset]);
            if(!_scene20WorldAlpha.TryGetValue(file,out var cached)){var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(file);b.EndInit();cached=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);cached.Freeze();_scene20WorldAlpha[file]=cached;}
            var pixel=new byte[4];cached.CopyPixels(new Int32Rect(Math.Min(cached.PixelWidth-1,(int)(hit.X/p.Width*cached.PixelWidth)),Math.Min(cached.PixelHeight-1,(int)(hit.Y/p.Height*cached.PixelHeight)),1,1),pixel,4,0);if(pixel[3]<8)continue;
            image=cached;return p;
        }
        return null;
    }
    private bool TryWorldScene20Move(MouseEventArgs e)
    {
        if(!_scene20WorldDragging||_scene20WorldKey is null)
        {
            if(!_panning && !_draggingMap && _vm?.IsMultiMapEditMode==true && _vm.EditorHost is {} host && !host.IsCellModeTool && host.Tool is (EditorTool.Select or EditorTool.Erase) && Keyboard.Modifiers==ModifierKeys.None)
            {
                var (x,y)=ToWorldPixel(e.GetPosition(this));var key=_vm.HitTestDocumentKey(x,y);
                if(key is not null && _vm.World?.Documents.TryGetValue(key,out var entry)==true && host.OpenDocuments.Any(d=>ReferenceEquals(d.Map,entry.Document)&&d.Scene20 is not null))
                { _vm.DispatchMultiMapClearHover();e.Handled=true;return true; }
            }
            return false;
        }
        if(e.LeftButton!=MouseButtonState.Pressed){_scene20WorldDragging=false;_scene20WorldDelta=default;ReleaseMouseCapture();DrawWorldScene20Selection();return false;}
        if(TryScene20WorldPoint(_scene20WorldKey,e.GetPosition(this),out var point)){_scene20WorldDelta=new Point(point.X-_scene20WorldStart.X,point.Y-_scene20WorldStart.Y);DrawWorldScene20Selection();}
        e.Handled=true;return true;
    }
    private bool TryWorldScene20Up(MouseButtonEventArgs e)
    {
        if(!_scene20WorldDragging||e.ChangedButton!=MouseButton.Left||_scene20WorldPiece is not {} piece||_scene20WorldKey is null)return false;
        if(TryScene20WorldPoint(_scene20WorldKey,e.GetPosition(this),out var point))_vm?.EditorHost?.MoveScene20Piece(piece,_scene20WorldBefore.X+point.X-_scene20WorldStart.X,_scene20WorldBefore.Y+point.Y-_scene20WorldStart.Y);
        _scene20WorldDragging=false;_scene20WorldDelta=default;ReleaseMouseCapture();DrawWorldScene20Selection();e.Handled=true;return true;
    }
    private void DrawWorldScene20Selection()
    {
        OverlayCanvas.Children.Remove(_scene20WorldOutline);
        if(_vm?.IsMultiMapEditMode!=true)return;
        if(_scene20WorldPiece is not {} p||_scene20WorldKey is null||_vm?.World is not {} world||_vm.EditorHost is not {} host)return;
        var place=world.Placements.FirstOrDefault(v=>v.DocumentKey==_scene20WorldKey);
        if(place is null||!world.Documents.TryGetValue(_scene20WorldKey,out var entry))return;
        var doc=host.OpenDocuments.FirstOrDefault(d=>ReferenceEquals(d.Map,entry.Document));
        if(doc?.Scene20 is not {} scene||!scene.Document.Pieces.Contains(p))return;
        var rect=_vm.GetSelectionRect(place,entry.Document,true);var t=p.Transform;
        var sx=WorldGeometry.UsesScene20GridPreview(entry.Document)?52.0/53:rect.Width/scene.Document.Width;
        var sy=WorldGeometry.UsesScene20GridPreview(entry.Document)?26.0/27:rect.Height/scene.Document.Height;
        Point At(double x,double y)=>new(rect.X+(p.X+_scene20WorldDelta.X+t[0]*x+t[2]*y)*sx-_contentOffsetX,rect.Y+(p.Y+_scene20WorldDelta.Y+t[1]*x+t[3]*y)*sy-_contentOffsetY);
        _scene20WorldOutline.Points=new PointCollection{At(0,0),At(p.Width,0),At(p.Width,p.Height),At(0,p.Height)};OverlayCanvas.Children.Add(_scene20WorldOutline);
    }
}
