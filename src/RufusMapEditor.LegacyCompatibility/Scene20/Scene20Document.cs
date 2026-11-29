using System.Text.Json;

namespace RufusMapEditor.LegacyCompatibility.Scene20;

public sealed class Scene20Document
{
    public string Format { get; set; } = "rufus.scene20";
    public int Version { get; set; } = 1;
    public int SourceMapId { get; set; }
    public int? DestinationMapId { get; set; }
    public bool? Outdoor { get; set; }
    public bool EditorDestinationAllocated { get; set; }
    public int[] Coordinates { get; set; } = [];
    public double Width { get; set; } = 795;
    public double Height { get; set; } = 567;
    public uint Background { get; set; }
    public Dictionary<string, Scene20Asset> Assets { get; set; } = [];
    public List<Scene20Piece> Pieces { get; set; } = [];
    // Preserve source flags, heights and movement metadata without reinterpreting them.
    public List<JsonElement> SourceCells { get; set; } = [];
    public List<JsonElement> NativeCells { get; set; } = [];
    public List<JsonElement> NonVisualElements { get; set; } = [];
}

public sealed class Scene20Asset
{
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string NativeFile { get; set; } = "";
    public string NativeSha256 { get; set; } = "";
    public string NativeExport { get; set; } = "";
    public double PreviewScale { get; set; } = 1;
    public double SourceFps { get; set; } = 25;
    public double StartDurationMs { get; set; }
    public bool HasStart { get; set; }
    public string NativeKind { get; set; } = "";
    public Scene20Animation? DefaultAnimation { get; set; }
}

public sealed class Scene20Animation
{
    public bool PlayAnimation { get; set; }
    public bool PlayAnimStatic { get; set; }
    public double MinDelaySeconds { get; set; }
    public double MaxDelaySeconds { get; set; }
}

public sealed class Scene20Piece
{
    public bool Locked { get; set; }
    public string Id { get; set; } = "";
    public string Asset { get; set; } = "";
    public int? EditorGfxId { get; set; }
    public int? TriggerCellId { get; set; }
    public int Layer { get; set; }
    public int SourceCell { get; set; }
    public int? NativeCell { get; set; }
    public int? NativeGfxId { get; set; }
    public int Order { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double RenderAnchorX { get; set; }
    public double RenderAnchorY { get; set; }
    public double[] Transform { get; set; } = [1, 0, 0, 1];
    public double[] Tint { get; set; } = [1,1,1,1];
    public Scene20Animation? Animation { get; set; }
}
