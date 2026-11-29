using System.IO;
using RufusMapEditor.LegacyCompatibility.Database;
using RufusMapEditor.App.Services;
using System.Diagnostics;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.LegacyCompatibility.MapData;
using RufusMapEditor.LegacyCompatibility.Editing;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.App.ViewModels;
public sealed partial class MainViewModel
{
    private bool AskMapEnvironment()
    {
        if(CurrentMap is null)return false;
        if(CurrentMap.Outdoor is not null)return true;
        var dialog=new System.Windows.Window{Title="Tipo de mapa",Width=360,Height=190,ResizeMode=System.Windows.ResizeMode.NoResize,WindowStartupLocation=System.Windows.WindowStartupLocation.CenterOwner,Owner=System.Windows.Application.Current.MainWindow};
        var panel=new System.Windows.Controls.StackPanel{Margin=new System.Windows.Thickness(16)};dialog.Content=panel;
        panel.Children.Add(new System.Windows.Controls.TextBlock{Text="¿El mapa es exterior o interior?",Margin=new System.Windows.Thickness(0,0,0,12)});
        var choice=new System.Windows.Controls.ComboBox{ItemsSource=new[]{"Exterior","Interior"},SelectedIndex=-1};panel.Children.Add(choice);
        var ok=new System.Windows.Controls.Button{Content="Continuar",Margin=new System.Windows.Thickness(0,12,0,0),IsDefault=true};panel.Children.Add(ok);
        ok.Click+=(_,_)=>{if(choice.SelectedIndex>=0)dialog.DialogResult=true;};
        if(dialog.ShowDialog()!=true)return false;
        CurrentMap.Outdoor=choice.SelectedIndex==0;
        if(ActiveDocument?.Scene20 is {} scene)scene.Document.Outdoor=CurrentMap.Outdoor;
        ActiveDocument?.NotifyDirtyChanged();return true;
    }
    public void StampImportedPiece(Scene20Piece source,double x,double y,int cellId)
    {
        if(ActiveDocument?.Scene20 is not {} scene || _session is null || source.Locked || !scene.Document.Assets.ContainsKey(source.Asset))return;
        var copy=System.Text.Json.JsonSerializer.Deserialize<Scene20Piece>(System.Text.Json.JsonSerializer.Serialize(source))!;
        copy.Id="stamp_"+Guid.NewGuid().ToString("N");copy.Locked=false;copy.X=x-copy.Width/2;copy.Y=y-copy.Height;copy.Order=scene.Document.Pieces.Max(p=>p.Order)+1;
        var binding=Scene20NativeSlot.Prepare(scene.Document,cellId,copy.Layer<=0?1:2);
        copy.NativeCell=binding?.Cell;copy.NativeGfxId=binding?.GfxId;
        var command=new ScenePieceCommand("Duplicar GFX",()=>{ApplySceneNativeBinding(scene,binding,true);scene.Document.Pieces.Add(copy);},()=>{scene.Document.Pieces.Remove(copy);ApplySceneNativeBinding(scene,binding,false);});
        command.Execute(CurrentMap!);_session.History.PushExecuted(command);AfterHistoryChange();_ = RerenderAsync();
    }
    private async Task<bool> PrepareImportedDatabaseTargetAsync()
    {
        if (CurrentMap is null || ActiveDocument?.Scene20 is not { } scene) return false;
        var document=ActiveDocument;
        var db=_settings.Database;
        if(db is null || string.IsNullOrWhiteSpace(db.Host)){OpenDatabaseSettings();return false;}
        if(!System.Text.RegularExpressions.Regex.IsMatch(db.Table,@"^\w+$"))throw new InvalidDataException("Tabla no válida");
        using var conn=new MySqlConnector.MySqlConnection(db.BuildConnectionString(DatabasePasswordProtector.Unprotect(db.PasswordProtectedBase64)));
        await conn.OpenAsync();
        using var cmd=new MySqlConnector.MySqlCommand("SELECT COALESCE(MAX(id),0)+1 FROM `"+db.Table+"`",conn);
        var proposed=Convert.ToInt32(await cmd.ExecuteScalarAsync());
        while(MapIds.Contains(proposed)||_openDocuments.Any(d=>d.MapId==proposed))proposed=checked(proposed+1);
        var dialog=new System.Windows.Window{Title="Nuevo mapa en BD",Width=390,Height=285,WindowStartupLocation=System.Windows.WindowStartupLocation.CenterOwner,Owner=System.Windows.Application.Current.MainWindow};
        var panel=new System.Windows.Controls.StackPanel{Margin=new System.Windows.Thickness(16)};dialog.Content=panel;
        System.Windows.Controls.TextBox Field(string label,string value){panel.Children.Add(new System.Windows.Controls.TextBlock{Text=label});var box=new System.Windows.Controls.TextBox{Text=value,Margin=new System.Windows.Thickness(0,3,0,8)};panel.Children.Add(box);return box;}
        var id=Field("Map ID libre propuesto",proposed.ToString());var x=Field("Coordenada X",CurrentMap.WorldX.ToString());var y=Field("Coordenada Y",CurrentMap.WorldY.ToString());
        var ok=new System.Windows.Controls.Button{Content="Revisar destino",IsDefault=true};panel.Children.Add(ok);ok.Click+=(_,_)=>{if(int.TryParse(id.Text,out var n)&&n>0&&int.TryParse(x.Text,out _)&&int.TryParse(y.Text,out _))dialog.DialogResult=true;};
        if(dialog.ShowDialog()!=true)return false;
        if(!ReferenceEquals(ActiveDocument,document))return false;
        var target=int.Parse(id.Text);var wx=int.Parse(x.Text);var wy=int.Parse(y.Text);
        using var check=new MySqlConnector.MySqlCommand("SELECT COUNT(*) FROM `"+db.Table+"` WHERE id=@id OR (X=@x AND Y=@y)",conn);check.Parameters.AddWithValue("@id",target);check.Parameters.AddWithValue("@x",wx);check.Parameters.AddWithValue("@y",wy);
        if(Convert.ToInt32(await check.ExecuteScalarAsync())>0){System.Windows.MessageBox.Show("La ID o las coordenadas ya están ocupadas. No se ha guardado nada.");return false;}
        CurrentMap.Id=target;CurrentMap.WorldX=wx;CurrentMap.WorldY=wy;CurrentMap.WorldCoordinatesSet=true;
        scene.Document.DestinationMapId=target;scene.Document.EditorDestinationAllocated=true;scene.Document.Coordinates=[wx,wy];
        RefreshMapInspector();return true;
    }
    public void OpenImportedMap(string path)
    {
        var scene = Scene20Session.Load(path);
        // This extracted map has one landscape plate; keep its source placement fixed.
        if (scene.Document.SourceMapId == 152043521)
            foreach (var background in scene.Document.Pieces.Where(p => p.Asset == "53981" && p.Layer == 0))
                background.Locked = true;
        var map = new MapDocument { Id = scene.Document.DestinationMapId ?? scene.Document.SourceMapId,
            Width = 15, Height = 21, DateMap = "Importado", WorldX = scene.Document.Coordinates.ElementAtOrDefault(0),
            WorldY = scene.Document.Coordinates.ElementAtOrDefault(1), WorldCoordinatesSet = true, Outdoor = scene.Document.Outdoor,
            Cells = Enumerable.Range(0, 595).Select(_ => new CellData()).ToList() };
        var result = Scene20MapRenderer.Render(scene, BuildRenderOptions());
        ApplyRenderResult(map, null, result);
        ActiveDocument!.Scene20 = scene;
        AfterHistoryChange();
        StatusText = "Mapa importado: Selección para mover, Borrador para quitar, Pintar para añadir GFX. Guardar conserva el archivo local.";
        _ = RerenderAsync();
    }
    public void ReportScene20Status(string text)=>StatusText=text;
    public void ShowScene20Piece(Scene20Piece piece, System.Windows.Media.ImageSource image)
    {
        if(piece.Layer<=0){PreviewObject1=image;PreviewObject2=null;HighlightedInspectorLayer=InspectorLayerHighlight.Object1;}
        else{PreviewObject2=image;PreviewObject1=null;HighlightedInspectorLayer=InspectorLayerHighlight.Object2;}
        StatusText=$"Pieza 2.0 {piece.Id} ? capa {(piece.Layer<=0?1:2)} ? arrastra para mover";
    }
    private bool TryScene20History(bool redo)
    {
        if(IsMapCombinedMode || ActiveDocument?.Scene20 is null || _session is null)return false;
        var history=_session.History;
        if(redo?!history.CanRedo:!history.CanUndo)return false;
        var own=redo?history.TopRedoSequence:history.TopUndoSequence;
        var world=IsWorldTab?World:MosaicHost;
        var layout=(redo?world.CanRedoWorld:world.CanUndoWorld)?(redo?world.TopLayoutRedoSequence:world.TopLayoutUndoSequence):long.MinValue;
        var multi=MultiMap.IsActive&&(redo?MultiMap.History.CanRedo:MultiMap.History.CanUndo)?(redo?MultiMap.History.TopRedoSequence:MultiMap.History.TopUndoSequence):long.MinValue;
        if(own<Math.Max(layout,multi))return false;
        if(redo)_session.Redo();else _session.Undo();
        AfterHistoryChange();CellModeOverlayRevision++;SyncSelectionFromSession();_ = RerenderAsync();return true;
    }
    public void MoveScene20Piece(Scene20Piece piece, double x, double y)
    {
        if (piece.Locked) { StatusText = "Fondo bloqueado"; return; }
        if (ActiveDocument?.Scene20 is not { } scene || _session is null) return;
        var before=(piece.X,piece.Y);if(before==(x,y))return;
        var oldCell=piece.SourceCell;var newCell=oldCell;var oldTriggerCell=piece.TriggerCellId;var newTriggerCell=TriggerMarkerResolver.IsSun(piece.EditorGfxId??0)?null:oldTriggerCell;
        var t=piece.Transform;var ax=t[0]*piece.RenderAnchorX+t[2]*piece.RenderAnchorY;var ay=t[1]*piece.RenderAnchorX+t[3]*piece.RenderAnchorY;
        if(scene.Document.NativeCells.Count==0 && _session.HitTester.HitTest((x+ax)*52/53,(y+ay)*26/27) is int target) {
            if(TriggerMarkerResolver.IsSun(piece.EditorGfxId??0))newTriggerCell=target;
            var row=target/29;var off=target%29;var odd=off>=15;var col=Math.Min(13,odd?off-15:off);
            newCell=Math.Clamp((row*2+(odd?1:0))*14+col,0,559);
        }
        var command=new ScenePieceCommand("Mover pieza 2.0",()=>{piece.X=x;piece.Y=y;piece.SourceCell=newCell;piece.TriggerCellId=newTriggerCell;},()=>{piece.X=before.X;piece.Y=before.Y;piece.SourceCell=oldCell;piece.TriggerCellId=oldTriggerCell;});
        command.Execute(CurrentMap!);_session.History.PushExecuted(command);AfterHistoryChange();_ = RerenderAsync();
    }
    public void DeleteScene20Piece(Scene20Piece piece)
    {
        if (piece.Locked) { StatusText = "Fondo bloqueado"; return; }
        if(ActiveDocument?.Scene20 is not {} scene || _session is null)return;
        var index=scene.Document.Pieces.IndexOf(piece);
        var binding=Scene20NativeSlot.ClearLastPiece(scene.Document,piece);
        var command=new ScenePieceCommand("Borrar pieza 2.0",()=>{scene.Document.Pieces.Remove(piece);ApplySceneNativeBinding(scene,binding,true);},()=>{ApplySceneNativeBinding(scene,binding,false);scene.Document.Pieces.Insert(index,piece);});
        command.Execute(CurrentMap!);_session.History.PushExecuted(command);AfterHistoryChange();_ = RerenderAsync();
    }
    public bool AddScene20Brush(int cellId,double x,double y)
    {
        if(ActiveDocument?.Scene20 is not {} scene||_session is null||SelectedGfxId is not int id||_library.Catalog is null)return false;
        RufusMapEditor.Domain.Gfx.GfxResource? resource=null;
        if(PaintLayer==PaintLayer.Ground){if(_library.Catalog.TryGetGround(id,out var ground))resource=ground;}
        else if(_library.Catalog.TryGetObject(id,out var obj))resource=obj;
        if(resource is null||!resource.Extension.Equals(".png",StringComparison.OrdinalIgnoreCase)||resource.Anchor is null){StatusText="Selecciona un GFX PNG con anclaje para anadirlo a este mapa 2.0.";return true;}
        if(!TryBuildBrushPlacement(cellId,out var preview,out _))return false;
        if(!_session.HitTester.TryGetCellCornersInHitSpace(cellId,out var corners))return false;
        var placement=Scene20BrushPlacement.FromPreview(preview,
            (corners.A.X+corners.C.X)/2.0,(corners.B.Y+corners.D.Y)/2.0);
        // Flip/rotate only reorders source pixels; preserve original/HD resolution.
        using var original=new System.Drawing.Bitmap(resource.FilePath);
        using var transformed=GfxPlacementMath.TransformBitmap(original,
            preview.NativeWidth,preview.NativeHeight,preview.AnchorX,preview.AnchorY,
            preview.Flip,preview.Rotation,preview.IsObject,IsoGeometry.SizeBaseCell,out _);
        using var encoded=new MemoryStream();transformed.Save(encoded,System.Drawing.Imaging.ImageFormat.Png);
        var texture=encoded.ToArray();
        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(texture)).ToLowerInvariant();
        var dir=Path.GetDirectoryName(scene.FilePath)!;var target=Path.Combine(dir,"EditorAssets",hash+".png");Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if(!File.Exists(target))File.WriteAllBytes(target,texture);else if(!System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(target)).SequenceEqual(System.Security.Cryptography.SHA256.HashData(texture)))throw new InvalidDataException("Textura compartida modificada.");
        var asset=new Scene20Asset{File=Path.GetRelativePath(dir,target),Sha256=hash,Width=transformed.Width,Height=transformed.Height};
        var row=cellId/29;var off=cellId%29;var odd=off>=15;var col=Math.Min(13,odd?off-15:off);
        var piece=new Scene20Piece{Id="editor_"+Guid.NewGuid().ToString("N"),EditorGfxId=PaintLayer==PaintLayer.Ground?null:id,TriggerCellId=PaintLayer!=PaintLayer.Ground&&TriggerMarkerResolver.IsSun(id)?cellId:null,Asset="editor_png_"+hash,Layer=PaintLayer==PaintLayer.Object2?2:0,SourceCell=Math.Clamp((row*2+(odd?1:0))*14+col,0,559),Order=scene.Document.Pieces.Count==0?0:scene.Document.Pieces.Max(p=>p.Order)+1,
            X=placement.X,Y=placement.Y,Width=placement.Width,Height=placement.Height,
            RenderAnchorX=placement.AnchorX,RenderAnchorY=placement.AnchorY};
        var key=piece.Asset;var known=scene.Document.Assets.ContainsKey(key);
        var binding=Scene20NativeSlot.Prepare(scene.Document,cellId,piece.Layer<=0?1:2);
        piece.NativeCell=binding?.Cell;piece.NativeGfxId=binding?.GfxId;
        var command=new ScenePieceCommand("Anadir GFX 2.0",()=>{ApplySceneNativeBinding(scene,binding,true);scene.Document.Assets.TryAdd(key,asset);scene.Document.Pieces.Add(piece);},()=>{scene.Document.Pieces.Remove(piece);if(!known)scene.Document.Assets.Remove(key);ApplySceneNativeBinding(scene,binding,false);});
        command.Execute(CurrentMap!);_session.History.PushExecuted(command);AfterHistoryChange();_ = RerenderAsync();return true;
    }
    private void ApplySceneNativeBinding(Scene20Session scene,Scene20NativeSlot? binding,bool apply)
    {
        if(binding is null)return;
        if(apply)binding.Apply(scene.Document);else binding.Undo(scene.Document);
        var value=(apply?binding.After:binding.Before).GetProperty("object"+binding.Layer).GetInt32();
        if(binding.Layer==1)CurrentMap!.Cells[binding.Cell].Object1GfxId=value;
        else CurrentMap!.Cells[binding.Cell].Object2GfxId=value;
    }
    private sealed class ScenePieceCommand(string name,Action apply,Action undo):IEditCommand
    {public string Name=>name;public void Execute(MapDocument map)=>apply();public void Undo(MapDocument map)=>undo();}
    private async Task PrepareScene20SaveAsync()
    {
        var document=ActiveDocument!;var map=document.Map;var scene=document.Scene20!;
        if(scene.Document.DestinationMapId!=map.Id)throw new InvalidOperationException("La ID de escena y mapa no coincide. Usa Publicar en BD para asignar una ID nueva.");
        scene.Save();
        var output=Path.Combine(Path.GetDirectoryName(scene.FilePath)!,"EditorBuild",map.Id.ToString());
        await RunScene20ToolAsync("compile_scene20_stream.py",scene.FilePath,"--output",output,"--asset-url",$"clips/map20/{map.Id}/assets.swf");
        if(!ReferenceEquals(ActiveDocument,document))throw new InvalidOperationException("Se ha cambiado de mapa durante el guardado. Vuelve a guardar el documento original.");
        var cells=MapDataCodec.DecodeMap(File.ReadAllText(Path.Combine(output,"MapData-candidato.txt")));
        if(cells.Length!=map.Cells.Count)throw new InvalidDataException("No coincide la cuadricula de la escena.");
        for(var i=0;i<cells.Length;i++) {map.Cells[i].Object1GfxId=cells[i].Object1GfxId;map.Cells[i].Object2GfxId=cells[i].Object2GfxId;}
    }

    private string Scene20PublishedMarker(int id)=>Path.Combine(_library.RootPath!,"Dofus20","EditorPublished",id+".json");
    private async Task<bool> AllocateScene20DestinationAsync(RufusMapEditor.LegacyCompatibility.Database.DatabaseSettings db,string password)
    {
        var document=ActiveDocument;var scene=document?.Scene20;
        if(scene is null || scene.Document.NativeCells?.Count==595 || File.Exists(Scene20PublishedMarker(CurrentMap!.Id)))return false;
        await using var conn=new MySqlConnector.MySqlConnection(db.BuildConnectionString(password));await conn.OpenAsync();
        // Identifier comes from verified settings, never concatenate unchecked input.
        if(!System.Text.RegularExpressions.Regex.IsMatch(db.Table,@"^\w+$"))throw new InvalidDataException("Nombre de tabla no valido.");
        if(scene.Document.EditorDestinationAllocated) {
            using var exists=new MySqlConnector.MySqlCommand("SELECT 1 FROM `"+db.Table+"` WHERE id=@id LIMIT 1",conn);exists.Parameters.AddWithValue("@id",document!.MapId);
            var occupiedInDb=await exists.ExecuteScalarAsync();
            if(!ReferenceEquals(ActiveDocument,document))throw new InvalidOperationException("Se ha cambiado de mapa durante la comprobacion de ID.");
            if(occupiedInDb is null)return true;
        }
        using var cmd=new MySqlConnector.MySqlCommand("SELECT COALESCE(MAX(id),0) FROM `"+db.Table+"`",conn);
        var candidate=checked(Convert.ToInt32(await cmd.ExecuteScalarAsync())+1);
        var occupied=MapIds.ToHashSet();while(occupied.Contains(candidate)||File.Exists(Path.Combine(_library.RootPath!,"Dofus20",candidate+".scene20.json")))candidate=checked(candidate+1);
        if(!ReferenceEquals(ActiveDocument,document))throw new InvalidOperationException("Se ha cambiado de mapa durante la comprobacion de ID. No se ha creado ninguna fila.");
        var path=Path.Combine(Path.GetDirectoryName(scene.FilePath)!,candidate+".scene20.json");
        CurrentMap!.Id=candidate;scene.Document.DestinationMapId=candidate;scene.Document.EditorDestinationAllocated=true;
        ActiveDocument!.Scene20=new RufusMapEditor.LegacyCompatibility.Scene20.Scene20Session(scene.Document,path);
        ActiveDocument.Scene20.Save();SelectedMapId=candidate;
        RefreshMapInspector();ActiveDocument.NotifyDirtyChanged();
        return true;
    }

    private static async Task<string> RunScene20ToolAsync(string tool,params string[] args)
    {
        var start=new ProcessStartInfo(RufusMapEditor.App.Services.MapPublisherPython.Executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        RufusMapEditor.App.Services.MapPublisherPython.AddScriptBootstrap(start);
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"tools","MapClientPublish",tool));foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new InvalidOperationException("No se pudo iniciar la exportacion 2.0.");
        var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();var text=await output;var errors=await error;
        if(process.ExitCode!=0)throw new InvalidOperationException(text+errors);return text;
    }
}

