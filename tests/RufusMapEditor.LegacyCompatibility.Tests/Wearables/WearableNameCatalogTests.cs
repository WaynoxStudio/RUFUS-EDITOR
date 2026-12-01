using RufusMapEditor.LegacyCompatibility.Wearables;
using RufusMapEditor.LegacyCompatibility.VisualLibrary;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class WearableNameCatalogTests
{
    private static readonly string SourceSha = new('a', 64);
    private static WearableAsset Asset(string export, string bank = "sprites/accessories/a1.swf", char hash = 'b') => new(new(bank, new string(hash,64), export), 1, ["S"]);
    private static WearableCatalogSnapshot Catalog(params WearableAsset[] rows) => new(rows, [], []);
    private static WearableNameBinding Name(string export, string name, int item) => new(export,name,item,"current items_es",SourceSha,"audited native Accessory contract");

    [Theory]
    [InlineData("16_1","Sombrero 1")]
    [InlineData("134_2","Sombrero 2")]
    [InlineData("17_1","Capa 1")]
    [InlineData("18_1","Mascota 1")]
    [InlineData("131_5","Mascota 5")]
    public void Constructor_preserves_honest_family_fallback(string export,string expected) => Assert.Equal(expected,Asset(export).DisplayName);

    [Fact]
    public void Equal_numeric_gfx_does_not_cross_item_types()
    {
        var result=WearableNameCatalog.Enrich(Catalog(Asset("16_1"),Asset("17_1"),Asset("18_1")),[Name("16_1","Sombrero Puntiagudo",629),Name("17_1","Capa de Bowis",744)]);
        Assert.Equal("Sombrero Puntiagudo",result.Assets[0].DisplayName);
        Assert.Equal("Capa de Bowis",result.Assets[1].DisplayName);
        Assert.Equal("Mascota 1",result.Assets[2].DisplayName);
        Assert.Empty(result.Assets[2].ItemIds);
    }
    [Fact]
    public void Explicit_bank_identity_does_not_name_a_duplicate_bank()
    {
        var a=Asset("16_1");var b=Asset("16_1","sprites/accessories/a2.swf",'c');
        var binding=Name("16_1","Verified hat",629) with {BankRelativePath=a.Identity.BankRelativePath,BankSha256=a.Identity.BankSha256};
        var result=WearableNameCatalog.Enrich(Catalog(a,b),[binding]);
        Assert.Equal(2,result.Find("16_1").Count);
        Assert.Equal("Verified hat",result.Assets[0].DisplayName);
        Assert.Equal("Sombrero 1",result.Assets[1].DisplayName);
    }
    [Fact]
    public void Multiple_item_names_and_ids_remain_searchable_with_provenance()
    {
        var result=WearableNameCatalog.Enrich(Catalog(Asset("18_1")),[Name("18_1","Miaumiau",1728),Name("18_1","Superpoderoso Miaumiau de Combate (MJ)",6894)]);
        var row=Assert.Single(result.Assets);
        Assert.Equal("Miaumiau (+1)",row.DisplayName);
        Assert.Equal(new[]{1728,6894},row.ItemIds);
        Assert.Contains("Superpoderoso",row.SearchText);
        Assert.Contains("6894",row.SearchText);
        Assert.All(row.NameSources,s=>Assert.Equal(SourceSha,s.SourceSha256));
    }
    [Fact]
    public void Unproven_source_is_not_promoted_to_a_name()
    {
        var result=WearableNameCatalog.Enrich(Catalog(Asset("16_1")),[Name("16_1","Wrong guessed name",1) with {SourceSha256="missing"}]);
        Assert.Equal("Sombrero 1",result.Assets[0].DisplayName);
    }
    [Fact]
    public void Missing_native_contract_fails_closed_without_fetch_or_write()
    {
        var root=Path.Combine(Path.GetTempPath(),"wearable-names-"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root,"clips"));
            var result=WearableNameCatalog.Enrich(Catalog(Asset("16_1")),Path.Combine(root,"clips"),root);
            Assert.Equal("Sombrero 1",result.Assets[0].DisplayName);
            Assert.NotEmpty(result.Issues);
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    public void Canceled_enrichment_does_not_read_sources()
    {
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(()=>WearableNameCatalog.Enrich(Catalog(Asset("16_1")),"missing","missing",cancellation.Token));
    }
    [Fact]
    public void Native_default_supports_exact_131_134_without_converting_classic_types()
    {
        var rows=new[]{
            new ItemsEsRawItem{ItemId=20098,Nombre="Budshu",TypeId=131,GfxId=97,Level=1},
            new ItemsEsRawItem{ItemId=26000,Nombre="Diadema Yopuka",TypeId=134,GfxId=16586,Level=1},
            new ItemsEsRawItem{ItemId=629,Nombre="Sombrero Puntiagudo",TypeId=16,GfxId=1,Level=21},
            new ItemsEsRawItem{ItemId=1728,Nombre="Miaumiau",TypeId=18,GfxId=1,Level=1},
        };
        var bindings=WearableNameCatalog.NativeDefaultBindings(rows,new HashSet<int>(),"published current I.u",SourceSha).ToArray();
        Assert.Equal(new[]{"16_1","18_1","131_97","134_16586"},bindings.Select(b=>b.ExportName));
        Assert.DoesNotContain(bindings,b=>b.ExportName is "134_1" or "131_1");
        var result=WearableNameCatalog.Enrich(Catalog(Asset("131_97"),Asset("134_16586")),bindings);
        Assert.Equal("Budshu",result.Assets[0].DisplayName);
        Assert.Equal("Diadema Yopuka",result.Assets[1].DisplayName);
    }
    [Fact]
    public void Frigost_alias_depends_on_exact_helper_payload_not_whole_core_hash()
    {
        var asset=new WearableAsset(new("sprites/accessories/a9.swf","9c896e698744e25eaac86e200b5475eab263fe1a668e9caf26c5fc9191a165df","16_16271"),1582,[]);
        var items=new Dictionary<int,ItemsEsRawItem>{{23113,new(){ItemId=23113,Nombre="Tocado de Jalamut Real",TypeId=16,GfxId=23113,Level=125}}};
        var proof=new HashSet<string>{WearableKnownAliases.NativeHelperPayloadSha};
        var before=WearableKnownAliases.Resolve(Catalog(asset),items,"unused","published I.u",SourceSha,[],proof);
        proof.Add(new string('f',64)); // An unrelated appended module must not invalidate the existing helper.
        var after=WearableKnownAliases.Resolve(Catalog(asset),items,"unused","published I.u",SourceSha,[],proof);
        Assert.Equal(23113,Assert.Single(before).ItemId);Assert.Equal(23113,Assert.Single(after).ItemId);
        proof.Remove(WearableKnownAliases.NativeHelperPayloadSha);
        Assert.Empty(WearableKnownAliases.Resolve(Catalog(asset),items,"unused","published I.u",SourceSha,[],proof));
    }
}
