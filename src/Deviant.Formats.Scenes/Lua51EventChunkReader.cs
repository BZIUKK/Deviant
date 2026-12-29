using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

public sealed record Lua51String(string? Text,DecodedExtent Extent,ReadOnlyMemory<byte> Raw);
public sealed record Lua51Constant(byte Type,Lua51String? String,uint? RawNumberBits,byte? RawBoolean,DecodedExtent Extent);
public sealed record Lua51Word(int Pc,uint Raw,DecodedExtent Extent,string Kind)
{
    public int Opcode=>(int)(Raw&63); public int A=>(int)(Raw>>6&255);public int B=>(int)(Raw>>23&511);public int C=>(int)(Raw>>14&511);
    public int Bx=>(int)(Raw>>14);public int SignedBx=>Bx-131071;
}
public sealed record Lua51Local(Lua51String Name,int StartPc,int EndPc,DecodedExtent Extent);
public sealed record Lua51Prototype(string Path,Lua51String Source,int FirstLine,int LastLine,byte Upvalues,byte Parameters,byte Vararg,byte Stack,
    IReadOnlyList<Lua51Word> Words,IReadOnlyList<Lua51Constant> Constants,IReadOnlyList<Lua51Prototype> Children,IReadOnlyList<uint> Lines,
    IReadOnlyList<Lua51Local> Locals,IReadOnlyList<Lua51String> UpvalueNames,DecodedExtent Extent);
public sealed record Lua51DirectCall(int ReceiverParameter,string Method,string? LiteralArgument,DecodedExtent Words)
{public string? LiteralString{get;init;}}
public sealed record Lua51StoredEventCallMatch(Lua51DirectCall Call,SceneEventRecord? Target);
public sealed record Lua51SelectedEventInspection(Lua51EventChunk Chunk,IReadOnlyList<Lua51StoredEventCallMatch> Calls,bool SourceBound,bool Truncated);
public sealed record Lua51EventBinding(string Table,string Name,Lua51Prototype Prototype,SceneEventRecord Event,DecodedExtent BindingWords);
public sealed record Lua51EventChunk(ResourceIdentity Identity,SourceRevision Revision,DecodedExtent Extent,string Sha256,
    Lua51Prototype Root,IReadOnlyList<Lua51EventBinding> Bindings);

