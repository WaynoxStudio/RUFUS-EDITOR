using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Input;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.App;

public sealed class WorldTriggersWindow : Window
{
    private sealed record Choice(string Key, MapDocument Map) { public override string ToString() => $"{Map.Id} · ({Map.WorldX}, {Map.WorldY})"; }
    private readonly WorldViewModel _world;
    private readonly ComboBox[] _maps = [new(),new()];
    private readonly Canvas[] _views = [new(),new()];
    private readonly ComboBox[] _directions = [new(),new()];
    private readonly int?[] _suns = new int?[2];
    private readonly int?[] _arrivals = new int?[2];
    private readonly TextBlock _status = new() { TextWrapping=TextWrapping.Wrap, Margin=new Thickness(8) };
    private readonly Button _save = new() { Content="Guardar conexión y vuelta en BD", Padding=new Thickness(12,6,12,6), Margin=new Thickness(8) };
    private WorldTriggerRow[]? _rows;
    public WorldTriggersWindow(WorldViewModel world)
    {
        _world=world;Title="Conectar soles · Mundo";Width=1150;Height=700;MinWidth=900;MinHeight=600;Background=new SolidColorBrush(Color.FromRgb(39,36,30));Foreground=Brushes.White;
        var root=new DockPanel();Content=root;
        var help=new TextBlock { Text="Selecciona dos mapas y pulsa en cada imagen para colocar el sol. Elige hacia dónde queda el interior: la llegada se calcula una celda hacia dentro. Amarillo: sol; verde: aparición.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12) };DockPanel.SetDock(help,Dock.Top);root.Children.Add(help);
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);bottom.Children.Add(_status);bottom.Children.Add(_save);root.Children.Add(bottom);
        var columns=new Grid();columns.ColumnDefinitions.Add(new());columns.ColumnDefinitions.Add(new());root.Children.Add(columns);
        var choices=world.World!.Documents.Select(p=>new Choice(p.Key,p.Value.Document)).OrderBy(p=>p.Map.Id).ToArray();
        for(int i=0;i<2;i++)
        {
            int side=i;var panel=new DockPanel { Margin=new Thickness(8) };Grid.SetColumn(panel,i);columns.Children.Add(panel);
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
            top.Children.Add(new TextBlock { Text=i==0?"Mapa A":"Mapa B" });
            _maps[i].ItemsSource=choices;top.Children.Add(_maps[i]);
            top.Children.Add(new TextBlock { Text="Mayus + clic: elegir llegada manual", Margin=new Thickness(0,3,0,3) });
            top.Children.Add(new TextBlock { Text="Desde el sol, el interior queda hacia:" });
            _directions[i].ItemsSource=new[]{"Arriba","Abajo","Izquierda","Derecha"};_directions[i].SelectedIndex=i==0?1:0;top.Children.Add(_directions[i]);
            var box=new Viewbox { Stretch=Stretch.Uniform,Child=_views[i] };panel.Children.Add(box);
            _maps[i].SelectionChanged+=(_,_)=>{_suns[side]=null;_arrivals[side]=null;SuggestDirections();Draw(side);UpdatePlan();};
            _directions[i].SelectionChanged+=(_,_)=>{_arrivals[side]=null;UpdatePlan();Draw(0);Draw(1);};
            _views[i].Background=Brushes.Black;_views[i].ClipToBounds=true;
            _views[i].MouseLeftButtonDown+=(_,e)=>
            {
                if(_maps[side].SelectedItem is not Choice choice)return;
                var point=e.GetPosition(_views[side]);var crop=IsoGeometry.ExportCrop(choice.Map.Width,choice.Map.Height);
                var tester=new IsoHitTester(choice.Map.Width,choice.Map.Height);var selected=tester.HitTest(point.X,point.Y);
                if((Keyboard.Modifiers & ModifierKeys.Shift)!=0)_arrivals[side]=selected;else{_suns[side]=selected;_arrivals[side]=null;}
                UpdatePlan();Draw(0);Draw(1);
            };
            if(choices.Length>i)_maps[i].SelectedIndex=i;
        }
        _save.Click+=async(_,_)=>
        {
            UpdatePlan();if(_rows is null)return;
            var rows=_rows;
            if(MessageBox.Show(this,string.Join("\n",rows.Select(r=>$"{r.Map}, sol {r.Cell} → {r.TargetMap}, llegada {r.TargetCell}"))+"\n\nSe crearán solo conexiones nuevas, con respaldo. Las acciones existentes se rechazan.\nEl servidor debe volver a cargar estos mapas para activarlas; esta ventana no reinicia ni recarga el servidor.","Revisar conexiones",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
            _save.IsEnabled=false;
            try { var maps = _maps.Select(x => ((Choice)x.SelectedItem).Map).ToDictionary(x => x.Id); var backup=await WorldTriggerPublisher.SaveAsync(rows,maps);MessageBox.Show(this,"Conexiones guardadas en BD. Pendientes de carga en el servidor.\nRespaldo: "+backup);_suns[0]=_suns[1]=null;_arrivals[0]=_arrivals[1]=null;UpdatePlan();Draw(0);Draw(1); }
            catch(Exception ex) { MessageBox.Show(this,"No se pudo completar el guardado: "+ex.Message); }
            finally { _save.IsEnabled=_rows is not null; }
        };
        UpdatePlan();
    }
    private void SuggestDirections()
    {
        if (_maps[0].SelectedItem is not Choice a || _maps[1].SelectedItem is not Choice b) return;
        var dx=b.Map.WorldX-a.Map.WorldX;var dy=b.Map.WorldY-a.Map.WorldY;
        if(dx==0&&dy==0)return;
        var travel=Math.Abs(dx)>Math.Abs(dy) ? (dx>0?TriggerDirection.Right:TriggerDirection.Left) : (dy>0?TriggerDirection.Down:TriggerDirection.Up);
        _directions[0].SelectedIndex=(int)TriggerArrivalPlanner.Opposite(travel);
        _directions[1].SelectedIndex=(int)travel;
    }
    private void UpdatePlan()
    {
        _rows=null;_save.IsEnabled=false;
        try
        {
            if(_maps[0].SelectedItem is not Choice a||_maps[1].SelectedItem is not Choice b||_suns[0] is not int sa||_suns[1] is not int sb) { _status.Text="Selecciona el sol en ambos mapas.";return; }
            if(a.Map.Id==b.Map.Id)throw new InvalidOperationException("Selecciona dos Map IDs diferentes.");
            if(!TriggerArrivalPlanner.Walkable(a.Map.Cells[sa])||!TriggerArrivalPlanner.Walkable(b.Map.Cells[sb]))throw new InvalidOperationException("Los soles deben estar en celdas transitables.");
            var ia=_arrivals[0] ?? TriggerArrivalPlanner.InwardCell(a.Map,sa,(TriggerDirection)_directions[0].SelectedIndex);
            var ib=_arrivals[1] ?? TriggerArrivalPlanner.InwardCell(b.Map,sb,(TriggerDirection)_directions[1].SelectedIndex);
            if(ia==sa||ib==sb||!TriggerArrivalPlanner.Walkable(a.Map.Cells[ia])||!TriggerArrivalPlanner.Walkable(b.Map.Cells[ib]))throw new InvalidOperationException("La aparici?n debe ser transitable y estar separada del sol.");
            _rows=[new(a.Map.Id,sa,b.Map.Id,ib),new(b.Map.Id,sb,a.Map.Id,ia)];
            _status.Text=$"A {a.Map.Id}: sol {sa}, aparición {ia}     ↔     B {b.Map.Id}: sol {sb}, aparición {ib}";_save.IsEnabled=true;
        } catch(Exception ex) { _status.Text=ex.Message; }
    }
    private void Draw(int side)
    {
        var canvas=_views[side];canvas.Children.Clear();if(_maps[side].SelectedItem is not Choice choice)return;
        var size=IsoGeometry.ExportImageSize(choice.Map.Width,choice.Map.Height);canvas.Width=size.Width;canvas.Height=size.Height;
        var image=new Image { Source=_world.GetThumbnail(choice.Key),Width=size.Width,Height=size.Height,Stretch=Stretch.Fill };canvas.Children.Add(image);
        var tester=new IsoHitTester(choice.Map.Width,choice.Map.Height);
        var lines=new StreamGeometry();using(var pen=lines.Open())
        for(int id=0;id<choice.Map.Cells.Count;id++)
        {
            if(!tester.TryGetCellCornersInHitSpace(id,out var c))continue;
            pen.BeginFigure(new Point(c.A.X,c.A.Y),false,true);pen.LineTo(new Point(c.B.X,c.B.Y),true,false);pen.LineTo(new Point(c.C.X,c.C.Y),true,false);pen.LineTo(new Point(c.D.X,c.D.Y),true,false);
        }
        lines.Freeze();canvas.Children.Add(new System.Windows.Shapes.Path {Data=lines,Stroke=new SolidColorBrush(Color.FromArgb(45,255,255,255)),StrokeThickness=.6,IsHitTestVisible=false});
        if(_suns[side] is not int sun)return;
        var corners=IsoGeometry.BuildCellCorners(choice.Map.Width,choice.Map.Height);var crop=IsoGeometry.ExportCrop(choice.Map.Width,choice.Map.Height);
        void Mark(int cell,Brush color) {var center=IsoGeometry.GetCellCenter(corners[cell]);var mark=new Ellipse {Width=18,Height=18,Fill=color,Stroke=Brushes.Black,StrokeThickness=2,IsHitTestVisible=false};Canvas.SetLeft(mark,center.X-crop.X-9);Canvas.SetTop(mark,center.Y-crop.Y-9);canvas.Children.Add(mark);}
        Mark(sun,Brushes.Gold);
        try{Mark(_arrivals[side] ?? TriggerArrivalPlanner.InwardCell(choice.Map,sun,(TriggerDirection)_directions[side].SelectedIndex),Brushes.LimeGreen);}catch(InvalidOperationException){}
    }
}
