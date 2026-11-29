using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Rendering;
namespace RufusMapEditor.LegacyCompatibility.Tests.World;
public class TriggerArrivalTests
{
    private static MapDocument Map() => new() {Width=15,Height=21,Cells=Enumerable.Range(0,595).Select(_=>new CellData()).ToList()};
    [Theory]
    [InlineData(TriggerDirection.Up,0,-26)]
    [InlineData(TriggerDirection.Down,0,26)]
    [InlineData(TriggerDirection.Left,-52,0)]
    [InlineData(TriggerDirection.Right,52,0)]
    public void ArrivalIsExactlyOneCellInsideAndNeverTheSun(TriggerDirection direction,int dx,int dy)
    {
        var m=Map();var corners=IsoGeometry.BuildCellCorners(15,21);var origin=IsoGeometry.GetCellCenter(corners[300]);
        var arrival=TriggerArrivalPlanner.InwardCell(m,300,direction);var c=IsoGeometry.GetCellCenter(corners[arrival]);
        Assert.NotEqual(300,arrival);Assert.Equal(dx,c.X-origin.X);Assert.Equal(dy,c.Y-origin.Y);
        m.Cells[arrival].Movement=MovementType.Unwalkable;Assert.Throws<InvalidOperationException>(()=>TriggerArrivalPlanner.InwardCell(m,300,direction));
    }
    [Fact] public void EdgeNeverWrapsToAnotherRow() => Assert.Throws<InvalidOperationException>(()=>TriggerArrivalPlanner.InwardCell(Map(),0,TriggerDirection.Left));
}
