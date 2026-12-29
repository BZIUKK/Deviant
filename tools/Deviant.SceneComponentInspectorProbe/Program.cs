using System.Buffers.Binary;

using System.Text;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

var count = 0;
void Check(bool pass, string name)
{
    if (!pass) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name); count++;
}
var container = new ResourceIdentity("fixture", 12);
var revision = new SourceRevision("fixture", "physical");
NativeObjectFrame Frame(uint type, uint id, int i, byte[] payload, uint? classes)
{
    var identity = container with { MemberPath = $"dc-object/{i}/{type}/{id}" };
    return new(identity, i, type, id, new(container, i*4096, 16),
        new(container, i*4096+16, 52), new(container, i*4096+68,payload.Length),
        [], payload, 0, 0, 0, classes);
}
byte[] Entity(string tag, uint version, byte[] subclass, uint node=10, uint otherType=2064, uint otherId=100)
{
    using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
    void Tag(string text,uint v) { w.Write(Encoding.ASCII.GetBytes(text)); w.Write(v); }
    w.Write(4u); Tag("COM_CONT",6);w.Write(0u);Tag("LOADCONT",2);Tag("ENTITY  ",7);
    w.Write(2002u);w.Write(node);w.Write(otherType);w.Write(otherId);w.Write(2019u);w.Write(999u);
    w.Write(0u);w.Write(0u);w.Write(0xFEEDBEAFu);w.Write((byte)9);
    Tag(tag,version);w.Write(subclass);return stream.ToArray();
}
byte[] Pair(uint type, uint id, params byte[] suffix)
{
    var bytes = new byte[8+suffix.Length]; BinaryPrimitives.WriteUInt32LittleEndian(bytes,type);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4),id);suffix.CopyTo(bytes,8);return bytes;
}
var node = Frame(2002,10,0,[],1);
var particle = Frame(2019,200,1,[],null);
var trans = Frame(2064,100,2,Entity("TRANSFOR",2,[0xFE,0x22]),4);
var emitter = Frame(2220,300,3,Entity("PEMITINS",1,Pair(2019,200,0xAB,0xCD)),4);
var missing = Frame(2220,301,4,Entity("PEMITINS",1,Pair(2019,201)),4);
var wrong = Frame(2220,302,5,Entity("PEMITINS",1,Pair(3000,200)),4);
var shortFrame = Frame(2220,303,6,Entity("PEMITINS",1,[0,0]),4);
var other = Frame(2220,304,7,Entity("FUTURE__",2,[1,9,8]),4);
var ambiguous = Frame(2220,305,8,Entity("PEMITINS",1,Pair(2019,202)),4);
var target1 = Frame(2019,202,9,[],null);var target2=Frame(2019,202,10,[],null);
var detached=Frame(2220,306,11,Entity("PEMITINS",1,Pair(2019,200),99),4);
var differentType=Frame(777,200,12,[],null);
var malformed=Frame(2220,307,13,[1,2,3,4],4);
NativeObjectFrame[] frames=[node,particle,trans,emitter,missing,wrong,shortFrame,other,ambiguous,target1,target2,detached,differentType,malformed];
var scope = new NativeObjectDirectoryDocument(container,revision,new(container,0,0),new(container,0,0),[],ReadOnlyMemory<byte>.Empty,frames,null,ReadOnlyMemory<byte>.Empty);
var type = typeof(SceneComponentInspector);
Check(type is not null, "scene component inspector is available");
var inspector = new SceneComponentInspector(scope);
SceneComponentCard Card(NativeObjectFrame f) => inspector.ReadEntity(f.Identity, CancellationToken.None);
var card = Card(emitter);
Check(card.NativeClassTag=="PEMITINS" && card.NativeClassVersion==1 && (uint)card.NativeType==2220, "exact native subclass header");
Check((ResourceIdentity)card.Identity==emitter.Identity && (SourceRevision)card.Revision==revision &&
    card.ClassHeaderExtent==new DecodedExtent(container,emitter.PayloadExtent.Offset+81,12),"exact identity and class-header extent");
