using RufusMapEditor.Domain.Maps;
using RufusMapEditor.Domain.World;

namespace RufusMapEditor.LegacyCompatibility.World;

/// <summary>
/// Single source of truth: world grid cell → map preview rectangle in world pixel space.
/// </summary>
public static class WorldGeometry
{
    public const int InfoGapPixels = 6;
    private const int SizeBaseCell = 26;

    /// <summary>Reference map size for empty grid slot previews (classic 15×17).</summary>
    public const int DefaultSlotMapWidth = 15;
    public const int DefaultSlotMapHeight = 17;

    public static (int Width, int Height) GetMapPixelSize(MapDocument map) =>
        ExportImageSize(map.Width, map.Height);

    // Cell editing must use the native rectangle used by WorldMapHitTest and
    // grid overlays; fixed browsing slots can have a different map height.
    public static (double X, double Y, int Width, int Height) GetDisplayRect(
        int worldX, int worldY, MapDocument map, bool mosaicMode,
        bool useGridSlot, bool cellEditing) =>
        useGridSlot && !cellEditing
            ? GetSlotRect(worldX, worldY, mosaicMode)
            : GetMapRect(worldX, worldY, map, mosaicMode);

    /// <summary>Fixed client crop projected onto a full scene preview.</summary>
    public static (double X, double Y, double Width, double Height)? GetFixedClientViewport(
        MapDocument map, double imageWidth, double imageHeight, bool playablePreview = false)
    {
        if (map.Width != 15 || map.Height != 21 ||
            !(map.Id is >= 31040 and <= 31236 or >= 31433 and <= 31482) ||
            !double.IsFinite(imageWidth) || !double.IsFinite(imageHeight) ||
            imageWidth <= 0 || imageHeight <= 0)
            return null;
        // Client playable742x540, fixed742x432 anchored below; preview may be stretched.
        var sceneWidth = playablePreview ? 742.0 : map.Id == 31040 ? 780.0 : 795.0;
        var sceneHeight = playablePreview ? 540.0 : map.Id == 31040 ? 546.0 : 567.0;
        return (0, 108 / sceneHeight * imageHeight,
            742 / sceneWidth * imageWidth, 432 / sceneHeight * imageHeight);
    }

    public static bool UsesScene20GridPreview(MapDocument map) =>
        map.Id != 31040 && GetFixedClientViewport(map, 1, 1) is not null;

    /// <summary>Crop Scene20 artwork bleed before fitting it onto the world's cell grid.</summary>
    public static (int Width, int Height)? GetScene20PreviewCrop(MapDocument map, int width, int height)
    {
        if (!UsesScene20GridPreview(map) || width <= 0 || height <= 0) return null;
        // Already a native grid preview: do not crop it a second time.
        if (Math.Abs(width / (double)height - 728.0 / 520) < 1.0 / height) return null;
        return (Math.Clamp((int)Math.Round(width * 742.0 / 795), 1, width),
            Math.Clamp((int)Math.Round(height * 540.0 / 567), 1, height));
    }

    private static (int Width, int Height) ExportImageSize(int mapWidth, int mapHeight)
    {
        var fullW = mapWidth * SizeBaseCell * 2;
        var fullH = mapHeight * SizeBaseCell;
        return (fullW - SizeBaseCell * 2, fullH - SizeBaseCell);
    }

    public static (double X, double Y, int Width, int Height) GetSlotRect(int worldX, int worldY, bool mosaicMode)
    {
        var (pw, ph) = ExportImageSize(DefaultSlotMapWidth, DefaultSlotMapHeight);
        var gap = mosaicMode ? 0 : InfoGapPixels;
        var cellW = pw + gap;
        var cellH = ph + gap;
        return (worldX * cellW, worldY * cellH, pw, ph);
    }

    public static bool IsInGrid(WorldDocument world, int x, int y) =>
        world.HasGrid &&
        x >= world.OriginX && x < world.OriginX + world.GridWidth &&
        y >= world.OriginY && y < world.OriginY + world.GridHeight;

    public static IEnumerable<(int X, int Y)> EnumerateGridCells(WorldDocument world)
    {
        if (!world.HasGrid) yield break;
        for (var y = world.OriginY; y < world.OriginY + world.GridHeight; y++)
        for (var x = world.OriginX; x < world.OriginX + world.GridWidth; x++)
            yield return (x, y);
    }

    public static (int X, int Y)? HitTestUnboundedGridSlot(double x,double y,bool mosaicMode)
    {
        if(!double.IsFinite(x)||!double.IsFinite(y))return null;
        var slot=GetSlotRect(0,0,mosaicMode);var gap=mosaicMode?0:InfoGapPixels;
        var gx=Math.Floor(x/(slot.Width+gap));var gy=Math.Floor(y/(slot.Height+gap));
        if(gx<int.MinValue||gx>int.MaxValue||gy<int.MinValue||gy>int.MaxValue)return null;
        return ((int)gx,(int)gy);
    }

    public static (int WorldX, int WorldY)? HitTestGridSlot(
        double worldPixelX,
        double worldPixelY,
        WorldDocument world,
        bool mosaicMode)
    {
        var slot=HitTestUnboundedGridSlot(worldPixelX,worldPixelY,mosaicMode);
        if(slot is not { } cell || !IsInGrid(world,cell.X,cell.Y))return null;
        var rect=GetSlotRect(cell.X,cell.Y,mosaicMode);
        return worldPixelX<rect.X+rect.Width && worldPixelY<rect.Y+rect.Height ? cell : null;
    }

    public static (double X, double Y, int Width, int Height) GetMapRect(
        int worldX,
        int worldY,
        MapDocument map,
        bool mosaicMode)
    {
        var (pw, ph) = GetMapPixelSize(map);
        var gap = mosaicMode ? 0 : InfoGapPixels;
        var cellW = pw + gap;
        var cellH = ph + gap;
        return (worldX * cellW, worldY * cellH, pw, ph);
    }

    public static (int WorldX, int WorldY)? HitTestWorldCell(
        double worldPixelX,
        double worldPixelY,
        IEnumerable<(int X, int Y, MapDocument Map)> entries,
        bool mosaicMode)
    {
        foreach (var (x, y, map) in entries)
        {
            var (rx, ry, w, h) = GetMapRect(x, y, map, mosaicMode);
            if (worldPixelX >= rx && worldPixelX < rx + w &&
                worldPixelY >= ry && worldPixelY < ry + h)
                return (x, y);
        }

        return null;
    }

    public static (int X, int Y)? FindAdjacentFree(
        int originX,
        int originY,
        IReadOnlySet<(int X, int Y)> occupied)
    {
        foreach (var (dx, dy) in new (int, int)[]
                 {
                     (1, 0), (-1, 0), (0, 1), (0, -1),
                     (1, 1), (1, -1), (-1, 1), (-1, -1),
                 })
        {
            var x = originX + dx;
            var y = originY + dy;
            if (!occupied.Contains((x, y)))
                return (x, y);
        }

        return null;
    }
}
