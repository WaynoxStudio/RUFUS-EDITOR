using System.Windows;
using System.Windows.Media;
using RufusMapEditor.App.Services;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.LegacyCompatibility.Database;
using RufusMapEditor.LegacyCompatibility.MapData;
namespace RufusMapEditor.App.ViewModels;
public sealed record MapTriggerMap(MapDocument Map,ImageSource? Image,int[] Suns,bool Dirty);
public sealed partial class MainViewModel
{
    private RelayCommand? _connectMapTriggersCommand;
    private Window? _mapTriggerPublishOwner;
    private bool _lastMapPublishCompleted;
    public RelayCommand ConnectMapTriggersCommand=>_connectMapTriggersCommand??=new(()=>OpenMapTriggers(),()=>CurrentMap is not null);
    public int[] MapTriggerSuns()=>CurrentMap is null?[]:TriggerMarkerResolver.Find(CurrentMap,ActiveDocument?.Scene20,_library.RootPath??"");
    private MapTriggerMap LoadTriggerMap(int id)
    {
        var open=FindOpenDocument(id);var map=open?.Map??_library.LoadMapDocument(id);
        var scene=open?.Scene20;var file=System.IO.Path.Combine(_library.RootPath!,"Dofus20",id+".scene20.json");
        if(scene is null&&System.IO.File.Exists(file))scene=Scene20Session.Load(file);
        ImageSource? image=open?.MapImage;
        if(image is null){var render=_library.Render(map,BuildRenderOptions());using(render.Image)image=BitmapConversion.ToBitmapSource(render.Image);}
        return new(map,image,TriggerMarkerResolver.Find(map,scene,_library.RootPath!),open?.IsDirty==true);
    }
    public async Task<MapTriggerMap> PlaceMapTriggerSunAsync(int mapId,int cell,int gfx)
    {
        if(!TriggerMarkerResolver.IsSun(gfx))throw new InvalidOperationException("Elige 1029, 1030 o 4829.");
        await LoadMapAsync(mapId);var doc=ActiveDocument;
        if(doc?.MapId!=mapId)throw new InvalidOperationException("No se pudo activar el mapa solicitado.");
        if(cell<0||cell>=doc.Map.Cells.Count||!RufusMapEditor.Rendering.TriggerArrivalPlanner.Walkable(doc.Map.Cells[cell]))throw new InvalidOperationException("El sol necesita una celda transitable. Cambia el transito de esa celda o elige otra.");
        if(MapTriggerSuns().Contains(cell))return LoadTriggerMap(mapId);
        var layer=PaintLayer;var selected=SelectedGfxId;var blocked=PaintMarksUnwalkable;var rotation=BrushRotation;var flip=BrushFlip;
        try {
            PaintLayer=PaintLayer.Object1;SelectedGfxId=gfx;PaintMarksUnwalkable=false;BrushRotation=0;BrushFlip=false;
            if(doc.Scene20 is not null){
                doc.HitTester.TryGetCellCornersInHitSpace(cell,out var c);
                AddScene20Brush(cell,(c.A.X+c.C.X)/2,(c.A.Y+c.C.Y)/2);
            }else{
                if(doc.Map.Cells[cell].Object1GfxId!=0){
                    if(doc.Map.Cells[cell].Object2GfxId!=0)throw new InvalidOperationException("Ambas capas de esa celda tienen objetos. Elige otra celda: no se sobrescriben.");
                    PaintLayer=PaintLayer.Object2;
                }
                BeginPaintStroke();PaintCell(cell,false);FinishStroke();
            }
            if(!MapTriggerSuns().Contains(cell))throw new InvalidOperationException("No se pudo colocar el sol: "+StatusText);
            await RerenderAsync();return LoadTriggerMap(mapId);
        }finally{PaintLayer=layer;SelectedGfxId=selected;PaintMarksUnwalkable=blocked;BrushRotation=rotation;BrushFlip=flip;}
    }
    private async Task<MapTriggerMap> PublishTriggerMapAsync(MapTriggerMap data,Window owner)
    {
        var open=_openDocuments.FirstOrDefault(d=>ReferenceEquals(d.Map,data.Map));
        if(open is null){await LoadMapAsync(data.Map.Id);open=ActiveDocument;}
        else ActivateDocument(open);
        if(open is null||!ReferenceEquals(open.Map,data.Map)&&open.MapId!=data.Map.Id)throw new InvalidOperationException("No se pudo abrir el mapa para publicarlo.");
        var db=_settings.Database;var password=DatabasePasswordProtector.Unprotect(db.PasswordProtectedBase64);
        var repo=new MysqlMapasRepository(db,password);var row=await repo.TryGetAsync(open.MapId);
        if(row is not null&&!open.IsDirty&&open.Scene20 is null){
            var probe=new MapPublishService(repo,System.IO.Path.Combine(AppSettingsStore.SettingsDirectory,"db-backups"),db.Database+"."+db.Table);
            var prepared=await probe.PrepareAsync(open.Map);
            if(prepared.NoChanges){
                if(string.IsNullOrEmpty(row.Key)){
                    if(!await SaveOfficialMapAsync())throw new InvalidOperationException("No se pudo guardar el SWF del mapa.");
                    await PublishNativeTriggerMapAsync(open);
                }
                return LoadTriggerMap(open.MapId);
            }
        }
        if(row is not null&&!string.IsNullOrEmpty(row.Key)&&open.Scene20 is null)throw new InvalidOperationException("Este mapa usa SWF cifrado. No se modifica la BD desde este flujo; hay que preparar su exportacion cifrada antes de conectar soles nuevos.");
        _mapTriggerPublishOwner=owner;
        try {await PublishToDatabaseAsync();}finally{_mapTriggerPublishOwner=null;}
        row=await repo.TryGetAsync(open.MapId);
        if(!_lastMapPublishCompleted||row is null||open.IsDirty||row.MapData!=MapDataCodec.EncodeMap(open.Map.Cells.ToArray()))throw new InvalidOperationException("La publicacion del mapa no se completo. No se han guardado conexiones.");
        if(open.Scene20 is null)await PublishNativeTriggerMapAsync(open);
        return LoadTriggerMap(open.MapId);
    }
    private Task<string> PublishNativeTriggerMapAsync(OpenMapDocument open)=>RunScene20ToolAsync("publish_trigger_map.py","--map-id",open.MapId.ToString(),"--library",_library.RootPath!,"--clips",ImportedMapClientPublisher.ResolveClientClips(_settings.ClipsRootPath));
    public void OpenMapTriggers(int? sourceCell=null)
    {
        if(CurrentMap is null)return;
        try {
            var window=new RufusMapEditor.App.MapTriggersWindow(MapIds.Append(CurrentMap.Id).Distinct(),LoadTriggerMap,CurrentMap.Id,sourceCell,PlaceMapTriggerSunAsync,PublishTriggerMapAsync){Owner=Application.Current.MainWindow};window.ShowDialog();
        }catch(Exception ex){MessageBox.Show("No se pudieron preparar los triggers: "+ex.Message,"Conectar triggers");}
    }
}
