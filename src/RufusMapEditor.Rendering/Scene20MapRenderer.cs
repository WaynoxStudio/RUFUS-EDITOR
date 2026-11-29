using System.Drawing;
using System.Drawing.Imaging;
using RufusMapEditor.LegacyCompatibility.Scene20;
using RufusMapEditor.Domain.Maps;

namespace RufusMapEditor.Rendering;

/// <summary>Resolve map-local slots from scene placements, including world/import previews.</summary>
public static class Scene20MapRenderer
{
    public static MapRenderResult Render(string path, MapRenderOptions options)
    {
        return Render(Scene20Session.Load(path), options);
    }
    public static MapRenderResult Render(Scene20Session session, MapRenderOptions options)
    {
        var d = session.Document;
        var scale = options.SizeCell / (double)IsoGeometry.SizeBaseCell;
        var sx = 52.0 / 53 * scale; var sy = 26.0 / 27 * scale;
        var width = Math.Max(1, (int)Math.Round(d.Width * sx));
        var height = Math.Max(1, (int)Math.Round(d.Height * sy));
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var images = new Dictionary<string, Image>(); var count = 0;
        try
        {
            using var g = Graphics.FromImage(bitmap);
            g.Clear(options.DrawBackground ? Color.FromArgb(unchecked((int)(0xff000000 | d.Background))) : Color.Black);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            foreach (var p in d.Pieces.OrderBy(p => p.Layer).ThenBy(p => p.NativeCell ?? p.SourceCell).ThenBy(p => p.Order))
            {
                if (p.Layer <= 0 && !options.DrawObjectLayer1 || p.Layer > 0 && !options.DrawObjectLayer2) continue;
                if (!images.TryGetValue(p.Asset, out var image)) images[p.Asset] = image = Image.FromFile(session.ResolveAsset(d.Assets[p.Asset]));
                var t=p.Transform;
                PointF At(double x,double y) => new((float)((p.X+t[0]*x+t[2]*y)*sx),(float)((p.Y+t[1]*x+t[3]*y)*sy));
                using var attributes=new ImageAttributes();
                attributes.SetColorMatrix(new ColorMatrix(new[]{new[]{(float)p.Tint[0],0f,0f,0f,0f},new[]{0f,(float)p.Tint[1],0f,0f,0f},new[]{0f,0f,(float)p.Tint[2],0f,0f},new[]{0f,0f,0f,(float)p.Tint[3],0f},new[]{0f,0f,0f,0f,1f}}));
                g.DrawImage(image, [At(0,0),At(p.Width,0),At(0,p.Height)],new RectangleF(0,0,image.Width,image.Height),GraphicsUnit.Pixel,attributes); count++;
            }
            return new MapRenderResult { Image = bitmap, MissingGfx = [], MissingAnchors = [], Warnings = [],
                Metrics = new MapRenderMetrics { UniqueImagesLoaded = images.Count, DrawOperations = count,
                    FullCanvasWidth = width, FullCanvasHeight = height, ExportWidth = width, ExportHeight = height } };
        }
        catch { bitmap.Dispose(); throw; }
        finally { foreach (var image in images.Values) image.Dispose(); }
    }
}