/// <summary>Pure bounded inspection of the exact little-endian 32-bit Lua 5.1 float profile stored in FX_EVNT.
/// No VM, source reconstruction, call execution, opcode verifier or external symbol resolution.
/// Format reference: https://www.lua.org/source/5.1/lundump.c.html and lopcodes.h.html.</summary>
public static class Lua51EventChunkReader
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static readonly string[] Opcodes="MOVE LOADK LOADBOOL LOADNIL GETUPVAL GETGLOBAL GETTABLE SETGLOBAL SETUPVAL SETTABLE NEWTABLE SELF ADD SUB MUL DIV MOD POW UNM NOT LEN CONCAT JMP EQ LT LE TEST TESTSET CALL TAILCALL RETURN FORLOOP FORPREP TFORLOOP SETLIST CLOSE CLOSURE VARARG".Split(' ');
    private const int MaximumBytes=2*1024*1024,MaximumDepth=32,MaximumPrototypes=2048,MaximumWords=100000,MaximumConstants=100000,MaximumDebug=200000,MaximumString=65536;
    public const int MaximumStoredEventCallMatches=128;
    public static Lua51EventChunk Read(SceneEventFrame frame,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(frame);token.ThrowIfCancellationRequested();var bytes=frame.EmbeddedChunk;var extent=frame.EmbeddedChunkExtent;
        if(frame.Identity.IndexContentId!=frame.Revision.IndexContentId||extent.Container.IndexContentId!=frame.Identity.IndexContentId||extent.Container.Ordinal!=frame.Identity.Ordinal||
            extent.Container.MemberPath is not null||extent!=extent with{Length=bytes.Length}||extent.Offset<0||extent.Offset>long.MaxValue-extent.Length||
            extent.Container!=frame.PayloadExtent.Container||extent.Offset<frame.PayloadExtent.Offset||extent.Offset-frame.PayloadExtent.Offset>frame.PayloadExtent.Length-extent.Length)
            throw new InvalidDataException("Foreign or invalid Lua chunk extent.");
        if(bytes.Length<12||bytes.Length>MaximumBytes||!bytes.Span[..12].SequenceEqual(new byte[]{0x1b,0x4c,0x75,0x61,0x51,0,1,4,4,4,4,0}))
            throw new InvalidDataException("Unsupported LuaQ header; exact little-endian 32-bit float Lua 5.1 profile required.");
        string hash=Convert.ToHexString(SHA256.HashData(bytes.Span)).ToLowerInvariant();if(!StringComparer.OrdinalIgnoreCase.Equals(hash,frame.EmbeddedChunkSha256))throw new InvalidDataException("Lua chunk source hash mismatch.");
        int at=12,protos=0,words=0,constants=0,debug=0;var root=ReadPrototype("0",0);if(at!=bytes.Length)throw new InvalidDataException("LuaQ chunk endpoint mismatch.");
        return new(frame.Identity,frame.Revision,extent,hash,root,StaticBindings(root,frame,token));
        Lua51Prototype ReadPrototype(string path,int depth)
        {
            token.ThrowIfCancellationRequested();if(depth>MaximumDepth||++protos>MaximumPrototypes)throw new InvalidDataException("Lua prototype limit.");int start=at;
            var source=String();int first=Count(int.MaxValue,"first line"),last=Count(int.MaxValue,"last line");byte ups=Byte(),parameters=Byte(),vararg=Byte(),stack=Byte();
            int count=Count(MaximumWords-words,"instruction words");words+=count;Require(checked(count*4));var code=new Lua51Word[count];
            for(int i=0;i<count;i++){token.ThrowIfCancellationRequested();int begin=at;uint w=Word();code[i]=new(i,w,At(begin,4),"Raw instruction word");}
            count=Count(MaximumConstants-constants,"constants");constants+=count;var values=new Lua51Constant[count];
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();int begin=at;byte type=Byte();Lua51String? str=null;uint? number=null;byte? boolean=null;
                switch(type){case 0:break;case 1:boolean=Byte();break;case 3:number=Word();break;case 4:str=String();if(str.Raw.Length==0)throw new InvalidDataException("Null string constant.");break;default:throw new InvalidDataException($"Unsupported Lua constant type {type}.");}
                values[i]=new(type,str,number,boolean,At(begin,at-begin));
            }
            count=Count(MaximumPrototypes-protos,"child prototypes");var children=new Lua51Prototype[count];for(int i=0;i<count;i++)children[i]=ReadPrototype(path+"."+i,depth+1);
            // SETLIST extension and CLOSURE binding words are not executable opcodes. Preserve unknown/raw fields.
            for(int i=0;i<code.Length;i++)
            {
                token.ThrowIfCancellationRequested();var w=code[i];string kind=w.Opcode<Opcodes.Length?Opcodes[w.Opcode]:"Unknown opcode";code[i]=w with{Kind=kind};
                if(w.Opcode==34&&w.C==0){if(i+1>=code.Length)throw new InvalidDataException("Truncated SETLIST extension.");i++;code[i]=code[i] with{Kind="SETLIST raw extension"};}
                else if(w.Opcode==36)
                {
                    if(w.Bx>=children.Length)throw new InvalidDataException("CLOSURE child index outside prototype table.");
                    int binds=children[w.Bx].Upvalues;if(binds>code.Length-i-1)throw new InvalidDataException("Truncated CLOSURE upvalue bindings.");
                    for(int j=0;j<binds;j++){i++;code[i]=code[i] with{Kind="CLOSURE raw upvalue binding"};}
                }
            }
            count=Count(MaximumDebug-debug,"source lines");debug+=count;Require(checked(count*4));var lines=new uint[count];for(int i=0;i<count;i++){token.ThrowIfCancellationRequested();lines[i]=Word();}
            count=Count(MaximumDebug-debug,"local variables");debug+=count;var locals=new Lua51Local[count];for(int i=0;i<count;i++){token.ThrowIfCancellationRequested();int begin=at;var name=String();int left=Count(int.MaxValue,"local start"),right=Count(int.MaxValue,"local end");locals[i]=new(name,left,right,At(begin,at-begin));}
            count=Count(MaximumDebug-debug,"upvalue names");debug+=count;var upnames=new Lua51String[count];for(int i=0;i<count;i++){token.ThrowIfCancellationRequested();upnames[i]=String();}
            return new(path,source,first,last,ups,parameters,vararg,stack,Array.AsReadOnly(code),Array.AsReadOnly(values),Array.AsReadOnly(children),Array.AsReadOnly(lines),Array.AsReadOnly(locals),Array.AsReadOnly(upnames),At(start,at-start));
        }
        DecodedExtent At(int begin,int length)=>new(extent.Container,checked(extent.Offset+begin),length);
        void Require(int length){if(length<0||at>bytes.Length-length)throw new InvalidDataException($"Truncated Lua chunk at +{at}.");}
        byte Byte(){Require(1);return bytes.Span[at++];}
        uint Word(){Require(4);uint value=BinaryPrimitives.ReadUInt32LittleEndian(bytes.Span[at..]);at+=4;return value;}
        int Count(int max,string field){uint value=Word();if(max<0||value>max)throw new InvalidDataException($"Lua {field} exceeds bounds.");return (int)value;}
        Lua51String String(){int start=at,n=Count(MaximumString,"string");Require(n);var raw=bytes.Slice(at,n);at+=n;if(n==0)return new(null,At(start,4),raw);
            if(raw.Span[^1]!=0)throw new InvalidDataException("Lua string terminator missing.");string? text;try{text=Utf8.GetString(raw.Span[..^1]);}catch(DecoderFallbackException){text=null;}return new(text,At(start,at-start),raw);}
    }
    /// <summary>Literal InvokeFXEventNow call patterns with a same-frame name/binding match only. A matching
    /// stored name is not proof that the receiver invokes that frame or that code ever executes.</summary>
    public static Lua51SelectedEventInspection ReadSelectedEvent(SceneEventFrame frame,SceneEventRecord selected,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(frame);ArgumentNullException.ThrowIfNull(selected);token.ThrowIfCancellationRequested();
        if(frame.PayloadSha256.Length!=64||!frame.PayloadSha256.All(Uri.IsHexDigit)||frame.Events.Count(e=>ReferenceEquals(e,selected))!=1)throw new InvalidDataException("Selected event is not the exact current frame member.");
        var chunk=Read(frame,token);
        bool InExtent(DecodedExtent e,DecodedExtent owner)=>e.Container==owner.Container&&e.Offset>=owner.Offset&&e.Length>0&&owner.Length>=e.Length&&e.Offset-owner.Offset<=owner.Length-e.Length;
        bool QualifiedBinding(Lua51EventBinding b)=>frame.Events.Count(e=>ReferenceEquals(e,b.Event))==1&&b.Name==b.Event.Name&&
            InExtent(b.Event.Extent,frame.PayloadExtent)&&InExtent(b.Event.NameExtent,b.Event.Extent)&&InExtent(b.BindingWords,chunk.Extent)&&InExtent(b.Prototype.Extent,chunk.Extent);
        var bound=chunk.Bindings.Where(QualifiedBinding).ToArray();
        var sources=bound.Where(b=>ReferenceEquals(b.Event,selected)).Take(2).ToArray();
        if(sources is not [var source])return new(chunk,[],false,false);
        var candidates=ReadDirectCalls(source.Prototype,token).Where(c=>c.Method=="InvokeFXEventNow"&&c.LiteralString is not null&&InExtent(c.Words,source.Prototype.Extent)).Take(MaximumStoredEventCallMatches+1).ToArray();
        var rows=new List<Lua51StoredEventCallMatch>(Math.Min(candidates.Length,MaximumStoredEventCallMatches));
        foreach(var call in candidates.Take(MaximumStoredEventCallMatches))
        {
            token.ThrowIfCancellationRequested();
            var ev=frame.Events.Where(e=>StringComparer.Ordinal.Equals(e.Name,call.LiteralString)).Take(2).ToArray();
            var target=ev is [var unique]&&bound.Count(b=>ReferenceEquals(b.Event,unique))==1?unique:null;
            rows.Add(new(call,target));
        }
        return new(chunk,rows.AsReadOnly(),true,candidates.Length>MaximumStoredEventCallMatches);
    }

    /// <summary>Only the exact straight-line QDR.FX table initializer is recognized; unfamiliar code stays raw.</summary>
    private static IReadOnlyList<Lua51EventBinding> StaticBindings(Lua51Prototype root,SceneEventFrame frame,CancellationToken token)
    {
        var c=root.Words;var k=root.Constants;int n=root.Children.Count;
        if(root.Upvalues!=0||root.Parameters!=0||root.Stack<2||n!=frame.Events.Count||c.Count!=5+5*n||n==0||frame.Events.Select(e=>e.Name).Distinct(StringComparer.Ordinal).Count()!=n)return [];
        string? K(int i)=>i>=0&&i<k.Count&&k[i].Type==4?k[i].String?.Text:null;
        bool GetGlobal(Lua51Word w)=>w.Kind=="GETGLOBAL"&&w.A==0&&K(w.Bx)=="QDR";
        bool GetTable(Lua51Word w,string name)=>w.Kind=="GETTABLE"&&w.A==0&&w.B==0&&w.C>=256&&K(w.C-256)==name;
        bool SetTable(Lua51Word w,string name)=>w.Kind=="SETTABLE"&&w.A==0&&w.B>=256&&K(w.B-256)==name&&w.C==1;
        if(!GetGlobal(c[0])||!GetTable(c[1],"FX")||c[2].Kind!="NEWTABLE"||c[2].A!=1||!SetTable(c[3],frame.Name)||c[^1].Kind!="RETURN"||c[^1].A!=0||c[^1].B!=1)return [];
        var bound=new List<Lua51EventBinding>(n);var children=new HashSet<int>();var names=new HashSet<string>(StringComparer.Ordinal);var events=frame.Events.ToDictionary(e=>e.Name,StringComparer.Ordinal);
        for(int i=0;i<n;i++)
        {
            token.ThrowIfCancellationRequested();int at=4+5*i;var closure=c[at+3];var set=c[at+4];string? name=K(set.B-256);
            if(!GetGlobal(c[at])||!GetTable(c[at+1],"FX")||!GetTable(c[at+2],frame.Name)||closure.Kind!="CLOSURE"||closure.A!=1||closure.Bx>=n||root.Children[closure.Bx].Upvalues!=0||
                !children.Add(closure.Bx)||name is null||!SetTable(set,name)||!names.Add(name)||!events.TryGetValue(name,out var ev))return [];
            bound.Add(new($"QDR.FX.{frame.Name}",name,root.Children[closure.Bx],ev,new(frame.EmbeddedChunkExtent.Container,c[at].Extent.Offset,20)));
        }
        return bound.AsReadOnly();
    }
    /// <summary>Only complete straight-line SELF + optional literal + CALL patterns; never infer runtime outcomes.</summary>
    public static IReadOnlyList<Lua51DirectCall> ReadDirectCalls(Lua51Prototype p,CancellationToken token=default)
    {
        var words=p.Words;if(p.Upvalues!=0||p.Children.Count!=0||words.Count<2||words[^1] is not {Kind:"RETURN",A:0,B:1,C:0})return [];
        var calls=new List<Lua51DirectCall>();
        string? K(int i)=>i>=0&&i<p.Constants.Count&&p.Constants[i].Type==4?p.Constants[i].String?.Text:null;
        for(int i=0;i<words.Count-1;)
        {
            token.ThrowIfCancellationRequested();int start=i;var self=words[i++];string? method=K(self.C-256);
            if(self.Kind!="SELF"||self.B>=p.Parameters||self.A<p.Parameters||self.A+1>=p.Stack||self.C<256||method is null||i>=words.Count-1)return [];
            string? argument=null,literalString=null;bool hasArgument=false;var next=words[i];
            if(next.Kind=="LOADBOOL"&&next.A==self.A+2&&next.B<=1&&next.C==0){argument=next.B==0?"false":"true";hasArgument=true;i++;}
            else if(next.Kind=="LOADK"&&next.A==self.A+2&&K(next.Bx) is {} text){argument=$"string: {text}";literalString=text;hasArgument=true;i++;}
            if(i>=words.Count-1||hasArgument&&self.A+2>=p.Stack)return [];
            var call=words[i++];if(call.Kind!="CALL"||call.A!=self.A||call.B!=(hasArgument?3:2)||call.C!=1)return [];
            calls.Add(new(self.B,method,argument,new(self.Extent.Container,self.Extent.Offset,(i-start)*4)){LiteralString=literalString});
        }
        return calls.AsReadOnly();
    }
}
