using System.Buffers.Binary;
using System.Text;
using RufusMapEditor.LegacyCompatibility.LangMaps;

namespace RufusMapEditor.LegacyCompatibility.Wearables;

public sealed record WearableCoreItemLiteral(int ItemId,string Name,int TypeId,int GfxId,string DictionaryName,int TagIndex,string TagSha256);
public sealed record WearableCoreNameLiteral(int ItemId,string Name,string DictionaryName,int TagIndex,string TagSha256);
public sealed record WearableItemLiteralMutation(string Kind,string DictionaryName,int ItemId,string? Field,string? Text,int? Number,WearableCoreItemLiteral? Item);
public sealed record WearableCoreLiteralSnapshot(IReadOnlyList<WearableCoreItemLiteral> Items,IReadOnlyList<WearableCoreNameLiteral> Names)
{
    public IReadOnlyList<WearableItemLiteralMutation> Mutations { get; init; } = [];
    public IReadOnlySet<string> ActionPayloadSha256 { get; init; } = new HashSet<string>();
    public string SourceSha256 { get; init; } = "";
}

/// <summary>Literal metadata extraction only. Skips function/with bodies, never calls or evaluates game code.</summary>
public static class WearableCoreLiteralCatalog
{
    private sealed record Value(string? Text=null,int? Number=null,string? Path=null,Dictionary<string,Value>? Properties=null);
    private static readonly Value Unknown=new();
    public static WearableCoreLiteralSnapshot Read(byte[] core,IReadOnlySet<string> allowedNames,CancellationToken token=default)
    {
        var container=SwfContainer.Read(core);var items=new List<WearableCoreItemLiteral>();var names=new List<WearableCoreNameLiteral>();var changes=new List<WearableItemLiteralMutation>();var hashes=new HashSet<string>(StringComparer.Ordinal);
        for(int index=0;index<container.Tags.Count;index++)
        {
            token.ThrowIfCancellationRequested();var tag=container.Tags[index];
            if(tag.Code!=12)continue;
            string hash=WearableSwfDocument.Hash(tag.Data);hashes.Add(hash);
            if(!allowedNames.Any(name=>tag.Data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(name))>=0))continue;
            Extract(tag.Data,index,hash,allowedNames,items,names,changes);
        }
        return new(items,names){Mutations=changes,ActionPayloadSha256=hashes,SourceSha256=WearableSwfDocument.Hash(core)};
    }
    private static void Extract(byte[] data,int tag,string sha,IReadOnlySet<string> allowed,List<WearableCoreItemLiteral> items,List<WearableCoreNameLiteral> names,List<WearableItemLiteralMutation> changes)
    {
        var pool=new List<string>();var stack=new List<Value>();int position=0;
        Value Pop(){if(stack.Count==0)return Unknown;var v=stack[^1];stack.RemoveAt(stack.Count-1);return v;}
        void Push(Value value){if(stack.Count>100_000)throw new InvalidDataException("Pila de metadatos demasiado grande.");stack.Add(value);}
        static string Normalize(string path)=>path.StartsWith("_global.",StringComparison.Ordinal)?path[8..]:path;
        static int? Integer(Value value)=>value.Number??(int.TryParse(value.Text,System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out int n)?n:null);
        void MemberChange(string kind,Value owner,Value key,Value value)
        {
            string path=Normalize(owner.Path??"");int? id=Integer(key);
            if(allowed.Contains(path)&&id is >0){changes.Add(new(kind,path,id.Value,null,value.Text,value.Number,null));return;}
            foreach(string root in allowed.OrderByDescending(r=>r.Length))
            {
                if(path.StartsWith(root+".",StringComparison.Ordinal)&&int.TryParse(path[(root.Length+1)..],out int row)&&key.Text is "n" or "t" or "g" or "l")
                {changes.Add(new(kind=="delete"?"deleteField":"setField",root,row,key.Text,value.Text,value.Number,null));return;}
            }
        }
        while(position<data.Length)
        {
            int opcode=data[position++];if(opcode==0)break;int length=0;
            if(opcode>=128){if(position+2>data.Length)throw new InvalidDataException("Acción truncada.");length=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));position+=2;}
            if(length>data.Length-position)throw new InvalidDataException("Acción fuera de límites.");int end=position+length;var payload=data.AsSpan(position,length);
            if(opcode is 0x9b or 0x8e)
            {
                // AVM1 DefineFunction's ActionLength excludes its body. Do not mistake body instructions for top-level literals.
                int f=0;_ = ReadString(payload,ref f);int count=ReadU16(payload,ref f);
                if(opcode==0x8e){if(f+3>payload.Length)throw new InvalidDataException("Function2 truncada.");f+=3;}
                for(int i=0;i<count;i++){if(opcode==0x8e)f++;_ = ReadString(payload,ref f);}
                int body=ReadU16(payload,ref f);
                if(end+body>data.Length)throw new InvalidDataException("Cuerpo de función truncado.");
                position=end+body;stack.Clear();continue;
            }
            switch(opcode)
            {
                case 0x88:
                    int p=0,n=ReadU16(payload,ref p);pool.Clear();for(int i=0;i<n;i++)pool.Add(ReadString(payload,ref p));break;
                case 0x96:
                    int q=0;
                    while(q<payload.Length)
                    {
                        int type=payload[q++];
                        switch(type)
                        {
                            case 0:Push(new(Text:ReadString(payload,ref q)));break;
                            case 7:if(q+4>payload.Length)throw new InvalidDataException("Push int truncado.");Push(new(Number:BinaryPrimitives.ReadInt32LittleEndian(payload[q..])));q+=4;break;
                            case 8:if(q>=payload.Length)throw new InvalidDataException("Push pool truncado.");int c=payload[q++];Push(c<pool.Count?new(Text:pool[c]):Unknown);break;
                            case 9:int c2=ReadU16(payload,ref q);Push(c2<pool.Count?new(Text:pool[c2]):Unknown);break;
                            case 5:if(q>=payload.Length)throw new InvalidDataException("Push bool truncado.");Push(new(Number:payload[q++]!=0?1:0));break;
                            case 2:case 3:Push(Unknown);break;
                            case 4:if(q>=payload.Length)throw new InvalidDataException("Push register truncado.");q++;Push(Unknown);break;
                            case 1:if(q+4>payload.Length)throw new InvalidDataException("Push float truncado.");q+=4;Push(Unknown);break;
                            case 6:if(q+8>payload.Length)throw new InvalidDataException("Push double truncado.");q+=8;Push(Unknown);break;
                            default:throw new InvalidDataException("Tipo literal AVM1 desconocido.");
                        }
                    }
                    break;
                case 0x1c:Push(new(Path:Pop().Text));break;
                case 0x4e:
                    var member=Pop();var owner=Pop();Push(new(Path:(owner.Path??"?")+"."+(member.Text??member.Number?.ToString()??"?")));break;
                case 0x43:
                    int countProperties=Pop().Number??-1;
                    if(countProperties<0||countProperties>1000||stack.Count<countProperties*2){stack.Clear();break;}
                    var props=new Dictionary<string,Value>(StringComparer.Ordinal);
                    for(int i=0;i<countProperties;i++){var value=Pop();string key=Pop().Text??"?";props[key]=value;}
                    Push(new(Properties:props));break;
                case 0x4f:
                    var assigned=Pop();var keyValue=Pop();var target=Pop();string path=target.Path??"";
                    string dictionary=Normalize(path);
                    if(allowed.Contains(dictionary)&&Integer(keyValue) is int id&&id>0)
                    {
                        if(assigned.Properties is { } fields && fields.TryGetValue("n",out var name)&&name.Text is not null
                            && fields.TryGetValue("t",out var typeValue)&&typeValue.Number is int type
                            && fields.TryGetValue("g",out var gfxValue)&&gfxValue.Number is int gfx)
                        {
                            var item=new WearableCoreItemLiteral(id,name.Text,type,gfx,dictionary,tag,sha);items.Add(item);changes.Add(new("assign",dictionary,id,null,null,null,item));
                        }
                        else if(!string.IsNullOrWhiteSpace(assigned.Text))names.Add(new(id,assigned.Text,dictionary,tag,sha));
                    }
                    else MemberChange("setField",target,keyValue,assigned);
                    break;
                case 0x3a:
                    var deleteKey=Pop();var deleteOwner=Pop();MemberChange("delete",deleteOwner,deleteKey,Unknown);Push(Unknown);break;
                case 0x3b:
                    string variable=Normalize(Pop().Text??"");int dot=variable.LastIndexOf('.');
                    if(dot>0)MemberChange("delete",new(Path:variable[..dot]),new(Text:variable[(dot+1)..]),Unknown);Push(Unknown);break;
                case 0x17:Pop();break;
                case 0x4c:Push(stack.Count>0?stack[^1]:Unknown);break;
                case 0x4d:if(stack.Count>=2){var x=Pop();var y=Pop();Push(x);Push(y);}break;
                default:stack.Clear();break; // Fail closed on arithmetic, calls, branches, registers or implicit object construction.
            }
            position=end;
        }
    }
    private static int ReadU16(ReadOnlySpan<byte> bytes,ref int p){if(p+2>bytes.Length)throw new InvalidDataException("Metadato truncado.");int value=BinaryPrimitives.ReadUInt16LittleEndian(bytes[p..]);p+=2;return value;}
    private static string ReadString(ReadOnlySpan<byte> bytes,ref int p){if(p<0||p>bytes.Length)throw new InvalidDataException("Cadena truncada.");int n=bytes[p..].IndexOf((byte)0);if(n<0)throw new InvalidDataException("Cadena sin terminador.");string value=Encoding.UTF8.GetString(bytes.Slice(p,n));p+=n+1;return value;}
}