SceneComponentReference Edge(SceneComponentCard c,string field)
{
    foreach (var edge in c.References) if ((string)edge.Field==field) return edge;
    throw new InvalidOperationException("Missing field "+field);
}
var edge = Edge(card,"Particle");
Check((ResourceIdentity)edge.Source==emitter.Identity && edge.Reference==new ResourceReference(IdentifierNamespace.Native,"200",emitter.Identity,2019) &&
    (ReferenceStatus)edge.Resolution.Status==ReferenceStatus.Unique &&
    (ResourceIdentity)edge.Resolution.Candidates[0]==particle.Identity &&
    (DecodedExtent)edge.Extent==new DecodedExtent(container,emitter.PayloadExtent.Offset+93,8),"exact local Particle edge, typed target and extent");
Check((ReferenceStatus)Edge(card,"Reference1").Resolution.Status==ReferenceStatus.Unique &&
    (ResourceIdentity)Edge(card,"Reference1").Resolution.Candidates[0]==trans.Identity &&
    (ReferenceStatus)Edge(card,"Reference2").Resolution.Status==ReferenceStatus.Missing &&
    Edge(card,"Reference3").Reference is null,"base fields preserve local scope, missing and absent slots");
Check(((ReadOnlyMemory<byte>)card.UnknownBytes).Span.SequenceEqual(new byte[]{0xAB,0xCD}),"harmless optional subclass bytes accepted and preserved");
Check((ReferenceStatus)Edge(Card(missing),"Particle").Resolution.Status==ReferenceStatus.Missing,"absent particle target stays missing");
Check((ReferenceStatus)Edge(Card(ambiguous),"Particle").Resolution.Status==ReferenceStatus.Ambiguous &&
    (int)Edge(Card(ambiguous),"Particle").Resolution.Candidates.Count==2,"duplicate typed targets remain ambiguous");
