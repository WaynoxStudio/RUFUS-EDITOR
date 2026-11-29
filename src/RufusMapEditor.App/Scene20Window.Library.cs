using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RufusMapEditor.LegacyCompatibility.Scene20;

namespace RufusMapEditor.App;
public sealed partial class Scene20Window
{
    private sealed record LibraryChoice(string Key,string Name,string File,double Width,double Height,double Ax,double Ay,Scene20Asset? Native);
    private void OpenSharedLibrary()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"Library","Dofus20");
        var sceneRoot=_session is null?null:Path.GetDirectoryName(_session.FilePath);
        if(sceneRoot is not null&&File.Exists(Path.Combine(sceneRoot,"catalog.json")))root=sceneRoot;
        var catalog=Path.Combine(root,"catalog.json");
        if(!File.Exists(catalog))throw new FileNotFoundException("No se encuentra el catálogo compartido 2.0.",catalog);
        using var document=JsonDocument.Parse(File.ReadAllText(catalog));var choices=new List<LibraryChoice>();
        foreach(var group in new[]{"assets","sceneAssets"})
        {
            if(!document.RootElement.TryGetProperty(group,out var assets))continue;
            foreach(var property in assets.EnumerateObject())
            {
                var item=property.Value;var file=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(root)!,item.GetProperty("hd").GetString()!));
                if(!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(file))continue;
                var ids=item.GetProperty("sourceGfxIds").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
                double w=0,h=0,ax=0,ay=0;
                if(item.TryGetProperty("clientGeometry",out var geometry)){
                    w=geometry.GetProperty("size")[0].GetDouble();h=geometry.GetProperty("size")[1].GetDouble();
                    ax=geometry.GetProperty("anchor")[0].GetDouble();ay=geometry.GetProperty("anchor")[1].GetDouble();
                } else {
                    w=item.GetProperty("width").GetDouble()*53/86;h=item.GetProperty("height").GetDouble()*27/43;
                    if(item.TryGetProperty("renderAnchor",out var anchor)){ax=anchor[0].GetDouble();ay=anchor[1].GetDouble();}
                }
                Scene20Asset? native=null;
                if(item.TryGetProperty("nativeAsset",out var nativeData))
                    native=JsonSerializer.Deserialize<Scene20Asset>(nativeData.GetRawText(),new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
                choices.Add(new(property.Name,$"GFX {string.Join(",",ids)} · {property.Name[..8]}",file,w,h,ax,ay,native));
            }
        }
        var dialog=new Window{Title="Biblioteca 2.0 — imágenes compartidas",Owner=this,Width=920,Height=650,Background=Background,Foreground=Foreground};
        var panel=new DockPanel{Margin=new Thickness(12)};dialog.Content=panel;
        var search=new TextBox{Margin=new Thickness(0,0,0,10),ToolTip="Busca por ID del GFX. Se muestran hasta 1500 coincidencias."};DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);
        var use=new Button{Content="Usar en la pieza seleccionada",Padding=new Thickness(12,7,12,7),IsEnabled=_selected is not null};
        DockPanel.SetDock(use,Dock.Bottom);panel.Children.Add(use);
        var preview=new Image{Width=410,Stretch=Stretch.Uniform,Margin=new Thickness(10)};DockPanel.SetDock(preview,Dock.Right);panel.Children.Add(preview);
        var list=new ListBox{DisplayMemberPath="Name"};panel.Children.Add(list);
        void Filter()=>list.ItemsSource=choices.Where(c=>c.Name.Contains(search.Text,StringComparison.OrdinalIgnoreCase)).Take(1500).ToArray();
        search.TextChanged+=(_,_)=>Filter();Filter();
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is LibraryChoice c){var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=600;image.UriSource=new Uri(c.File);image.EndInit();preview.Source=image;}};
        use.Click+=(_,_)=>Guard(()=>{
            if(list.SelectedItem is not LibraryChoice choice||_session is null||_selected is null)return;
            var current=Path.GetDirectoryName(_session.FilePath)!;var source=choice.File;
            if(!source.StartsWith(current+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){
                var destination=Path.Combine(current,"Assets",choice.Key+".png");Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if(!File.Exists(destination))File.Copy(source,destination);
                else if(!SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(destination))))
                    throw new InvalidDataException("Ya existe una imagen distinta con ese nombre en el proyecto.");
                source=destination;
            }
            var image=new BitmapImage(new Uri(source));
            var asset=choice.Native is null?new Scene20Asset():JsonSerializer.Deserialize<Scene20Asset>(JsonSerializer.Serialize(choice.Native))!;
            if(!string.IsNullOrEmpty(asset.NativeFile)){
                var vector=Path.GetFullPath(Path.Combine(root,asset.NativeFile));
                if(!vector.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!File.Exists(vector)||!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(vector))).Equals(asset.NativeSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("El recurso animado de la biblioteca está ausente o modificado.");
                if(!vector.StartsWith(current+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){
                    var destination=Path.Combine(current,"Native",asset.NativeSha256+".swf");Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if(!File.Exists(destination))File.Copy(vector,destination);
                    else if(!SHA256.HashData(File.ReadAllBytes(vector)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(destination))))throw new InvalidDataException("Recurso animado distinto en el proyecto.");
                    vector=destination;
                }
                asset.NativeFile=Path.GetRelativePath(current,vector);
            }
            asset.File=Path.GetRelativePath(current,source);asset.Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));asset.Width=image.PixelWidth;asset.Height=image.PixelHeight;
            _session.ReplaceAsset(_selected.Id,choice.Key,asset,choice.Width,choice.Height,choice.Ax,choice.Ay);RefreshPositions();dialog.Close();
        });
        dialog.ShowDialog();
    }
}
