using System.Text.Json;
using RufusMapEditor.LegacyCompatibility.Wearables;

if(args.Length==2&&args[0]=="--core")
{
    var result=WearableCoreLiteralCatalog.Read(File.ReadAllBytes(args[1]),new HashSet<string>{"rufusNuevosItems","rufusPokemonNames","rufusDofusNames"});
    Console.WriteLine(JsonSerializer.Serialize(new{items=result.Items.Count,names=result.Names.Count,byDictionary=result.Items.GroupBy(r=>r.DictionaryName).ToDictionary(g=>g.Key,g=>g.Count()),byType=result.Items.GroupBy(r=>r.TypeId).ToDictionary(g=>g.Key,g=>g.Count()),examples=result.Items.Where(r=>r.ItemId is 33175 or 30551 or 23113),plainExamples=result.Names.Take(3)},new JsonSerializerOptions{WriteIndented=true}));return 0;
}
if (args.Length != 2) { Console.Error.WriteLine("WearableNames <clips> <library>; lectura únicamente, sin caché ni Player."); return 2; }
var catalog = WearableAssetCatalog.Scan(args[0]);
var named = WearableNameCatalog.Enrich(catalog,args[0],args[1]);
Console.WriteLine(JsonSerializer.Serialize(new {
    total=named.Assets.Count, named=named.Assets.Count(a=>a.NameSources.Count>0), fallback=named.Assets.Count(a=>a.NameSources.Count==0),
    byType=named.Assets.GroupBy(a=>a.Identity.ExportName.Split('_')[0]).ToDictionary(g=>g.Key,g=>new{total=g.Count(),named=g.Count(a=>a.NameSources.Count>0)}),
    examples=named.Assets.Where(a=>new[]{"16_1","17_1","18_1","16_16271","16_23113","134_4192"}.Contains(a.Identity.ExportName)).Select(a=>new{a.Identity,a.DisplayName,a.ItemIds,sources=a.NameSources.Select(n=>new{n.ItemId,n.SourceSha256})}),
    issueCount=named.Issues.Count, issues=named.Issues.Take(3), namingIssues=named.Issues.Where(s=>s.StartsWith("Nombres",StringComparison.Ordinal)), sourceWrites=false, playerStarted=false
},new JsonSerializerOptions{WriteIndented=true}));
return 0;
