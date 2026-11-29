using System.IO;
using RufusMapEditor.App.Services;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.App.ViewModels;
namespace RufusMapEditor.App.Controls;
public partial class MapViewport
{
    private Scene20Piece? _sceneDrag;
    private Scene20Piece? _sceneBrush;
    private System.Windows.Controls.Image? _sceneGhost;
    private System.Windows.Shapes.Polygon? _sceneDragOutline;
    private Point _sceneStart;
    private Point _sceneBefore;
    private readonly Dictionary<string,BitmapSource> _sceneAlpha=[];
    private readonly Dictionary<string,Geometry> _sceneContours=[];
    private System.Windows.Shapes.Path? _sceneContour;
    private bool TrySceneCellAnchor(Point mouse,out Point anchor,out int cell)
    {
        anchor=default;cell=-1;
        if(HitCell(mouse) is not int id || ResolveHitTester() is not {} tester || !tester.TryGetCellCornersInHitSpace(id,out var c))return false;
        anchor=new Point((c.A.X+c.C.X)/2*53/52,(c.B.Y+c.D.Y)/2*27/26);cell=id;return true;
    }
    private bool TryScene20Down(MouseButtonEventArgs e)
    {
        var scene=(_boundDocument??_vm?.ActiveDocument)?.Scene20;
        if(scene is null||_vm is null||_vm.IsCellModeTool||e.ChangedButton!=MouseButton.Left)return false;
        if(_vm.Tool==EditorTool.Paint && (_sceneBrush is not null || _vm.SelectedGfxId is not null)){var point=e.GetPosition(this);if(TrySceneCellAnchor(point,out var anchor,out var cid)){if(_sceneBrush is not null && _vm.SelectedGfxId is null)_vm.StampImportedPiece(_sceneBrush,anchor.X,anchor.Y,cid);else _vm.AddScene20Brush(cid,anchor.X*52/53,anchor.Y*26/27);}e.Handled=true;return true;}
        if(_vm.Tool!=EditorTool.Select&&_vm.Tool!=EditorTool.Erase&&_vm.Tool!=EditorTool.Paint) {
            if(_vm.Tool==EditorTool.Pan)return false;
            _vm.ReportScene20Status("Mapa 2.0: usa Seleccion para mover piezas, Borrador para retirarlas y los modos de celda para transito/vision.");e.Handled=true;return true;
        }
        var pos=e.GetPosition(this);var (cx,cy)=_camera.ViewportToContent(pos.X,pos.Y);_sceneStart=new Point(cx*53/52,cy*27/26);
        foreach(var p in scene.Document.Pieces.OrderBy(p=>p.Layer).ThenBy(p=>p.NativeCell??p.SourceCell).ThenBy(p=>p.Order).Reverse())
        {
            if(p.Locked)continue;
            if((p.Layer<=0&&!_vm.ShowObject1Layer)||(p.Layer>0&&!_vm.ShowObject2Layer))continue;
            if(p.Tint[3]<=0)continue;
            // The catalog chooses the painting destination, not which visible pieces can be selected.
            var t=p.Transform;var m=new Matrix(t[0],t[1],t[2],t[3],0,0);if(!m.HasInverse)continue;m.Invert();var hit=m.Transform(new Point(_sceneStart.X-p.X,_sceneStart.Y-p.Y));
            if(hit.X<0||hit.Y<0||hit.X>=p.Width||hit.Y>=p.Height)continue;
            var file=scene.ResolveAsset(scene.Document.Assets[p.Asset]);
            if(!_sceneAlpha.TryGetValue(file,out var image)){var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(file);b.EndInit();image=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);image.Freeze();_sceneAlpha[file]=image;}
            var pixel=new byte[4];image.CopyPixels(new Int32Rect(Math.Min(image.PixelWidth-1,(int)(hit.X/p.Width*image.PixelWidth)),Math.Min(image.PixelHeight-1,(int)(hit.Y/p.Height*image.PixelHeight)),1,1),pixel,4,0);if(pixel[3]<8)continue;
            if(_vm.Tool==EditorTool.Erase)_vm.DeleteScene20Piece(p);
            else if(_vm.Tool==EditorTool.Paint){_sceneBrush=p;_vm.ReportScene20Status("Pincel capturado: mueve el ratón y haz clic para duplicar");}
            else{_sceneDrag=p;_sceneBefore=new Point(p.X,p.Y);CaptureMouse();_vm.ReportScene20Status($"Pieza {p.Id} · capa {p.Layer} · arrastra para mover");}
            e.Handled=true;return true;
        }
        return false;
    }
    private bool TryScene20Move(MouseEventArgs e)
    {
        if(_sceneDrag is not {} p) { UpdateSceneHover(e); return false; }
        if(e.LeftButton!=MouseButtonState.Pressed){_sceneDrag=null;ReleaseMouseCapture();return false;}
        var pos=e.GetPosition(this);var (x,y)=_camera.ViewportToContent(pos.X,pos.Y);
        var dx=x*53/52-_sceneStart.X;var dy=y*27/26-_sceneStart.Y;var t=p.Transform;
        Point At(double a,double b)=>new((p.X+dx+t[0]*a+t[2]*b)*52/53,(p.Y+dy+t[1]*a+t[3]*b)*26/27);
        _sceneDragOutline??=new System.Windows.Shapes.Polygon {Stroke=Brushes.DeepSkyBlue,StrokeThickness=2,Fill=Brushes.Transparent,IsHitTestVisible=false};
        _sceneDragOutline.Points=new PointCollection {At(0,0),At(p.Width,0),At(p.Width,p.Height),At(0,p.Height)};
        if(!OverlayCanvas.Children.Contains(_sceneDragOutline))OverlayCanvas.Children.Add(_sceneDragOutline);
        e.Handled=true;return true;
    }
    private void UpdateSceneHover(MouseEventArgs e)
    {
        var scene=(_boundDocument??_vm?.ActiveDocument)?.Scene20;
        if(scene is null || _vm is null || _vm.IsCellModeTool)return;
        var pos=e.GetPosition(this);var(x,y)=_camera.ViewportToContent(pos.X,pos.Y);
        var point=new Point(x*53/52,y*27/26);
        if(_vm.Tool==EditorTool.Paint && _sceneBrush is {} brush && _vm.SelectedGfxId is null && scene.Document.Assets.ContainsKey(brush.Asset))
        {
            if(!TrySceneCellAnchor(pos,out var anchor,out _))return;
            x=anchor.X*52/53;y=anchor.Y*26/27;
            _sceneGhost??=new System.Windows.Controls.Image{Opacity=.65,IsHitTestVisible=false};
            _sceneGhost.Source=new BitmapImage(new Uri(scene.ResolveAsset(scene.Document.Assets[brush.Asset])));
            _sceneGhost.Width=brush.Width*52/53;_sceneGhost.Height=brush.Height*26/27;
            System.Windows.Controls.Canvas.SetLeft(_sceneGhost,x-_sceneGhost.Width/2);System.Windows.Controls.Canvas.SetTop(_sceneGhost,y-_sceneGhost.Height);
            if(!OverlayCanvas.Children.Contains(_sceneGhost))OverlayCanvas.Children.Add(_sceneGhost);
            return;
        }
        Scene20Piece? found=null;
        foreach(var candidate in scene.Document.Pieces.OrderBy(p=>p.Layer).ThenBy(p=>p.NativeCell??p.SourceCell).ThenBy(p=>p.Order).Reverse())
        {
            if(candidate.Locked || candidate.Tint[3]<=0)continue;
            if(candidate.Layer<=0&&!_vm.ShowObject1Layer || candidate.Layer>0&&!_vm.ShowObject2Layer)continue;
            // Hit-test every visible layer even after selecting another catalog folder.
            var t=candidate.Transform;var matrix=new Matrix(t[0],t[1],t[2],t[3],0,0);if(!matrix.HasInverse)continue;
            matrix.Invert();var hit=matrix.Transform(new Point(point.X-candidate.X,point.Y-candidate.Y));
            if(hit.X<0||hit.Y<0||hit.X>=candidate.Width||hit.Y>=candidate.Height)continue;
            var file=scene.ResolveAsset(scene.Document.Assets[candidate.Asset]);
            if(!_sceneAlpha.TryGetValue(file,out var image)){var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(file);b.EndInit();image=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);image.Freeze();_sceneAlpha[file]=image;}
            var pixel=new byte[4];image.CopyPixels(new Int32Rect(Math.Min(image.PixelWidth-1,(int)(hit.X/candidate.Width*image.PixelWidth)),Math.Min(image.PixelHeight-1,(int)(hit.Y/candidate.Height*image.PixelHeight)),1,1),pixel,4,0);
            if(pixel[3]<8)continue;found=candidate;break;
        }
        if(found is null){if(_sceneDragOutline is not null)OverlayCanvas.Children.Remove(_sceneDragOutline);if(_sceneContour is not null)OverlayCanvas.Children.Remove(_sceneContour);ToolTip=null;return;}
        var p=found;var a=p.Transform;
        Point At(double u,double v)=>new((p.X+a[0]*u+a[2]*v)*52/53,(p.Y+a[1]*u+a[3]*v)*26/27);
        _sceneDragOutline??=new System.Windows.Shapes.Polygon{Stroke=Brushes.DeepSkyBlue,StrokeThickness=2,Fill=Brushes.Transparent,IsHitTestVisible=false};
        _sceneDragOutline.Points=new PointCollection{At(0,0),At(p.Width,0),At(p.Width,p.Height),At(0,p.Height)};
        if(_sceneDragOutline is not null)OverlayCanvas.Children.Remove(_sceneDragOutline);
        var contourFile=scene.ResolveAsset(scene.Document.Assets[p.Asset]);
        var bitmap=_sceneAlpha[contourFile];
        if(!_sceneContours.TryGetValue(contourFile,out var contour))
        {
            var w=bitmap.PixelWidth;var h=bitmap.PixelHeight;var pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
            bool Solid(int u,int v)=>u>=0&&v>=0&&u<w&&v<h&&pixels[(v*w+u)*4+3]>=8;
            var geometry=new StreamGeometry();
            using(var ctx=geometry.Open())
            {
                void Edge(double x1,double y1,double x2,double y2){ctx.BeginFigure(new Point(x1,y1),false,false);ctx.LineTo(new Point(x2,y2),true,false);}
                for(var v=0;v<h;v++)for(var u=0;u<w;u++)if(Solid(u,v))
                {if(!Solid(u,v-1))Edge(u,v,u+1,v);if(!Solid(u,v+1))Edge(u,v+1,u+1,v+1);if(!Solid(u-1,v))Edge(u,v,u,v+1);if(!Solid(u+1,v))Edge(u+1,v,u+1,v+1);}
            }
            geometry.Freeze();contour=geometry;_sceneContours[contourFile]=contour;
        }
        _sceneContour??=new System.Windows.Shapes.Path{Stroke=Brushes.DeepSkyBlue,StrokeThickness=1.5,IsHitTestVisible=false};
        var outline=contour.Clone();var tx=p.Width/bitmap.PixelWidth;var ty=p.Height/bitmap.PixelHeight;
        outline.Transform=new MatrixTransform(a[0]*tx*52/53,a[1]*tx*26/27,a[2]*ty*52/53,a[3]*ty*26/27,p.X*52/53,p.Y*26/27);
        _sceneContour.Data=outline;
        if(!OverlayCanvas.Children.Contains(_sceneContour))OverlayCanvas.Children.Add(_sceneContour);
        ToolTip=$"GFX {p.Asset} · pieza {p.Id} · celda {p.SourceCell} · capa {p.Layer}";
        _vm.ShowScene20Piece(p,_sceneAlpha[scene.ResolveAsset(scene.Document.Assets[p.Asset])]);
    }
    private bool TryScene20Up(MouseButtonEventArgs e)
    {
        if(_sceneDrag is null||e.ChangedButton!=MouseButton.Left)return false;
        var p=_sceneDrag;_sceneDrag=null;ReleaseMouseCapture();if(_sceneDragOutline is not null)OverlayCanvas.Children.Remove(_sceneDragOutline);var pos=e.GetPosition(this);var (x,y)=_camera.ViewportToContent(pos.X,pos.Y);
        _vm?.MoveScene20Piece(p,_sceneBefore.X+x*53/52-_sceneStart.X,_sceneBefore.Y+y*27/26-_sceneStart.Y);e.Handled=true;return true;
    }
}
