using System.Text;
using RufusMapEditor.LegacyCompatibility.LangMaps;
using RufusMapEditor.LegacyCompatibility.Wearables;

namespace RufusMapEditor.LegacyCompatibility.Tests.Wearables;

public sealed class WearableCoreLiteralCatalogTests
{
    private static byte[] PushString(string value) { using var m=new MemoryStream();using var w=new BinaryWriter(m);w.Write((byte)0);w.Write(Encoding.UTF8.GetBytes(value));w.Write((byte)0);return Action(0x96,m.ToArray()); }
    private static byte[] PushInt(int value)=>Action(0x96,new byte[]{7}.Concat(BitConverter.GetBytes(value)).ToArray());
    private static byte[] Action(byte code,byte[] payload) { using var m=new MemoryStream();using var w=new BinaryWriter(m);w.Write(code);w.Write((ushort)payload.Length);w.Write(payload);return m.ToArray(); }
    private static byte[] Assignment(string dictionary,int id,string name,int type=134,int gfx=4192)
    {
        using var m=new MemoryStream();m.Write(PushString(dictionary));m.WriteByte(0x1c);m.Write(PushInt(id));
        foreach(var pair in new[]{("n",PushString(name)),("t",PushInt(type)),("g",PushInt(gfx))}){m.Write(PushString(pair.Item1));m.Write(pair.Item2);}
        m.Write(PushInt(3));m.WriteByte(0x43);m.WriteByte(0x4f);return m.ToArray();
    }
    private static byte[] Movie(params byte[][] actions)=>new SwfContainer{Version=8,FrameSizeRectBytes=[8,0],FrameRateFixed=12*256,FrameCount=1,WasCompressed=false,
        Tags=actions.Select(a=>new SwfTag{Code=12,Data=a}).Concat([new SwfTag{Code=0,Data=[]}]).ToArray()}.Write(false);
    private static readonly HashSet<string> Allowed=["rufusNuevosItems","rufusPokemonNames"];
    [Fact]
    public void Extracts_only_explicit_allowed_literal_dictionary_and_unicode()
    {
        var raw=Movie(Assignment("rufusNuevosItems",33175,"Dadombrero violeta"),Assignment("otherDictionary",1,"Must not appear"),Assignment("_global.rufusNuevosItems",33176,"Sombrero clásico"));
        var before=raw.ToArray();var result=WearableCoreLiteralCatalog.Read(raw,Allowed);
        Assert.Equal(new[]{33175,33176},result.Items.Select(r=>r.ItemId));
        Assert.Equal("Sombrero clásico",result.Items[1].Name);
        Assert.Equal("rufusNuevosItems",result.Items[1].DictionaryName);
        Assert.All(result.Items,r=>Assert.Equal(64,r.TagSha256.Length));Assert.Equal(before,raw);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Function_bodies_are_skipped_even_when_outside_action_length(bool function2)
    {
        byte[] fake=Assignment("rufusNuevosItems",1,"Function-local fake").Concat(new byte[]{0}).ToArray();
        using var payload=new MemoryStream();using(var w=new BinaryWriter(payload,Encoding.UTF8,true)){w.Write((byte)0);w.Write((ushort)0);if(function2){w.Write((byte)0);w.Write((ushort)0);}w.Write((ushort)fake.Length);}
        var code=Action(function2?(byte)0x8e:(byte)0x9b,payload.ToArray()).Concat(fake).Concat(Assignment("rufusNuevosItems",2,"Top-level actual")).ToArray();
        var result=WearableCoreLiteralCatalog.Read(Movie(code),Allowed);
        Assert.Equal(2,Assert.Single(result.Items).ItemId);
    }
    [Fact]
    public void Does_not_infer_object_records_from_plain_names()
    {
        using var code=new MemoryStream();code.Write(PushString("rufusPokemonNames"));code.WriteByte(0x1c);code.Write(PushInt(30551));code.Write(PushString("Pokémon Bulbasaur"));code.WriteByte(0x4f);
        var result=WearableCoreLiteralCatalog.Read(Movie(code.ToArray()),Allowed);
        Assert.Empty(result.Items);var name=Assert.Single(result.Names);Assert.Equal("Pokémon Bulbasaur",name.Name);Assert.Equal(30551,name.ItemId);
    }
    [Fact]
    public void Item_catalog_actions_merge_in_order_with_or_without_constant_pool()
    {
        var first=Assignment("I.u",1,"Original",16,1);
        var next=Assignment("I.u",1,"Updated",134,2).Concat(Assignment("I.u",23113,"Tocado de Jalamut Real",16,23113)).ToArray();
        var snapshot=WearableNameCatalog.ReadAllItemActions(Movie(Action(0x88,[0,0]).Concat(first).ToArray(),next));
        Assert.Equal(2,snapshot.Items.Count);Assert.Equal("Updated",snapshot.Items[1].Nombre);Assert.Equal(134,snapshot.Items[1].TypeId);
        Assert.Equal(23113,snapshot.Items[23113].GfxId);
    }
    private static byte[] Delete(int id,bool variable=false)
    {
        using var code=new MemoryStream();
        if(variable){code.Write(PushString("I.u."+id));code.WriteByte(0x3b);}
        else{code.Write(PushString("I.u"));code.WriteByte(0x1c);code.Write(PushInt(id));code.WriteByte(0x3a);}
        code.WriteByte(0x17);return code.ToArray();
    }
    [Theory]
    [InlineData(false,false)] [InlineData(false,true)] [InlineData(true,false)] [InlineData(true,true)]
    public void Ordered_deletes_do_not_resurrect_ghosts_and_later_assignment_can_restore(bool sameAction,bool deleteVariable)
    {
        byte[] ghost=Assignment("I.u",29009,"Removed legacy",16,16271);
        byte[] keep=Assignment("I.u",29041,"Protected Tengu",16,1);
        byte[] deletion=Delete(29009,deleteVariable);
        byte[] removed=sameAction?Movie(ghost.Concat(keep).Concat(deletion).ToArray()):Movie(ghost,keep,deletion);
        var actual=WearableNameCatalog.ReadAllItemActions(removed);
        Assert.False(actual.Items.ContainsKey(29009));Assert.True(actual.Items.ContainsKey(29041));
        var restored=WearableNameCatalog.ReadAllItemActions(Movie(ghost,deletion,Assignment("I.u",29009,"New explicit assignment",134,5)));
        Assert.Equal("New explicit assignment",restored.Items[29009].Nombre);Assert.Equal(134,restored.Items[29009].TypeId);
    }
    [Fact]
    public void Ordered_name_and_graphic_field_changes_are_effective()
    {
        using var fields=new MemoryStream();
        fields.Write(PushString("I.u.1"));fields.WriteByte(0x1c);fields.Write(PushString("n"));fields.Write(PushString("Renamed"));fields.WriteByte(0x4f);
        fields.Write(PushString("I.u.1"));fields.WriteByte(0x1c);fields.Write(PushString("g"));fields.Write(PushInt(99));fields.WriteByte(0x4f);
        var snapshot=WearableNameCatalog.ReadAllItemActions(Movie(Assignment("I.u",1,"Original",16,1),fields.ToArray()));
        Assert.Equal("Renamed",snapshot.Items[1].Nombre);Assert.Equal(99,snapshot.Items[1].GfxId);
    }
    [Fact]
    public void Appending_unrelated_actions_changes_core_hash_but_preserves_existing_payload_proof()
    {
        byte[] helper=Assignment("rufusNuevosItems",1,"Scoped helper fixture");
        var before=WearableCoreLiteralCatalog.Read(Movie(helper),new HashSet<string>());
        var after=WearableCoreLiteralCatalog.Read(Movie(helper,Assignment("unrelated",2,"New unrelated module")),new HashSet<string>());
        Assert.NotEqual(before.SourceSha256,after.SourceSha256);
        Assert.Contains(WearableSwfDocument.Hash(helper),before.ActionPayloadSha256);
        Assert.Contains(WearableSwfDocument.Hash(helper),after.ActionPayloadSha256);
    }
}