Check(((ReadOnlyMemory<byte>)Card(wrong).UnknownBytes).Length==8 && ((IEnumerable<string>)Card(wrong).Diagnostics).Contains("ParticleReferenceTypeUnsupported"),"wrong particle type retained without claiming edge");
Check(((IEnumerable<string>)Card(shortFrame).Diagnostics).Contains("ParticleReferenceTruncated"),"truncated required pair not accepted");
Check(Card(trans).RawTransformFlag==0xFE && ((ReadOnlyMemory<byte>)Card(trans).UnknownBytes).Span.SequenceEqual(new byte[]{0x22}),"transform flag is raw and trailing addition preserved");
Check(Card(other).NativeClassTag=="FUTURE__" && ((ReadOnlyMemory<byte>)Card(other).UnknownBytes).Span.SequenceEqual(new byte[]{1,9,8}),"unsupported tag and bytes kept");
Check(Card(malformed).Entity is null && ((ReadOnlyMemory<byte>)Card(malformed).UnknownBytes).Span.SequenceEqual(new byte[]{1,2,3,4}),"malformed base frame retained as raw only");
Check((int)inspector.ReadNode(node.Identity,CancellationToken.None).Count==7,"node association only exact unique local pair; malformed/detached excluded");
try { inspector.ReadEntity(new ResourceIdentity("other",12,emitter.Identity.MemberPath),CancellationToken.None); throw new Exception("foreign admitted"); } catch(ArgumentException){Check(true,"foreign identity rejected");}
try { inspector.ReadNode(node.Identity,new CancellationToken(true)); throw new Exception("cancel ignored"); } catch(OperationCanceledException){Check(true,"cancellation honored");}
if(args.Length>0)
{
    var snapshot=await new ArchiveReader().OpenAsync(args[0]);
    Check(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","actual installed index identity");
    foreach(var (ord,expectedEmitters,expectedNodes,expectedGroups) in new (int,int,int,int)[]{(64905,88,109,1),(61016,1190,1452,3)})
    {
        var source=snapshot.Records[ord];
        var packed=await new SegsContainerReader().ReadAsync(snapshot,source,new(16*1024*1024,64*1024*1024));
        var decoded=new NativeObjectDirectoryLoader().Read(packed);
        var section=new SceneSectionReader().Read(decoded).Value ?? throw new InvalidOperationException("scene unavailable");
        var selected=new SceneComponentInspector(section);
        int emitters=0,nodes=0;var targets=new HashSet<ResourceIdentity>();
        foreach(var n in section.Hierarchy.Nodes)
        {
            var cards=selected.ReadNode(n.Identity,CancellationToken.None);
            if((int)cards.Count>0)nodes++;
            foreach(var c in cards)
            {
                if((uint)c.NativeType!=2220)continue;
                if(c.NativeClassTag!="PEMITINS" || c.NativeClassVersion!=1)throw new Exception("wrong actual component");
                var r=Edge(c,"Particle");
                if((ReferenceStatus)r.Resolution.Status!=ReferenceStatus.Unique)throw new Exception("unresolved actual local particle");
                targets.Add((ResourceIdentity)r.Resolution.Candidates[0]);emitters++;
            }
        }
        Check(emitters==expectedEmitters && nodes==expectedNodes && targets.Count==expectedGroups,$"actual scene {ord} ({emitters} exact particle edges and {nodes} associated nodes)");
        if(ord==64905)
        {
            var sourceNode=section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486573).Identity;
            var arrows=SceneComponentSpatialProjection.Build(section,selected,sourceNode);
            Check(arrows.Edges.Count==3 && arrows.Edges.All(e=>e.SourceNode==sourceNode && e.SourcePosition==new System.Numerics.Vector3(-30,10,-210)),"actual selected node contributes only three exact cross-node arrows");
            var reference1=arrows.Edges.Single(e=>e.Field=="Reference1");
            var reference3=arrows.Edges.Single(e=>e.Field=="Reference3");
            var particleEdge=arrows.Edges.Single(e=>e.Field=="Particle");
            Check(reference1.TargetNode==section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486572).Identity &&
                reference1.TargetPosition==System.Numerics.Vector3.Zero &&
                reference3.TargetNode==section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486574).Identity &&
                reference3.TargetPosition==new System.Numerics.Vector3(-30,10,-190),"actual transform and emitter targets are exact local NODE positions");
            Check(particleEdge.TargetNode==section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486525).Identity &&
                particleEdge.TargetMember.MemberPath!.EndsWith("/2019/8571",StringComparison.Ordinal) &&
                particleEdge.Reference.ResourceType==2019 && particleEdge.Extent.Length==8 &&
                System.Numerics.Vector3.Distance(particleEdge.TargetPosition,new(-0.013246609f,10.23914f,-0.047054607f))<1e-5f,"actual Particle target, type and extent provenance");
            var noPosition=section with { Hierarchy=section.Hierarchy with { Nodes=section.Hierarchy.Nodes.Select(n=>n.Identity==reference1.TargetNode ? n with {WorldTransform=null,TransformStatus=SceneTransformStatus.Invalid}:n).ToArray()}};
            Check(SceneComponentSpatialProjection.Build(noPosition,selected,sourceNode).Edges.All(e=>e.Field!="Reference1"),"target without exact usable transform stays non-spatial");
            var samePosition=section with { Hierarchy=section.Hierarchy with { Nodes=section.Hierarchy.Nodes.Select(n=>n.Identity==reference3.TargetNode ? n with {WorldTransform=SceneTransformMath.ToSource(System.Numerics.Matrix4x4.CreateTranslation(-30,10,-210))}:n).ToArray()}};
            Check(SceneComponentSpatialProjection.Build(samePosition,selected,sourceNode).Edges.All(e=>e.Field!="Reference3"),"coincident world positions never become invented arrows");
            Check(SceneComponentSpatialProjection.Build(section,selected,new ResourceIdentity("foreign",ord,sourceNode.MemberPath)).Edges.Count==0,"foreign selected source cannot draw");
            try{SceneComponentSpatialProjection.Build(section,selected,sourceNode,new CancellationToken(true));throw new InvalidOperationException("cancel ignored");}
            catch(OperationCanceledException){Check(true,"spatial projection cancellation honored");}
        }
    }
}
Console.WriteLine($"Scene component inspector checks: {count}");