using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RufusMapEditor.App.Services;
using RufusMapEditor.App.ViewModels;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.App;

public sealed class MapTriggersWindow : Window
{
    private readonly Func<int,MapTriggerMap> _load;
    private readonly Func<int,int,int,Task<MapTriggerMap>>? _place;
    private readonly Func<MapTriggerMap,Window,Task<MapTriggerMap>>? _publish;
    private readonly TextBox[] _ids=[new(),new()];
    private readonly TextBlock[] _labels=[new(),new()];
    private readonly ComboBox[] _gfx=[new(),new()];
    private readonly RadioButton[] _solMode=[new(),new()];
    private readonly RadioButton[] _arrivalMode=[new(),new()];
    private readonly Canvas[] _views=[new(),new()];
    private readonly MapTriggerMap?[] _data=new MapTriggerMap?[2];
    private readonly int?[] _suns=new int?[2];
    private readonly int?[] _arrivals=new int?[2];
    private readonly StackPanel[] _inputs=[new(),new()];
    private readonly CheckBox _return=new(){Content="Crear tambien la conexion de vuelta",IsChecked=true,Foreground=Brushes.White,Margin=new Thickness(8)};
    private readonly Button _save=new(){Content="Guardar mapas y conexion",Padding=new Thickness(12,7,12,7),Margin=new Thickness(8),Foreground=Brushes.Black,Background=Brushes.Orange};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8),Foreground=Brushes.White};
    private WorldTriggerRow[]? _rows;
    private bool _busy;
    private bool _completed;
    public MapTriggersWindow(IEnumerable<int> ids,Func<int,MapTriggerMap> load,int sourceMap,int? sourceCell,
        Func<int,int,int,Task<MapTriggerMap>>? place=null,Func<MapTriggerMap,Window,Task<MapTriggerMap>>? publish=null)
    {
        _load=load;_place=place;_publish=publish;
        Title="Conectar triggers - modo MAPA";Width=1200;Height=800;MinWidth=900;MinHeight=650;
        Background=new SolidColorBrush(Color.FromRgb(39,36,30));Foreground=Brushes.White;
        var root=new DockPanel();Content=root;
        var help=new TextBlock{Text="1. Escribe las IDs y pulsa Cargar (o Intro).  2. Elige el GFX y pulsa una celda para colocar el sol.  3. Verde: aparicion automatica hacia dentro. Para elegir otra, pulsa Marcar aparicion y haz clic. No necesitas Mayus.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12)};
        DockPanel.SetDock(help,Dock.Top);root.Children.Add(help);
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);bottom.Children.Add(_return);bottom.Children.Add(_status);bottom.Children.Add(_save);
        var columns=new Grid();columns.ColumnDefinitions.Add(new());columns.ColumnDefinitions.Add(new());root.Children.Add(columns);
        for(var i=0;i<2;i++) {
            var side=i;var panel=new DockPanel{Margin=new Thickness(8)};Grid.SetColumn(panel,i);columns.Children.Add(panel);
            DockPanel.SetDock(_inputs[i],Dock.Top);panel.Children.Add(_inputs[i]);
            _labels[i].Text=i==0?"Mapa A - sin cargar":"Mapa B - sin cargar";_labels[i].FontWeight=FontWeights.Bold;_labels[i].Foreground=Brushes.White;_inputs[i].Children.Add(_labels[i]);
            var row=new DockPanel{Margin=new Thickness(0,5,0,5)};
            var button=new Button{Content="Cargar",Padding=new Thickness(12,5,12,5),Foreground=Brushes.Black,Background=Brushes.Bisque};DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
            _ids[i].Style=new Style(typeof(TextBox));_ids[i].Foreground=Brushes.Black;_ids[i].Background=Brushes.White;_ids[i].CaretBrush=Brushes.Black;_ids[i].FontSize=17;_ids[i].FontFamily=new FontFamily("Consolas");_ids[i].Padding=new Thickness(6,4,6,4);_ids[i].ToolTip="Map ID: escribe y pulsa Intro";row.Children.Add(_ids[i]);_inputs[i].Children.Add(row);
            button.Click+=(_,_)=>LoadSide(side);_ids[i].KeyDown+=(_,e)=>{if(e.Key==Key.Enter){LoadSide(side);e.Handled=true;}};
            _ids[i].TextChanged+=(_,_)=>{if(_data[side] is {} d&&_ids[side].Text.Trim()!=d.Map.Id.ToString()){_labels[side].Text=$"Mapa {(side==0?"A":"B")} - ID pendiente de cargar";UpdatePlan();}};
            var tools=new WrapPanel{Margin=new Thickness(0,4,0,6)};
            _gfx[i].Style=new Style(typeof(ComboBox));_gfx[i].Foreground=Brushes.Black;_gfx[i].Background=Brushes.White;_gfx[i].ItemsSource=new[]{1029,1030,4829};_gfx[i].SelectedItem=1030;_gfx[i].Width=90;_gfx[i].ToolTip="GFX para soles nuevos. Pulsar un sol existente lo selecciona sin duplicarlo.";
            var itemStyle=new Style(typeof(ComboBoxItem));itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.Black));itemStyle.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.White));_gfx[i].ItemContainerStyle=itemStyle;
            tools.Children.Add(new TextBlock{Text="GFX ",VerticalAlignment=VerticalAlignment.Center});tools.Children.Add(_gfx[i]);
            _solMode[i].Foreground=Brushes.White;_solMode[i].Content=new TextBlock{Text="Colocar / seleccionar sol",Foreground=Brushes.White};_solMode[i].GroupName="mode"+i;_solMode[i].IsChecked=true;_solMode[i].Margin=new Thickness(10,3,8,3);tools.Children.Add(_solMode[i]);
            _arrivalMode[i].Foreground=Brushes.White;_arrivalMode[i].Content=new TextBlock{Text="Marcar aparicion",Foreground=Brushes.White};_arrivalMode[i].GroupName="mode"+i;_arrivalMode[i].Margin=new Thickness(4,3,0,3);tools.Children.Add(_arrivalMode[i]);_inputs[i].Children.Add(tools);
            var automatic=new Button{Content="Restaurar aparicion automatica",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,6),Foreground=Brushes.Black,Background=Brushes.Bisque};automatic.Click+=(_,_)=>{_arrivals[side]=null;_solMode[side].IsChecked=true;UpdatePlan();Draw(0);Draw(1);};_inputs[i].Children.Add(automatic);
            _views[i].Background=Brushes.Black;_views[i].ClipToBounds=true;panel.Children.Add(new Viewbox{Child=_views[i],Stretch=Stretch.Uniform});
            _views[i].MouseLeftButtonDown+=async(_,e)=>{
                if(_busy||_data[side] is not {} data)return;
                var pos=e.GetPosition(_views[side]);var cell=new IsoHitTester(data.Map.Width,data.Map.Height).HitTest(pos.X,pos.Y);
                if(cell is int id)await SelectCellAsync(side,id);e.Handled=true;
            };
        }
        _return.Click+=(_,_)=>{_completed=false;UpdatePlan();Draw(0);Draw(1);};
        _save.Click+=async(_,_)=>await SaveConnectionAsync();
        Closing+=(_,e)=>{if(_busy){e.Cancel=true;_status.Text="Espera a que termine la operacion antes de cerrar.";}};
        _ids[0].Text=sourceMap.ToString();LoadSide(0);
        if(sourceCell is int seed&&_data[0]?.Suns.Contains(seed)==true)_suns[0]=seed;
        UpdatePlan();Draw(0);
    }
    private void SetBusy(bool value)
    {
        _busy=value;foreach(var input in _inputs)input.IsEnabled=!value;_return.IsEnabled=!value;_save.IsEnabled=!value&&_rows is not null&&!_completed;
    }
    private void LoadSide(int side)
    {
        if(_busy)return;
        try{
            if(!int.TryParse(_ids[side].Text.Trim(),out var id)||id<=0)throw new InvalidOperationException("Escribe un Map ID positivo y pulsa Cargar.");
            var data=_load(id);if(data.Map.Id!=id)throw new InvalidOperationException("El mapa cargado no coincide con la ID solicitada.");
            _data[side]=data;_suns[side]=null;_arrivals[side]=null;_completed=false;_labels[side].Text=$"Mapa {(side==0?"A":"B")} - ID {id}";Draw(side);UpdatePlan();
        }catch(Exception ex){_data[side]=null;_views[side].Children.Clear();UpdatePlan();_status.Text="No se pudo cargar el mapa: "+ex.Message;}
    }
    private async Task SelectCellAsync(int side,int cell)
    {
        if(_busy||_data[side] is not {} data)return;
        try{
            if(cell<0||cell>=data.Map.Cells.Count)throw new InvalidOperationException("Celda fuera del mapa.");
            _completed=false;
            if(_arrivalMode[side].IsChecked==true)_arrivals[side]=cell;
            else{
                if(!TriggerArrivalPlanner.Walkable(data.Map.Cells[cell]))throw new InvalidOperationException("La celda del sol no es transitable. Elige otra o cambia su transito en el editor.");
                if(!data.Suns.Contains(cell)){
                    if(_place is null)throw new InvalidOperationException("No esta disponible la colocacion del GFX.");
                    SetBusy(true);_data[side]=await _place(data.Map.Id,cell,(int)_gfx[side].SelectedItem);
                }
                _suns[side]=cell;_arrivals[side]=null;
            }
            UpdatePlan();Draw(0);Draw(1);
        }catch(Exception ex){_status.Text=ex.Message;}
        finally{SetBusy(false);}
    }
    private int Arrival(int side)
    {
        if(_arrivals[side] is int manual)return manual;
        if(_data[side] is not {} data||_suns[side] is not int cell)throw new InvalidOperationException($"Mapa {(side==0?"A":"B")}: pulsa Marcar aparicion y elige la celda.");
        var map=data.Map;var corners=IsoGeometry.BuildCellCorners(map.Width,map.Height);var c=IsoGeometry.GetCellCenter(corners[cell]);var crop=IsoGeometry.ExportCrop(map.Width,map.Height);var size=IsoGeometry.ExportImageSize(map.Width,map.Height);
        var x=c.X-crop.X;var y=c.Y-crop.Y;
        var direction=new[]{(y/size.Height,TriggerDirection.Down),((size.Height-y)/size.Height,TriggerDirection.Up),(x/size.Width,TriggerDirection.Right),((size.Width-x)/size.Width,TriggerDirection.Left)}.OrderBy(v=>v.Item1).First().Item2;
        try{return TriggerArrivalPlanner.InwardCell(map,cell,direction);}catch(InvalidOperationException){throw new InvalidOperationException($"Mapa {map.Id}: llegada automatica bloqueada. Pulsa Marcar aparicion y elige otra celda.");}
    }
    private void UpdatePlan()
    {
        _rows=null;_save.IsEnabled=false;
        try{
            if(_data[0] is not {} a||_data[1] is not {} b||_suns[0] is not int sa){_status.Text="Carga ambos mapas y pulsa una celda para colocar el sol. Amarillo: salida; verde: aparicion.";return;}
            if(_ids[0].Text.Trim()!=a.Map.Id.ToString()||_ids[1].Text.Trim()!=b.Map.Id.ToString())throw new InvalidOperationException("Hay una ID escrita sin cargar. Pulsa Cargar antes de continuar.");
            if(a.Map.Id==b.Map.Id)throw new InvalidOperationException("Los mapas A y B deben tener IDs diferentes.");
            if(!a.Suns.Contains(sa)||!TriggerArrivalPlanner.Walkable(a.Map.Cells[sa]))throw new InvalidOperationException("El sol A debe estar colocado en una celda transitable.");
            void ValidateArrival(MapTriggerMap map,int cell){if(cell<0||cell>=map.Map.Cells.Count||map.Suns.Contains(cell)||!TriggerArrivalPlanner.Walkable(map.Map.Cells[cell]))throw new InvalidOperationException("La aparicion debe ser transitable y estar fuera de todos los soles.");}
            var ib=Arrival(1);ValidateArrival(b,ib);
            if(_return.IsChecked==true){
                if(_suns[1] is not int sb||!b.Suns.Contains(sb)||!TriggerArrivalPlanner.Walkable(b.Map.Cells[sb]))throw new InvalidOperationException("Pulsa una celda en B para colocar su sol de vuelta.");
                var ia=Arrival(0);ValidateArrival(a,ia);_rows=[new(a.Map.Id,sa,b.Map.Id,ib),new(b.Map.Id,sb,a.Map.Id,ia)];
            }else _rows=[new(a.Map.Id,sa,b.Map.Id,ib)];
            if((a.Dirty||b.Dirty)&&_publish is null)throw new InvalidOperationException("Hay mapas con cambios que deben publicarse antes de conectar.");
            _status.Text=string.Join("  |  ",_rows.Select(r=>$"{r.Map}: sol {r.Cell} -> {r.TargetMap}: aparicion {r.TargetCell}"));
            if(a.Dirty||b.Dirty)_status.Text+="\nAl guardar se publicaran primero los mapas modificados.";
            _save.IsEnabled=!_busy&&!_completed;
        }catch(Exception ex){_rows=null;_status.Text=ex.Message;}
    }
    private async Task PrepareMapsAsync()
    {
        if(_publish is null)return;
        for(var side=0;side<2;side++){
            _data[side]=await _publish(_data[side]!,this);
            _ids[side].Text=_data[side]!.Map.Id.ToString();
            _labels[side].Text=$"Mapa {(side==0?"A":"B")} - ID {_data[side]!.Map.Id}";
        }
    }
    private async Task SaveConnectionAsync()
    {
        if(_busy||_completed)return;UpdatePlan();if(_rows is null)return;
        SetBusy(true);
        try{
            await PrepareMapsAsync();
            UpdatePlan();Draw(0);Draw(1);if(_rows is null)throw new InvalidOperationException(_status.Text);
            var rows=_rows;
            var review=string.Join("\n",rows.Select(r=>$"{r.Map}, sol {r.Cell} -> {r.TargetMap}, aparicion {r.TargetCell}"));
            if(MessageBox.Show(this,review+"\n\nGuardar conexiones nuevas con respaldo. No se sobrescriben acciones existentes. Su activacion queda pendiente de carga en el servidor; no se reinicia desde aqui.","Revisar conexiones",MessageBoxButton.OKCancel)!=MessageBoxResult.OK){_status.Text="Conexion cancelada: no se han insertado triggers. Los mapas que hayas publicado se conservan.";return;}
            var maps=_data.Select(d=>d!.Map).ToDictionary(m=>m.Id);
            var backup=await WorldTriggerPublisher.SaveAsync(rows,maps,requirePairs:_return.IsChecked==true);
            _completed=true;_rows=null;_status.Text="Conexion guardada en BD. Pendiente de carga en el servidor.\nRespaldo: "+backup;
        }catch(Exception ex){_status.Text="No se ha completado la conexion: "+ex.Message;}
        finally{SetBusy(false);}
    }
    private void Draw(int side)
    {
        var canvas=_views[side];canvas.Children.Clear();if(_data[side] is not {} data)return;var map=data.Map;
        var size=IsoGeometry.ExportImageSize(map.Width,map.Height);canvas.Width=size.Width;canvas.Height=size.Height;
        canvas.Children.Add(new Image{Source=data.Image,Width=size.Width,Height=size.Height,Stretch=Stretch.Fill,IsHitTestVisible=false});
        var tester=new IsoHitTester(map.Width,map.Height);var lines=new StreamGeometry();using(var pen=lines.Open())for(var cell=0;cell<map.Cells.Count;cell++){
            if(!tester.TryGetCellCornersInHitSpace(cell,out var c))continue;pen.BeginFigure(new Point(c.A.X,c.A.Y),false,true);pen.LineTo(new Point(c.B.X,c.B.Y),true,false);pen.LineTo(new Point(c.C.X,c.C.Y),true,false);pen.LineTo(new Point(c.D.X,c.D.Y),true,false);
        }
        lines.Freeze();canvas.Children.Add(new System.Windows.Shapes.Path{Data=lines,Stroke=new SolidColorBrush(Color.FromArgb(55,255,255,255)),StrokeThickness=.6,IsHitTestVisible=false});
        void Mark(int cell,Brush color,double diameter){if(!tester.TryGetCellCornersInHitSpace(cell,out var c))return;var e=new Ellipse{Width=diameter,Height=diameter,Fill=color,Stroke=Brushes.Black,StrokeThickness=1.3,IsHitTestVisible=false};Canvas.SetLeft(e,(c.A.X+c.C.X)/2-diameter/2);Canvas.SetTop(e,(c.A.Y+c.C.Y)/2-diameter/2);canvas.Children.Add(e);}
        foreach(var cell in data.Suns)Mark(cell,Brushes.Goldenrod,8);
        if(_suns[side] is int sun)Mark(sun,Brushes.Gold,15);
        if(side==0&&_return.IsChecked!=true)return;
        try{Mark(Arrival(side),Brushes.LimeGreen,13);}catch(InvalidOperationException){}
    }
}
