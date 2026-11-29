namespace RufusMapEditor.Rendering;

/// <summary>Use the same cell placement for a Scene20 stamp as its editor preview.</summary>
public readonly record struct Scene20BrushPlacement(
    double X, double Y, double Width, double Height, double AnchorX, double AnchorY)
{
    public static Scene20BrushPlacement FromPreview(
        GfxPlacementDescriptor preview, double cellX, double cellY)
    {
        var bounds = preview.HitSpace;
        return new(bounds.X * 53.0 / 52, bounds.Y * 27.0 / 26,
            bounds.Width * 53.0 / 52, bounds.Height * 27.0 / 26,
            (cellX - bounds.X) * 53.0 / 52, (cellY - bounds.Y) * 27.0 / 26);
    }
}
