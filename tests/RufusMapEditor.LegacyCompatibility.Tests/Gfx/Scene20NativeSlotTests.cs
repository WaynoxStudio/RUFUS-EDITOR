using System.Text.Json;
using RufusMapEditor.LegacyCompatibility.Scene20;
namespace RufusMapEditor.LegacyCompatibility.Tests.Gfx;

public sealed class Scene20NativeSlotTests
{
    private static Scene20Document Map() => new() { NativeCells = Enumerable.Range(0,595)
        .Select(_ => JsonSerializer.SerializeToElement(new { object1=0, object2=0, movement=0, los=false, level=7, slope=1 })).ToList() };
    [Fact]
    public void Paint_on_blocked_cell_and_undo_preserve_collision_and_existing_graphic()
    {
        var doc=Map();var original=doc.NativeCells[340].GetRawText();
        var first=Scene20NativeSlot.Prepare(doc,340,1)!;first.Apply(doc);
        var second=Scene20NativeSlot.Prepare(doc,340,1)!;
        Assert.Equal(first.GfxId,second.GfxId);second.Apply(doc);second.Undo(doc);
        Assert.Equal(first.GfxId,doc.NativeCells[340].GetProperty("object1").GetInt32());
        Assert.Equal(0,doc.NativeCells[340].GetProperty("movement").GetInt32());
        first.Undo(doc);Assert.Equal(original,doc.NativeCells[340].GetRawText());
    }
    [Fact]
    public void Binding_avoids_a_graphic_id_already_used_by_another_cell()
    {
        var doc=Map();doc.NativeCells[0]=JsonSerializer.SerializeToElement(new {object1=341,object2=0,movement=4,los=true});
        var binding=Scene20NativeSlot.Prepare(doc,340,1)!;
        Assert.NotEqual(341,binding.GfxId);Assert.InRange(binding.GfxId,1,16383);
    }
    [Fact]
    public void Delete_last_piece_clears_binding_but_shared_group_remains_until_last_piece()
    {
        var doc=Map();var binding=Scene20NativeSlot.Prepare(doc,340,2)!;binding.Apply(doc);
        var first=new Scene20Piece { NativeCell=340,NativeGfxId=binding.GfxId,Layer=2 };
        var second=new Scene20Piece { NativeCell=340,NativeGfxId=binding.GfxId,Layer=2 };
        doc.Pieces.AddRange([first,second]);Assert.Null(Scene20NativeSlot.ClearLastPiece(doc,first));
        doc.Pieces.Remove(first);var clear=Scene20NativeSlot.ClearLastPiece(doc,second)!;clear.Apply(doc);
        Assert.Equal(0,doc.NativeCells[340].GetProperty("object2").GetInt32());clear.Undo(doc);
        Assert.Equal(binding.GfxId,doc.NativeCells[340].GetProperty("object2").GetInt32());
    }
}
