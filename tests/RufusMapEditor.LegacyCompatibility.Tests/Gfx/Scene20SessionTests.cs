using System.Security.Cryptography;
using System.Text.Json;
using RufusMapEditor.LegacyCompatibility.Scene20;

namespace RufusMapEditor.LegacyCompatibility.Tests.Gfx;

public sealed class Scene20SessionTests : IDisposable
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void Environment_choice_survives_save_and_reload(bool? outdoor)
    {
        var session=Session();session.Document.Outdoor=outdoor;session.Save();
        Assert.Equal(outdoor,Scene20Session.Load(session.FilePath).Document.Outdoor);
    }
    [Fact]
    public void Stale_session_preserves_saved_hd_texture_and_current_placement()
    {
        var stale = Session();
        stale.Document.Pieces[0].EditorGfxId = 3842;
        stale.Save();
        var upgraded = Scene20Session.Load(stale.FilePath);
        upgraded.Document.Assets["shared"].Width = 40;
        upgraded.Document.Assets["shared"].Height = 40;
        upgraded.Save();
        stale.Move("a", 41, 67);
        stale.Save();
        var loaded = Scene20Session.Load(stale.FilePath);
        Assert.Equal(40, loaded.Document.Assets["shared"].Width);
        Assert.Equal(40, loaded.Document.Assets["shared"].Height);
        var piece = loaded.Document.Pieces[0];
        Assert.Equal(41, piece.X);
        Assert.Equal(67, piece.Y);
        Assert.Equal(10, piece.Width);
        Assert.Equal(10, piece.Height);
        Assert.Equal(24.3, piece.RenderAnchorX);
        Assert.Equal(-2, piece.RenderAnchorY);
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "rufus-scene20-" + Guid.NewGuid().ToString("N"));
    public Scene20SessionTests() => Directory.CreateDirectory(_root);
    public void Dispose()
    {
        if (Path.GetFullPath(_root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_root, recursive: true);
    }
    private Scene20Session Session()
    {
        var bytes = new byte[] { 1,2,3,4 }; File.WriteAllBytes(Path.Combine(_root,"asset.bin"), bytes);
        var doc = new Scene20Document { SourceMapId = 173277700 };
        doc.Assets["shared"] = new Scene20Asset { File = "asset.bin", Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Width = 10, Height = 10 };
        doc.Pieces.Add(new Scene20Piece { Id="a",Asset="shared",X=12.5,Y=25,Width=10,Height=10,Layer=0,SourceCell=14,RenderAnchorX=24.3,RenderAnchorY=-2 });
        doc.Pieces.Add(new Scene20Piece { Id="b",Asset="shared",X=35,Y=50,Width=10,Height=10,Layer=2,SourceCell=29 });
        doc.SourceCells.Add(JsonSerializer.SerializeToElement(new { id=14,mov=true,nonWalkableDuringRP=false,floor=20,linkedZone=7,originalExtra="preserve" }));
        return new Scene20Session(doc, Path.Combine(_root,"test.scene20.json"));
    }
    [Fact]
    public void Moving_one_shared_piece_preserves_other_piece_cells_and_roundtrips_with_undo()
    {
        var session=Session();session.Save();session.Move("a",19.75,31.25);
        Assert.True(session.HasChanges);Assert.Single(session.Document.Assets);
        Assert.Equal(35,session.Document.Pieces[1].X);Assert.Equal(14,session.Document.Pieces[0].SourceCell);
        session.Undo();Assert.False(session.HasChanges);Assert.Equal(12.5,session.Document.Pieces[0].X);
        session.Redo();Assert.Equal(19.75,session.Document.Pieces[0].X);session.Save();
        var loaded=Scene20Session.Load(session.FilePath);
        Assert.Equal(19.75,loaded.Document.Pieces[0].X);Assert.Equal(31.25,loaded.Document.Pieces[0].Y);
        Assert.Equal(24.3,loaded.Document.Pieces[0].RenderAnchorX);Assert.Equal(-2,loaded.Document.Pieces[0].RenderAnchorY);
        Assert.Equal("preserve",loaded.Document.SourceCells[0].GetProperty("originalExtra").GetString());
        Assert.Equal(7,loaded.Document.SourceCells[0].GetProperty("linkedZone").GetInt32());
        Assert.True(File.Exists(session.FilePath+".bak"));Assert.False(loaded.HasChanges);
    }
    [Fact]
    public void New_edit_after_undo_discards_redo_and_rejects_nonfinite_coordinates()
    {
        var s=Session();s.Move("a",1,2);s.Undo();s.Move("a",3,4);
        Assert.False(s.CanRedo);Assert.Throws<ArgumentOutOfRangeException>(()=>s.Move("a",double.NaN,0));
    }
    [Fact]
    public void Rotated_piece_and_invisible_source_boxes_survive_move_save_reload()
    {
        var s=Session();s.Document.Pieces[0].Transform=[0,1.5,-.75,0];
        s.Document.NonVisualElements.Add(JsonSerializer.SerializeToElement(new{identifier=77,type=1,cell=14}));
        s.Move("a",45,60);s.Save();var loaded=Scene20Session.Load(s.FilePath);
        Assert.Equal(new double[]{0,1.5,-.75,0},loaded.Document.Pieces[0].Transform);
        Assert.Equal(77,loaded.Document.NonVisualElements[0].GetProperty("identifier").GetInt32());
        loaded.Move("a",50,61);loaded.Undo();Assert.Equal(45,loaded.Document.Pieces[0].X);
        loaded.Document.Pieces[0].Transform=[1,0,0,0];Assert.Throws<InvalidDataException>(()=>loaded.Save());
    }
    [Fact]
    public void Shared_library_replacement_preserves_anchor_and_undo_restores_document()
    {
        var s=Session();s.Document.Pieces[0].Transform=[0,1,-1,0];s.Save();
        var old=s.Document.Pieces[0];var x=old.X-old.RenderAnchorY;var y=old.Y+old.RenderAnchorX;
        s.ReplaceAsset("a","second",s.Document.Assets["shared"],20,30,3,4);
        Assert.Equal(x,old.X-old.RenderAnchorY,8);Assert.Equal(y,old.Y+old.RenderAnchorX,8);
        Assert.Equal(14,old.SourceCell);s.Undo();Assert.False(s.HasChanges);Assert.False(s.Document.Assets.ContainsKey("second"));
        s.Redo();s.Save();Assert.Equal("second",Scene20Session.Load(s.FilePath).Document.Pieces[0].Asset);
    }
    [Fact]
    public void Native_animation_replacement_retains_resource_and_restores_playback_on_undo()
    {
        var s=Session();var piece=s.Document.Pieces[0];
        piece.Animation=new Scene20Animation{PlayAnimation=false,MinDelaySeconds=2,MaxDelaySeconds=4};s.Save();
        var bytes=new byte[]{70,87,83,8};File.WriteAllBytes(Path.Combine(_root,"motion.swf"),bytes);
        var asset=new Scene20Asset{File="asset.bin",Sha256=s.Document.Assets["shared"].Sha256,Width=10,Height=10,
            NativeFile="motion.swf",NativeSha256=Convert.ToHexString(SHA256.HashData(bytes)),NativeExport="motion",NativeKind="entity",SourceFps=24,PreviewScale=2,
            DefaultAnimation=new Scene20Animation{PlayAnimation=true,PlayAnimStatic=true,MinDelaySeconds=1,MaxDelaySeconds=3}};
        s.ReplaceAsset("a","motion",asset,5,5,0,0);Assert.True(piece.Animation!.PlayAnimation);
        s.Undo();Assert.False(piece.Animation!.PlayAnimation);Assert.False(s.HasChanges);
        s.Redo();s.Save();var loaded=Scene20Session.Load(s.FilePath);Assert.Equal(24,loaded.Document.Assets["motion"].SourceFps);
        Assert.True(loaded.Document.Pieces[0].Animation!.PlayAnimation);
        File.WriteAllText(Path.Combine(_root,"motion.swf"),"tampered");Assert.Throws<InvalidDataException>(()=>Scene20Session.Load(s.FilePath));
    }
    [Fact]
    public void Asset_paths_cannot_escape_project_and_tampered_assets_fail_load()
    {
        var s=Session();Assert.Throws<InvalidDataException>(()=>s.ResolveAsset(new Scene20Asset{File="../outside.png"}));
        s.Save();File.WriteAllText(Path.Combine(_root,"asset.bin"),"changed");
        Assert.Throws<InvalidDataException>(()=>Scene20Session.Load(s.FilePath));
    }
}
