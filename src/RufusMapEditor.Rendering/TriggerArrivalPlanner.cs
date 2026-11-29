using RufusMapEditor.Domain.Maps;
namespace RufusMapEditor.Rendering;

public enum TriggerDirection { Up, Down, Left, Right }
public static class TriggerArrivalPlanner
{
    public static int InwardCell(MapDocument map, int sun, TriggerDirection inward)
    {
        if (sun < 0 || sun >= map.Cells.Count) throw new InvalidOperationException("Celda de sol fuera del mapa.");
        var corners = IsoGeometry.BuildCellCorners(map.Width, map.Height);
        var origin = IsoGeometry.GetCellCenter(corners[sun]);
        var dx = inward == TriggerDirection.Left ? -52 : inward == TriggerDirection.Right ? 52 : 0;
        var dy = inward == TriggerDirection.Up ? -26 : inward == TriggerDirection.Down ? 26 : 0;
        for (var i = 0; i < corners.Length && i < map.Cells.Count; i++)
        {
            var center = IsoGeometry.GetCellCenter(corners[i]);
            if (Math.Abs(center.X - origin.X - dx) > .1 || Math.Abs(center.Y - origin.Y - dy) > .1) continue;
            if (!Walkable(map.Cells[i])) throw new InvalidOperationException("La llegada automática está bloqueada. Elige otro sol o cambia la dirección.");
            return i;
        }
        throw new InvalidOperationException("La llegada quedaría fuera del mapa. Cambia la dirección hacia el interior.");
    }
    public static bool Walkable(CellData c) => c.Active && c.Movement is MovementType.Walkable or MovementType.Path or MovementType.Paddock;
    public static TriggerDirection Opposite(TriggerDirection d) => d switch { TriggerDirection.Up => TriggerDirection.Down, TriggerDirection.Down => TriggerDirection.Up, TriggerDirection.Left => TriggerDirection.Right, _ => TriggerDirection.Left };
}
