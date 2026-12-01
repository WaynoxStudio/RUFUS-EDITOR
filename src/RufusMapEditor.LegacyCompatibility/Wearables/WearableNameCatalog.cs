using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RufusMapEditor.LegacyCompatibility.LangMaps;
using RufusMapEditor.LegacyCompatibility.VisualLibrary;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableNameSource(string Name, int? ItemId, string SourcePath, string SourceSha256, string Association);
public sealed record WearableNameBinding(string ExportName, string Name, int? ItemId, string SourcePath, string SourceSha256, string Association, string? BankRelativePath = null, string? BankSha256 = null);

/// <summary>Read-only naming. No names are assigned by untyped icon ID coincidence.</summary>
public static class WearableNameCatalog
{
    // Audited native Accessory constructor/getters from the installed loader. A changed contract fails closed.
    public const string AccessoryContractSha256 = "0a72c774673fe0ce3cabed9d237d530812bb28225a54d889d1b232d30f2c803b";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    public static string FallbackName(string exportName)
    {
        string[] parts = exportName.Split('_');
        string family = parts[0] switch { "16" or "134" => "Sombrero", "17" => "Capa", "18" or "131" => "Mascota", _ => "Apariencia" };
        return family + " " + (parts.Length == 2 ? parts[1] : exportName);
    }

