using System.IO;
using System.Security.Cryptography;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.App.Services;
public static class TriggerMarkerResolver
{
    public static bool IsSun(int id)=>id is 1029 or 1030 or 4829;
    public static int[] Find(MapDocument map,Scene20Session? scene,string libraryRoot)
    {
        if(scene is null)return Enumerable.Range(0,map.Cells.Count).Where(i=>IsSun(map.Cells[i].Object1GfxId)||IsSun(map.Cells[i].Object2GfxId)).ToArray();
        // Scene slots are map-local: their numeric IDs must never be treated as global GFX IDs.
        var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folder=Path.Combine(libraryRoot,"Images","objects","Triggers_soles");
        foreach(var id in new[]{1029,1030,4829}) {var file=Path.Combine(folder,id+".png");if(File.Exists(file))hashes.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));}
        var result=new HashSet<int>();var tester=new IsoHitTester(map.Width,map.Height);
        foreach(var p in scene.Document.Pieces)
        {
            if(!IsSun(p.EditorGfxId??0)&&(!scene.Document.Assets.TryGetValue(p.Asset,out var a)||!hashes.Contains(a.Sha256)))continue;
            var t=p.Transform;var x=p.X+t[0]*p.RenderAnchorX+t[2]*p.RenderAnchorY;var y=p.Y+t[1]*p.RenderAnchorX+t[3]*p.RenderAnchorY;
            var cell=p.TriggerCellId??tester.HitTest(x*52/53,y*26/27);
            if(cell is int c&&c>=0&&c<map.Cells.Count)result.Add(c);
        }
        return result.Order().ToArray();
    }
}
