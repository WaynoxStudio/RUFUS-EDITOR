using System.IO;
using Path=System.IO.Path;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RufusMapEditor.App.Services;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.App.Controls;

public partial class WorldViewport
{
    private bool _worldTriggerMode;
    private bool _savingWorldTriggers;
    private WorldCellHit? _worldTriggerSource;
    private readonly List<WorldTriggerRow[]> _worldTriggerPairs = new();
    private object? _triggerWorldDocument;

    public void ToggleWorldTriggers()
    {
        if (_vm?.World is null) return;
        if (_worldTriggerMode) { CloseWorldTriggers_Click(this,new RoutedEventArgs());return; }
        if(_vm.IsMultiMapEditMode) { MessageBox.Show("Termina la edición de piezas antes de conectar desde Mundo.");return; }
        _worldTriggerMode=true;_triggerWorldDocument=_vm.World;RestoreWorldTriggerDraft();TriggerToolbar.Visibility=Visibility.Visible;
        Cursor=Cursors.Cross;UpdateWorldTriggerHint();
    }
    private string TriggerDraftPath => Path.Combine(AppSettingsStore.SettingsDirectory,"world-trigger-drafts",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_vm!.World!.WorldId)))+".json");
    private void PersistWorldTriggerDraft()
    {
        if(_vm?.World is null)return;
        try {var path=TriggerDraftPath;Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(_worldTriggerPairs));File.Move(temp,path,true);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){TriggerHint.Text="No se pudo guardar borrador local: "+ex.Message;}
    }
    private void RestoreWorldTriggerDraft()
    {
        if(_worldTriggerPairs.Count>0)return;
        try
        {
            if(!File.Exists(TriggerDraftPath))return;
            var pairs=JsonSerializer.Deserialize<List<WorldTriggerRow[]>>(File.ReadAllText(TriggerDraftPath));if(pairs is null)return;
            var ids=_vm!.World!.Documents.Values.Select(x=>x.Document.Id).ToHashSet();
            if(pairs.All(p=>p.Length==2&&p.All(r=>ids.Contains(r.Map)&&ids.Contains(r.TargetMap))))_worldTriggerPairs.AddRange(pairs);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){TriggerHint.Text="No se pudo recuperar el borrador: "+ex.Message;}
    }
    public bool CanCloseWorldTriggerSession() => !_savingWorldTriggers && (_worldTriggerPairs.Count==0 || MessageBox.Show("Hay conexiones pendientes. Se conserva su borrador local. ?Cerrar este mundo?","Conexiones de Mundo",MessageBoxButton.YesNo)==MessageBoxResult.Yes);
    private void ResetWorldTriggerSession()
    {
        _worldTriggerMode=false;_worldTriggerSource=null;_worldTriggerPairs.Clear();_triggerWorldDocument=null;
        if(TriggerToolbar is not null)TriggerToolbar.Visibility=Visibility.Collapsed;
    }
    private bool IsInsideTriggerToolbar(DependencyObject? node)
    {
        while(node is not null) { if(ReferenceEquals(node,TriggerToolbar))return true;node=VisualTreeHelper.GetParent(node); }
        return false;
    }
    private void UpdateWorldTriggerHint(string? message=null)
    {
        TriggerHint.Text=(message is null?"":message+"\n")+$"CONEXIONES EN MUNDO · {_worldTriggerPairs.Count} enlaces de ida y vuelta pendientes.\n"+
            (_worldTriggerSource is null ? "Pulsa un sol de salida y después el sol del otro mapa." : "Ahora pulsa el sol del mapa de destino.")+
            " Rueda: zoom. Botón central o Espacio + arrastrar: mover vista. Mayús + clic: ajustar llegada del último enlace en ese mapa.";
    }
    private WorldCellHit? TriggerHit(Point position)
    {
        if(_vm?.World is null)return null;
        var (wx,wy)=ToWorldPixel(position);
        return WorldMapHitTest.HitTestCell(wx,wy,_vm.EnumerateAllPlaced().Select(x=>(x.Item1.WorldX,x.Item1.WorldY,x.Item2.Key,x.Item2.Document)),_vm.MosaicMode);
    }
    private TriggerDirection InwardFromEdge(MapDocument map,int cell)
    {
        var corners=IsoGeometry.BuildCellCorners(map.Width,map.Height);var c=IsoGeometry.GetCellCenter(corners[cell]);
        var size=IsoGeometry.FullCanvasSize(map.Width,map.Height);
        var options=new[]{(c.Y/size.Height,TriggerDirection.Down),((size.Height-c.Y)/size.Height,TriggerDirection.Up),(c.X/size.Width,TriggerDirection.Right),((size.Width-c.X)/size.Width,TriggerDirection.Left)};
        return options.MinBy(x=>x.Item1).Item2;
    }
    private void HandleWorldTriggerClick(Point position,bool manualArrival)
    {
        if(_savingWorldTriggers||_vm?.World is null)return;
        if(!ReferenceEquals(_triggerWorldDocument,_vm.World)){ResetWorldTriggerSession();return;}
        var hit=TriggerHit(position);if(hit is not WorldCellHit target)return;
        var map=_vm.World.Documents[target.DocumentKey].Document;
        try
        {
            if(!TriggerArrivalPlanner.Walkable(map.Cells[target.CellId]))throw new InvalidOperationException("Elige una celda transitable.");
            if(manualArrival)
            {
                if(_worldTriggerPairs.Count==0)throw new InvalidOperationException("Marca primero los dos soles.");
                var pair=_worldTriggerPairs[^1];var index=Array.FindIndex(pair,r=>r.TargetMap==map.Id);
                if(index<0)throw new InvalidOperationException("La llegada debe estar en uno de los dos mapas del último enlace.");
                if(_worldTriggerPairs.SelectMany(x=>x).Any(r=>r.Map==map.Id&&r.Cell==target.CellId))throw new InvalidOperationException("No puedes aparecer sobre un sol.");
                pair[index]=pair[index] with { TargetCell=target.CellId };PersistWorldTriggerDraft();UpdateWorldTriggerHint("Llegada manual ajustada.");RedrawAll();return;
            }
            if(_worldTriggerPairs.SelectMany(x=>x).Any(r=>(r.Map==map.Id&&r.Cell==target.CellId)||(r.TargetMap==map.Id&&r.TargetCell==target.CellId)))throw new InvalidOperationException("Esa celda ya contiene un sol o una llegada pendiente.");
            if(_worldTriggerSource is not WorldCellHit source)
            { _worldTriggerSource=target;UpdateWorldTriggerHint($"Sol marcado: mapa {map.Id}, celda {target.CellId}.");RedrawAll();return; }
            var a=_vm.World.Documents[source.DocumentKey].Document;
            if(a.Id==map.Id)throw new InvalidOperationException("El segundo sol debe pertenecer a otro Map ID.");
            var dx=target.WorldGridX-source.WorldGridX;var dy=target.WorldGridY-source.WorldGridY;
            var inwardA=InwardFromEdge(a,source.CellId);var inwardB=InwardFromEdge(map,target.CellId);
            if(Math.Abs(dx)+Math.Abs(dy)==1)
            {var travel=dx>0?TriggerDirection.Right:dx<0?TriggerDirection.Left:dy>0?TriggerDirection.Down:TriggerDirection.Up;inwardA=TriggerArrivalPlanner.Opposite(travel);inwardB=travel;}
            var arrivalA=TriggerArrivalPlanner.InwardCell(a,source.CellId,inwardA);var arrivalB=TriggerArrivalPlanner.InwardCell(map,target.CellId,inwardB);
            if(_worldTriggerPairs.SelectMany(x=>x).Any(r=>(r.Map==a.Id&&r.Cell==arrivalA)||(r.Map==map.Id&&r.Cell==arrivalB)))throw new InvalidOperationException("La llegada automática coincide con otro sol pendiente.");
            _worldTriggerPairs.Add([new(a.Id,source.CellId,map.Id,arrivalB),new(map.Id,target.CellId,a.Id,arrivalA)]);
            _worldTriggerSource=null;PersistWorldTriggerDraft();UpdateWorldTriggerHint($"Enlazados {a.Id} ↔ {map.Id}. Puedes seguir con los demás.");RedrawAll();
        }
        catch(InvalidOperationException ex){UpdateWorldTriggerHint(ex.Message);}
    }
    private void UndoWorldTrigger_Click(object sender,RoutedEventArgs e)
    {
        if(_savingWorldTriggers)return;
        if(_worldTriggerSource is not null)_worldTriggerSource=null;else if(_worldTriggerPairs.Count>0)_worldTriggerPairs.RemoveAt(_worldTriggerPairs.Count-1);
        PersistWorldTriggerDraft();UpdateWorldTriggerHint();RedrawAll();if(e.RoutedEvent is not null)e.Handled=true;
    }
    private void CloseWorldTriggers_Click(object sender,RoutedEventArgs e)
    {
        if(_savingWorldTriggers)return;
        if(_worldTriggerPairs.Count>0&&MessageBox.Show("Hay enlaces sin guardar. ¿Cerrar y descartarlos?","Conexiones de Mundo",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        _worldTriggerPairs.Clear();PersistWorldTriggerDraft();ResetWorldTriggerSession();Cursor=Cursors.Arrow;RedrawAll();if(e.RoutedEvent is not null)e.Handled=true;
    }
    private async void SaveWorldTriggers_Click(object sender,RoutedEventArgs e)
    {
        if(e.RoutedEvent is not null)e.Handled=true;if(_savingWorldTriggers||_worldTriggerPairs.Count==0||_vm?.World is null)return;
        var rows=_worldTriggerPairs.SelectMany(x=>x).ToArray();
        var review=string.Join("\n",rows.Take(12).Select(r=>$"{r.Map}:{r.Cell} → {r.TargetMap}:{r.TargetCell}"));
        if(MessageBox.Show($"Guardar {_worldTriggerPairs.Count} enlaces de ida y vuelta:\n{review}\n\nSe rechazan acciones existentes y se crea respaldo. La activación en el servidor requiere recarga; no se reinicia desde aquí.","Guardar conexiones de Mundo",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        _savingWorldTriggers=true;TriggerToolbar.IsEnabled=false;
        try
        {
            var ids=rows.SelectMany(r=>new[]{r.Map,r.TargetMap}).ToHashSet();
            var maps=_vm.World.Documents.Values.Where(x=>ids.Contains(x.Document.Id)).GroupBy(x=>x.Document.Id).ToDictionary(g=>g.Key,g=>g.First().Document);
            var backup=await WorldTriggerPublisher.SaveAsync(rows,maps);
            _worldTriggerPairs.Clear();_worldTriggerSource=null;PersistWorldTriggerDraft();UpdateWorldTriggerHint($"Guardados {rows.Length/2} enlaces en BD. Pendiente activarlos en servidor.");RedrawAll();MessageBox.Show("Guardado con respaldo en:\n"+backup);
        }
        catch(Exception ex){UpdateWorldTriggerHint("No se completó el guardado: "+ex.Message);}
        finally{_savingWorldTriggers=false;TriggerToolbar.IsEnabled=true;}
    }
    private void DrawWorldTriggers()
    {
        if(!_worldTriggerMode||_vm?.World is null)return;
        var geometry=new StreamGeometry();
        var locations=_vm.EnumerateAllPlaced().GroupBy(x=>x.Item2.Document.Id).ToDictionary(g=>g.Key,g=>g.First());
        var shapes=new Dictionary<(int,int),IsoGeometry.CellCorners[]>();
        var positions=new Dictionary<(int,int),(double X,double Y)>();
        (double X,double Y)? Position(int mapId,int cell)
        {
            if(positions.TryGetValue((mapId,cell),out var cached))return cached;
            if(!locations.TryGetValue(mapId,out var item))return null;
            var map=item.Item2.Document;var p=item.Item1;var rect=_vm.GetSelectionRect(p,map,_vm.MosaicMode);var crop=IsoGeometry.ExportCrop(map.Width,map.Height);
            if(!shapes.TryGetValue((map.Width,map.Height),out var corners))shapes[(map.Width,map.Height)]=corners=IsoGeometry.BuildCellCorners(map.Width,map.Height);
            var c=IsoGeometry.GetCellCenter(corners[cell]);var result=(rect.X+c.X-crop.X-_contentOffsetX,rect.Y+c.Y-crop.Y-_contentOffsetY);positions[(mapId,cell)]=result;return result;
        }
        void Dot(int map,int cell,Brush color)
        {
            var point=Position(map,cell);if(point is null)return;var (x,y)=point.Value;var radius=6/Math.Max(.1,_camera.Zoom);
            if(!IsMapVisible(x-radius,y-radius,radius*2,radius*2))return;
            var dot=new Ellipse{Width=radius*2,Height=radius*2,Fill=color,Stroke=Brushes.Black,StrokeThickness=1/Math.Max(.1,_camera.Zoom),IsHitTestVisible=false};Canvas.SetLeft(dot,x-radius);Canvas.SetTop(dot,y-radius);OverlayCanvas.Children.Add(dot);
        }
        using(var pen=geometry.Open())foreach(var pair in _worldTriggerPairs)
        {
            var a=pair[0];var b=pair[1];var pa=Position(a.Map,a.Cell);var pb=Position(b.Map,b.Cell);
            if(pa is not null&&pb is not null){pen.BeginFigure(new Point(pa.Value.X,pa.Value.Y),false,false);pen.LineTo(new Point(pb.Value.X,pb.Value.Y),true,false);}
            foreach(var row in pair){Dot(row.Map,row.Cell,Brushes.Gold);Dot(row.TargetMap,row.TargetCell,Brushes.LimeGreen);}
        }
        geometry.Freeze();OverlayCanvas.Children.Add(new System.Windows.Shapes.Path{Data=geometry,Stroke=Brushes.Gold,StrokeThickness=2/Math.Max(.1,_camera.Zoom),IsHitTestVisible=false});
        if(_worldTriggerSource is WorldCellHit source)Dot(_vm.World.Documents[source.DocumentKey].Document.Id,source.CellId,Brushes.Orange);
    }
}