    public static WearableCatalogSnapshot Enrich(WearableCatalogSnapshot catalog, IEnumerable<WearableNameBinding> bindings)
    {
        var rows = bindings.Where(b => !string.IsNullOrWhiteSpace(b.Name) && WearableAnchorProfile.IsHash(b.SourceSha256) && !string.IsNullOrWhiteSpace(b.Association)).ToLookup(b => b.ExportName, StringComparer.Ordinal);
        var assets = catalog.Assets.Select(asset =>
        {
            var matched = rows[asset.Identity.ExportName].Where(b => (b.BankRelativePath is null || b.BankRelativePath == asset.Identity.BankRelativePath)
                && (b.BankSha256 is null || string.Equals(b.BankSha256, asset.Identity.BankSha256, StringComparison.OrdinalIgnoreCase))).ToArray();
            var names = matched.Select(b => b.Name.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            return asset with
            {
                DisplayName = names.Length == 0 ? FallbackName(asset.Identity.ExportName) : names[0] + (names.Length > 1 ? " (+" + (names.Length - 1) + ")" : ""),
                Aliases = names,
                ItemIds = matched.Where(b => b.ItemId is > 0).Select(b => b.ItemId!.Value).Distinct().Order().ToArray(),
                NameSources = matched.Select(b => new WearableNameSource(b.Name, b.ItemId, b.SourcePath, b.SourceSha256, b.Association)).Distinct().ToArray(),
            };
        }).ToArray();
        return catalog with { Assets = assets };
    }

    public static WearableCatalogSnapshot Enrich(WearableCatalogSnapshot catalog, string clipsRoot, string libraryRoot, CancellationToken cancellationToken = default)
        => Enrich(catalog, clipsRoot, libraryRoot, [], cancellationToken);

    /// <summary>Explicit effective aliases take precedence over raw catalog defaults by item ID.</summary>
    public static WearableCatalogSnapshot Enrich(WearableCatalogSnapshot catalog, string clipsRoot, string libraryRoot, IReadOnlyList<WearableNameBinding> effectiveAliases, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = libraryRoot; // Reserved for explicit library metadata; never enumerate unrelated JSON or guess by filename.
        var issues = catalog.Issues.ToList(); var bindings = new List<WearableNameBinding>(effectiveAliases);
        try
        {
            string loaderPath = Path.Combine(Directory.GetParent(Path.GetFullPath(clipsRoot))!.FullName, "loader.swf");
            ValidateLocalFile(loaderPath);
            var loader = SwfContainer.Read(File.ReadAllBytes(loaderPath));
            bool contract = loader.Tags.Any(t => t.Code == 59 && WearableSwfDocument.Hash(t.Data) == AccessoryContractSha256);
            if (!contract) throw new InvalidDataException("El contrato Accessory del cargador cambió: no se inferirán asociaciones de equipamiento.");
            var source = ReadCurrentItems(clipsRoot, cancellationToken);
            var items = ReadAllItemActions(source.Bytes);
            string sourceSha = WearableSwfDocument.Hash(source.Bytes);
            var runtimeSources=new Dictionary<int,WearableNameSource>();
            var fileBackedPets=new HashSet<int>();
            items=ApplyAuditedCoreLiterals(items,clipsRoot,runtimeSources,fileBackedPets,issues,cancellationToken,out var coreMetadata);
            bindings.AddRange(WearableKnownAliases.Resolve(catalog, items.Items, clipsRoot, source.Path, sourceSha, issues,coreMetadata.ActionPayloadSha256));
            var overridden = bindings.Where(b => b.ItemId.HasValue).Select(b => b.ItemId!.Value).ToHashSet();
            overridden.UnionWith(WearableKnownAliases.ItemIds);
            overridden.UnionWith(fileBackedPets);
            cancellationToken.ThrowIfCancellationRequested();
            foreach(var binding in NativeDefaultBindings(items.Items.Values,overridden,source.Path,sourceSha))
                bindings.Add(binding.ItemId is int id&&runtimeSources.TryGetValue(id,out var provenance)
                    ? binding with {SourcePath=provenance.SourcePath,SourceSha256=provenance.SourceSha256,Association=binding.Association+"; "+provenance.Association}
                    : binding);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or HttpRequestException or System.Xml.XmlException)
        { issues.Add("Nombres de apariencias: " + ex.Message); }
        return Enrich(catalog with { Issues = issues }, bindings);
    }

    private static ItemsEsSnapshot ApplyAuditedCoreLiterals(ItemsEsSnapshot published,string clipsRoot,Dictionary<int,WearableNameSource> sources,ISet<int> fileBackedPets,List<string> issues,CancellationToken token,out WearableCoreLiteralSnapshot literals)
    {
        string path=Path.Combine(Directory.GetParent(Path.GetFullPath(clipsRoot))!.FullName,"modules","core.swf");
        ValidateLocalFile(path);byte[] bytes=File.ReadAllBytes(path);
        literals=WearableCoreLiteralCatalog.Read(bytes,new HashSet<string>(StringComparer.Ordinal){"rufusNuevosItems","rufusPokemonNames","rufusDofusPetNames","rufusEsmeraldaItems","rufusExpansionItems","rufusSplitBatchItems"},token);
        bool priority=literals.ActionPayloadSha256.Contains("dc3870f4104370b187de7b992991834bdab2e84cceb22e227203d7621769e0e3")
            &&literals.ActionPayloadSha256.Contains("93d1125c26ae2e718060cbbe45526bad60d7eb78641c2e8266da3d940683e4a6");
        if(!priority){issues.Add("Nombres del core: hooks Priority/Merge no auditados; sólo se usan los metadatos publicados.");return published;}
        var items=published.Items.ToDictionary(k=>k.Key,k=>k.Value);
        // Audited current chain: Nuevos Priority (7639) is inside Merge (7640), so local n/t/g win even when I.u has a row.
        foreach(var row in literals.Items.Where(r=>r.DictionaryName=="rufusNuevosItems"))
        {
            items[row.ItemId]=new ItemsEsRawItem{ItemId=row.ItemId,Nombre=row.Name,TypeId=row.TypeId,GfxId=row.GfxId,Level=items.GetValueOrDefault(row.ItemId)?.Level??0};
            sources[row.ItemId]=new(row.Name,row.ItemId,path+"#DoAction="+row.TagIndex,row.TagSha256,"audited Nuevos Priority→Merge local literal override; no function executed");
        }
        bool originalFactories=literals.ActionPayloadSha256.Contains("3f0a29d78c37d35fd170d23e89e67e6a768fe240f29b24e36200f1419e33c8a9");
        foreach(var row in literals.Items.Where(r=>originalFactories&&r.DictionaryName=="rufusEsmeraldaItems"))
        {
            if(items.ContainsKey(row.ItemId))continue;
            items[row.ItemId]=new ItemsEsRawItem{ItemId=row.ItemId,Nombre=row.Name,TypeId=row.TypeId,GfxId=row.GfxId,Level=0};
            sources[row.ItemId]=new(row.Name,row.ItemId,path+"#DoAction="+row.TagIndex,row.TagSha256,"audited Esmeralda original-first literal fallback; existing published/priority rows preserved");
        }
        // These factories use separate SWF files intercepted by GAC, not bank exports. Never convert their IDs to a bank offset.
        foreach(var row in literals.Names.Where(r=>originalFactories&&(r.DictionaryName is "rufusPokemonNames" or "rufusDofusPetNames")).GroupBy(r=>(r.DictionaryName,r.ItemId)).Select(g=>g.Last()))
        {
            if(items.TryGetValue(row.ItemId,out var old))
            {
                if(row.DictionaryName=="rufusPokemonNames"&&row.ItemId==30550)
                {
                    items[row.ItemId]=new ItemsEsRawItem{ItemId=old.ItemId,Nombre=row.Name,TypeId=old.TypeId,GfxId=old.GfxId,Level=old.Level};
                    sources[row.ItemId]=new(row.Name,row.ItemId,path+"#DoAction="+row.TagIndex,row.TagSha256,"audited Pokemon30550 original item name replacement; original type/g preserved");
                }
                else if(old.TypeId==131)fileBackedPets.Add(row.ItemId);
            }
        }
        return new ItemsEsSnapshot{Version=published.Version,Items=items,TypeNames=published.TypeNames};
    }

    internal static IEnumerable<WearableNameBinding> NativeDefaultBindings(IEnumerable<ItemsEsRawItem> items,IReadOnlySet<int> excluded,string sourcePath,string sourceSha)
    {
        foreach(var row in items.OrderBy(r=>r.ItemId))
        {
            if(row.TypeId is not(16 or 17 or 18 or 131 or 134)||excluded.Contains(row.ItemId)||row.GfxId<=0)continue;
            yield return new(row.TypeId+"_"+row.GfxId,row.Nombre,row.ItemId,sourcePath,sourceSha,
                "native Accessory.initialize→getItemUnicText; type=_nType when explicit, otherwise item.t; gfxID=item.g; gfx=type+'_'+gfxID; exact same-type default binding (no 16→134 or 18→131 conversion); audited loader DoInitAction SHA "+AccessoryContractSha256);
        }
    }

    internal static ItemsEsSnapshot ReadAllItemActions(byte[] bytes)
    {
        var literal=WearableCoreLiteralCatalog.Read(bytes,new HashSet<string>(StringComparer.Ordinal){"I","I.u","I.us"});
        var items=new Dictionary<int,ItemsEsRawItem>();
        foreach(var mutation in literal.Mutations)
        {
            if(mutation.Kind=="delete"){items.Remove(mutation.ItemId);continue;}
            if(mutation.Kind=="assign"&&mutation.Item is { } item)
            {
                items[item.ItemId]=new ItemsEsRawItem{ItemId=item.ItemId,Nombre=item.Name,TypeId=item.TypeId,GfxId=item.GfxId,Level=0};continue;
            }
            if(!items.TryGetValue(mutation.ItemId,out var old))continue;
            string name=old.Nombre;int type=old.TypeId,gfx=old.GfxId,level=old.Level;
            bool deleted=mutation.Kind=="deleteField";
            switch(mutation.Field)
            {
                case "n":name=deleted?"":mutation.Text??"";break;
                case "t":type=deleted?0:mutation.Number??0;break;
                case "g":gfx=deleted?0:mutation.Number??0;break;
                case "l":level=deleted?0:mutation.Number??0;break;
            }
            items[old.ItemId]=new ItemsEsRawItem{ItemId=old.ItemId,Nombre=name,TypeId=type,GfxId=gfx,Level=level};
        }
        if(items.Count==0)throw new InvalidDataException("No se encontraron metadatos I.u efectivos en el catálogo actual.");
        return new ItemsEsSnapshot{Items=items,TypeNames=new Dictionary<int,string>()};
    }

    private static (byte[] Bytes, string Path) ReadCurrentItems(string clipsRoot, CancellationToken token)
    {
        string client = Directory.GetParent(Path.GetFullPath(clipsRoot))!.FullName;
        string configPath = Path.Combine(client, "config.xml"); ValidateLocalFile(configPath);
        var config = XDocument.Load(configPath);
        var servers = config.Descendants("dataserver").OrderBy(e => (int?)e.Attribute("priority") ?? int.MaxValue);
        var errors = new List<string>();
        foreach (var server in servers)
        {
            token.ThrowIfCancellationRequested(); string? url = (string?)server.Attribute("url"); if (string.IsNullOrWhiteSpace(url)) continue;
            try
            {
                byte[] index; Func<string, byte[]> read; string origin;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                {
                    origin = uri.AbsoluteUri.TrimEnd('/') + "/";
                    read = relative => Download(new Uri(new Uri(origin), relative), token);
                }
                else if ((string?)server.Attribute("type") == "local" && !Path.IsPathRooted(url) && !url.Contains(":", StringComparison.Ordinal))
                {
                    origin = Path.GetFullPath(Path.Combine(client, url));
                    if (!origin.StartsWith(client.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    read = relative => { string path = Path.Combine(origin, relative.Replace('/', Path.DirectorySeparatorChar)); ValidateLocalFile(path); return File.ReadAllBytes(path); };
                }
                else continue;
                index = read("lang/versions_es.txt");
                var matches = Regex.Matches(Encoding.UTF8.GetString(index), @"(?<![A-Za-z0-9_])items\s*,\s*es\s*,\s*(\d+)(?!\d)");
                if (matches.Count != 1 || !int.TryParse(matches[0].Groups[1].Value, out int version) || version <= 0) throw new InvalidDataException("Índice items_es ambiguo.");
                string relative = "lang/swf/items_es_" + version + ".swf"; byte[] bytes = read(relative);
                if (bytes.Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("Catálogo demasiado grande.");
                return (bytes, origin.TrimEnd('/', '\\') + "/" + relative);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or InvalidOperationException) { errors.Add(ex.Message); }
        }
        throw new IOException("No se pudo leer el catálogo vigente desde config.xml. " + string.Join("; ", errors));
    }

    private static byte[] Download(Uri uri, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        CancellationToken readToken = deadline.Token;
        try
        {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri); request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        using var response = Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, readToken).GetAwaiter().GetResult(); response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > WearableSwfDocument.MaxBytes) throw new IOException("Respuesta demasiado grande.");
        using var stream = response.Content.ReadAsStream(readToken); using var output = new MemoryStream(); var buffer = new byte[65536]; int read;
        while ((read = stream.ReadAsync(buffer.AsMemory(),readToken).AsTask().GetAwaiter().GetResult()) > 0) { readToken.ThrowIfCancellationRequested(); if (output.Length + read > WearableSwfDocument.MaxBytes) throw new IOException("Respuesta demasiado grande."); output.Write(buffer, 0, read); }
        return output.ToArray();
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested) { throw new HttpRequestException("Tiempo de lectura del catálogo agotado.",ex); }
    }
    internal static void ValidateLocalFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Fuente local no disponible.", path);
        if (new FileInfo(path).Length > WearableSwfDocument.MaxBytes) throw new InvalidDataException("Fuente demasiado grande.");
        for (FileSystemInfo? entry = new FileInfo(path); entry is not null; entry = entry is FileInfo f ? f.Directory : ((DirectoryInfo)entry).Parent)
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("La fuente contiene un enlace o junction.");
    }
}
