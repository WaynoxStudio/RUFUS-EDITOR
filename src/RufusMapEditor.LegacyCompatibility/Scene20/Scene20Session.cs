using System.Security.Cryptography;
using System.Text.Json;

namespace RufusMapEditor.LegacyCompatibility.Scene20;

public sealed class Scene20Session
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly Stack<(Action Undo, Action Redo)> _undo = new();
    private readonly Stack<(Action Undo, Action Redo)> _redo = new();
    private string _saved;
    public Scene20Document Document { get; }
    public string FilePath { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool HasChanges => Serialize() != _saved;

    public Scene20Session(Scene20Document document, string filePath)
    {
        Document = document; FilePath = Path.GetFullPath(filePath);
        Validate(document); _saved = Serialize();
    }

    public static Scene20Session Load(string path)
    {
        var document = JsonSerializer.Deserialize<Scene20Document>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("Escena 2.0 vacía.");
        var session = new Scene20Session(document, path);
        foreach (var asset in document.Assets.Values)
        {
            var file = session.ResolveAsset(asset);
            if (!File.Exists(file) || !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Textura ausente o modificada: {asset.File}");
            if (!string.IsNullOrEmpty(asset.NativeFile))
            {
                var native = session.ResolveAsset(new Scene20Asset{File=asset.NativeFile});
                if(!File.Exists(native)||!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(native))).Equals(asset.NativeSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Animación ausente o modificada: "+asset.NativeFile);
            }
        }
        return session;
    }

    public string ResolveAsset(Scene20Asset asset)
    {
        var root = Path.GetDirectoryName(FilePath)! + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, asset.File));
        if (Path.IsPathRooted(asset.File) || !file.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La textura debe estar dentro del proyecto de escena.");
        return file;
    }

    public void Move(string id, double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        var piece = Document.Pieces.Single(p => p.Id == id);
        if (piece.X == x && piece.Y == y) return;
        var oldX=piece.X;var oldY=piece.Y;
        _undo.Push((() => { piece.X=oldX;piece.Y=oldY; }, () => { piece.X=x;piece.Y=y; }));
        _redo.Clear();piece.X=x;piece.Y=y;
    }

    public void Undo()
    {
        if (!_undo.TryPop(out var edit)) return;
        edit.Undo();_redo.Push(edit);
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var edit)) return;
        edit.Redo();_undo.Push(edit);
    }

    public void ReplaceAsset(string id,string key,Scene20Asset asset,double width,double height,double ax,double ay)
    {
        var piece=Document.Pieces.Single(p=>p.Id==id);if(piece.Asset==key)return;
        if(!double.IsFinite(width)||!double.IsFinite(height)||width<=0||height<=0||!double.IsFinite(ax)||!double.IsFinite(ay))
            throw new InvalidDataException("Dimensiones incorrectas de la imagen.");
        var old=(piece.Asset,piece.X,piece.Y,piece.Width,piece.Height,piece.RenderAnchorX,piece.RenderAnchorY);
        var oldAnimation=piece.Animation;
        var known=Document.Assets.ContainsKey(key);var t=piece.Transform;
        var dx=old.RenderAnchorX-ax;var dy=old.RenderAnchorY-ay;
        void Apply(){Document.Assets.TryAdd(key,asset);piece.Asset=key;piece.X=old.X+t[0]*dx+t[2]*dy;piece.Y=old.Y+t[1]*dx+t[3]*dy;
            piece.Width=width;piece.Height=height;piece.RenderAnchorX=ax;piece.RenderAnchorY=ay;piece.Animation=asset.DefaultAnimation;}
        void Restore(){piece.Asset=old.Asset;piece.X=old.X;piece.Y=old.Y;piece.Width=old.Width;piece.Height=old.Height;
            piece.RenderAnchorX=old.RenderAnchorX;piece.RenderAnchorY=old.RenderAnchorY;piece.Animation=oldAnimation;if(!known)Document.Assets.Remove(key);}
        Apply();_undo.Push((Restore,Apply));_redo.Clear();
    }

    public void Save()
    {
        // A session opened before an HD upgrade must preserve the upgraded texture.
        // Piece placement remains owned by the current editing session.
        if (File.Exists(FilePath))
        {
            var saved = JsonSerializer.Deserialize<Scene20Document>(File.ReadAllText(FilePath), Options)
                ?? throw new InvalidDataException("Escena guardada vacía.");
            foreach (var piece in Document.Pieces.Where(p => p.EditorGfxId.HasValue))
            {
                var diskPiece = saved.Pieces.FirstOrDefault(p => p.Id == piece.Id);
                if (diskPiece?.Asset != piece.Asset || diskPiece.EditorGfxId != piece.EditorGfxId) continue;
                var current = Document.Assets[piece.Asset];
                var upgraded = saved.Assets[piece.Asset];
                if (upgraded.Width < current.Width || upgraded.Height < current.Height ||
                    (upgraded.Width == current.Width && upgraded.Height == current.Height)) continue;
                var file = ResolveAsset(upgraded);
                if (!File.Exists(file) ||
                    !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).Equals(upgraded.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Falta la textura HD guardada: " + upgraded.File);
                Document.Assets[piece.Asset] = upgraded;
            }
        }
        Validate(Document); var text = Serialize();
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, text);
        if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", overwrite: true);
        File.Move(temporary, FilePath, overwrite: true); _saved = text;
    }

    private string Serialize() => JsonSerializer.Serialize(Document, Options);
    private static void Validate(Scene20Document document)
    {
        if (document.Format != "rufus.scene20" || document.Version != 1) throw new InvalidDataException("Formato de escena no compatible.");
        if (!double.IsFinite(document.Width) || !double.IsFinite(document.Height) || document.Width <= 0 || document.Height <= 0)
            throw new InvalidDataException("Dimensiones de escena incorrectas.");
        if (document.Pieces.Select(p => p.Id).Distinct().Count() != document.Pieces.Count)
            throw new InvalidDataException("Identificadores de pieza repetidos.");
        foreach(var asset in document.Assets.Values)
            if(!double.IsFinite(asset.PreviewScale)||asset.PreviewScale<=0||asset.PreviewScale>16)
                throw new InvalidDataException("Escala de vista previa incorrecta.");
        foreach (var piece in document.Pieces)
        {
            if(piece.Tint.Length!=4||piece.Tint.Any(v=>!double.IsFinite(v)||v<0||v>8))throw new InvalidDataException("Color incorrecto: "+piece.Id);
            if(piece.Animation is { } animation && (!double.IsFinite(animation.MinDelaySeconds)||!double.IsFinite(animation.MaxDelaySeconds)||animation.MinDelaySeconds<0||animation.MaxDelaySeconds<animation.MinDelaySeconds))
                throw new InvalidDataException("Intervalo de animación incorrecto: "+piece.Id);
            if (piece.Transform.Length != 4 || piece.Transform.Any(v => !double.IsFinite(v))
                || Math.Abs(piece.Transform[0] * piece.Transform[3] - piece.Transform[1] * piece.Transform[2]) < 1e-10)
                throw new InvalidDataException($"Transformación incorrecta: {piece.Id}");
            if (string.IsNullOrWhiteSpace(piece.Id) || !document.Assets.ContainsKey(piece.Asset)
                || !double.IsFinite(piece.X) || !double.IsFinite(piece.Y)
                || !double.IsFinite(piece.Width) || !double.IsFinite(piece.Height) || !double.IsFinite(piece.RenderAnchorX) || !double.IsFinite(piece.RenderAnchorY) || piece.Width <= 0 || piece.Height <= 0)
                throw new InvalidDataException($"Pieza incorrecta: {piece.Id}");
        }
    }
}
