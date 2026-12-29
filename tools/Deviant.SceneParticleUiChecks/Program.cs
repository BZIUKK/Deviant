using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.IO;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Desktop;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;
internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
            SceneView? view=null;
            try
            {
                int passed=0;void Check(bool valid,string name){if(!valid)throw new InvalidOperationException(name);Console.WriteLine("PASS "+name);passed++;}
                void Reject(Action action,string name){try{action();}catch(InvalidDataException){Check(true,name);return;}throw new InvalidOperationException(name);}
                var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=timeout.Token;
                var scenes=new List<SceneLoadedSection>();foreach(int ordinal in new[]{64905,61016,2343,3803})scenes.Add(await ReadSection(snapshot,ordinal,token));
                int emitterCount=0,shapeCount=0;
                foreach(var loaded in scenes)
                {
                    var doc=loaded.Result.Value!;var emitter=doc.Objects.Where(f=>f.NativeType==2019).Select(f=>SceneParticleReader.Read(f,doc.Revision,token)).ToArray();var shapes=doc.Objects.Where(f=>f.NativeType==2020).Select(f=>SceneParticleReader.Read(f,doc.Revision,token)).ToArray();
                    emitterCount+=emitter.Length;shapeCount+=shapes.Length;
                    Check(emitter.Length>0&&shapes.Length>0&&emitter.All(e=>e.UnknownBytes.Length==0&&e.BodyExtent.Length==195+4*e.Fields.Single(f=>f.NativeObjectOffset==0x530).Raw)&&shapes.All(s=>s.UnknownBytes.Length==0&&s.ShaderBlocks.Count==5&&s.BodyExtent.Length==s.ShaderBlocks.Sum(b=>b.Extent.Length)+193),"native emitter+shape exact endpoint in real scene "+doc.SourceContainer.Ordinal);
                    Check(emitter.All(e=>e.References.Single(r=>r.Name=="Particle shape") is {Type:2020} r&&shapes.Count(s=>s.NativeId==r.Id)==1)&&shapes.All(s=>s.References.Single() is {Type:2133} r&&doc.Objects.Count(f=>f.NativeType==r.Type&&f.NativeId==r.Id)==1),"exact emitter→shape→shader refs in scene "+doc.SourceContainer.Ordinal);
                }
                Check(emitterCount==16&&shapeCount==13,"all actual representative particles classified (16 emitters,13 shapes)");
                var cyclo=scenes[0].Result.Value!;var ef=cyclo.Objects.Single(f=>f.NativeType==2019&&f.NativeId==8574);var sf=cyclo.Objects.Single(f=>f.NativeType==2020&&f.NativeId==2102);var e1=SceneParticleReader.Read(ef,cyclo.Revision);var s1=SceneParticleReader.Read(sf,cyclo.Revision);
                Check(e1.Fields.Single(f=>f.Name=="LifeTime").Float==3f&&e1.Fields.Single(f=>f.NativeObjectOffset==0x418).Raw==15000&&e1.References[0].Id==2102,"actual emitter named and raw fields");
                Check(s1.Fields.Single(f=>f.Name=="LifeTime").Float==3f&&Math.Abs(s1.Fields.Single(f=>f.Name=="SpawnVel").Float!.Value-1.2f)<1e-5&&s1.References[0].Id==85665,"actual shape named emission fields and exact shader reference");
                Check(s1.ShaderBlocks[0].Members.Count==2&&s1.ShaderBlocks[0].Members[0].Blob.Length==21583&&s1.ShaderBlocks[0].Members[0].RawIdentifier.Length==16,"opaque native shader block retained without compiling");
                NativeObjectFrame Changed(NativeObjectFrame f,byte[] bytes)=>f with{RawPayload=bytes,PayloadExtent=f.PayloadExtent with{Length=bytes.Length}};
                Check(SceneParticleReader.Read(Changed(ef,[..ef.RawPayload.ToArray(),0xFF]),cyclo.Revision).UnknownBytes.Span.SequenceEqual(new byte[]{0xFF}),"harmless emitter extension preserved");
                Check(SceneParticleReader.Read(Changed(sf,[..sf.RawPayload.ToArray(),0xAA]),cyclo.Revision).UnknownBytes.Span.SequenceEqual(new byte[]{0xAA}),"harmless shape extension preserved");
                Reject(()=>SceneParticleReader.Read(Changed(ef,ef.RawPayload[..^1].ToArray()),cyclo.Revision),"truncated required emitter fields rejected");Reject(()=>SceneParticleReader.Read(Changed(sf,sf.RawPayload[..^1].ToArray()),cyclo.Revision),"truncated required shape fields rejected");
                var malformed=sf.RawPayload.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(16),uint.MaxValue);Reject(()=>SceneParticleReader.Read(Changed(sf,malformed),cyclo.Revision),"malformed shader count rejected");
                malformed=ef.RawPayload.ToArray();int array=(int)(e1.Fields.Single(f=>f.NativeObjectOffset==0x530).Extent.Offset-ef.PayloadExtent.Offset);System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(array),uint.MaxValue);Reject(()=>SceneParticleReader.Read(Changed(ef,malformed),cyclo.Revision),"malformed emitter array count rejected");
                malformed=sf.RawPayload.ToArray();malformed[12]=29;Reject(()=>SceneParticleReader.Read(Changed(sf,malformed),cyclo.Revision),"unsupported PARTICLE version stays raw");Reject(()=>SceneParticleReader.Read(sf,new("foreign","stamp")),"foreign source rejected");
                var inspector=new SceneComponentInspector(cyclo);var emitterCard=inspector.ReadEntity(ef.Identity);Check(emitterCard.ParticleProfiles.Count==2&&emitterCard.ParticleProfiles[1].Profile.Identity==sf.Identity,"exact selected emitter card includes related shape");
                var duplicate=sf with{Identity=sf.Identity with{MemberPath="duplicate-fixture"}};var ambiguous=new SceneComponentInspector(cyclo with{Objects=[..cyclo.Objects,duplicate]}).ReadEntity(ef.Identity);Check(ambiguous.ParticleProfiles.Count==1&&ambiguous.Diagnostics.Any(d=>d.Contains("Ambiguous")),"ambiguous shape cannot be presented as linked");
                using var catalog=new ActualSectionFixture(snapshot,scenes);view=new SceneView();T Control<T>(string n) where T:FrameworkElement=>(T)view.FindName(n);
                await view.LoadAsync(catalog,token);await view.SelectResourceAsync(cyclo.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486569).Identity,token);var details=Control<TextBox>("ComponentDetails");
                Check(details.Text.Contains("Selected particle emitter")&&details.Text.Contains("PARTICLE v28")&&details.Text.Contains("SpawnVel")&&details.Text.Contains("Opaque shader block"),"actual selected emitter displays exact shape values/read-only shader metadata");
                await view.SelectResourceAsync(cyclo.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486573).Identity,token);Check(details.Text.Contains("PEMITINS")&&details.Text.Contains("Exact Particle reference (emitter)")&&details.Text.Contains("PARTICLE v28"),"existing emitter instance resolves exact emitter and shape from same local directory");
                // Independent local inspector positive; only the already-qualified two pairs are interpreted.
                var instanceNode=cyclo.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486573).Identity;
                var instanceCard=inspector.ReadNode(instanceNode).Single(c=>c.NativeType==2220);
                var instanceFrame=cyclo.Objects.Single(f=>f.Identity==instanceCard.Identity);
                var instanceRef=instanceCard.References.Single(x=>x.Field=="Particle");
                Check(instanceRef.Reference?.ResourceType==2019&&instanceRef.Resolution.Status==ReferenceStatus.Unique,"actual CYCLO PEMITINS exact local emitter reference");
                var instanceEntity=new SceneEntityReader();Check(instanceEntity.TryRead(instanceFrame,out var actualEntity,out _)&&actualEntity is not null,"actual PEMITINS ENTITY v7 base");
                byte[] instanceBytes=instanceFrame.RawPayload.ToArray();
                async Task<(SceneNativeSchemaProfile Profile,bool Called,SceneParticleInstancePrefix? Link)> Prefix(byte[] bytes,bool inspect=true,uint type=2220)
                {
                    bool called=false;SceneParticleInstancePrefix? link=null;
                    var result=await SceneNativeSchemaRegistry.ReadPrefixAsync(type,0,bytes.Length,(offset,length,ct)=>Task.FromResult(bytes.AsSpan((int)offset,length).ToArray()),token,
                        inspect?x=>{called=true;link=x;}:null);
                    return(result,called,link);
                }
                var prefix=await Prefix(instanceBytes);Check(prefix.Called&&prefix.Link is {NodeType:2002,NodeId:486573,EmitterType:2019} exact&&
                    exact.EmitterId.ToString(System.Globalization.CultureInfo.InvariantCulture)==instanceRef.Reference!.Id,"streamed PEMITINS pair independently agrees with local inspector");
                var extended=await Prefix([..instanceBytes,0xAA,0xBB]);Check(extended.Link==prefix.Link&&extended.Profile.Key==prefix.Profile.Key,"opaque instance suffix harmless and uninterpreted");
                int body=actualEntity!.NextClassOffset+12;var truncated=await Prefix(instanceBytes[..(body+7)]);
                Check(truncated.Called&&truncated.Link is null&&truncated.Profile.Key==prefix.Profile.Key,"truncated optional instance link leaves exact class prefix but no link");
                var wrong=instanceBytes.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wrong.AsSpan(body-4),2);
                Check(!(await Prefix(wrong)).Called&&!(await Prefix(instanceBytes,type:2221)).Called,"wrong class or version never interpreted as instance");
                var skipped=await Prefix(instanceBytes,false);Check(!skipped.Called&&skipped.Profile.Key==prefix.Profile.Key,"optional prefix capture skipped without changing existing schema");
                var actualLink=prefix.Link!;var instancePairs=cyclo.Objects.GroupBy(f=>(f.NativeType,f.NativeId)).ToDictionary(g=>g.Key,g=>g.Count());
                var instancePositions=cyclo.Objects.Select((f,i)=>(f,i)).GroupBy(x=>(x.f.NativeType,x.f.NativeId)).ToDictionary(g=>g.Key,g=>g.First().i);
                var classified=SceneParticleIndex.ClassifyInstance(cyclo.SourceContainer,instanceFrame.NativeId,actualLink,instancePairs,instancePositions);
                Check(classified.UniqueSource&&classified.Node.Target==instanceNode&&classified.Emitter.Target==instanceRef.Resolution.Candidates.Single(),"exact source, NODE and emitter identity triad");
                var alternate=SceneParticleIndex.ClassifyInstance(cyclo.SourceContainer with{Ordinal=61016},instanceFrame.NativeId,actualLink,instancePairs,instancePositions);
                Check(alternate.Emitter.Target!=classified.Emitter.Target&&alternate.Node.Target!=classified.Node.Target,"same numeric pairs in another container do not share identity");
                var duplicateCounts=new Dictionary<(uint,uint),int>(instancePairs){[(2220,instanceFrame.NativeId)]=2,[(2019,actualLink.EmitterId)]=2};
                var duplicated=SceneParticleIndex.ClassifyInstance(cyclo.SourceContainer,instanceFrame.NativeId,actualLink,duplicateCounts,instancePositions);
                Check(!duplicated.UniqueSource&&duplicated.Emitter.Status==ReferenceStatus.Ambiguous&&duplicated.Emitter.Target is null,"duplicate instance/emitter cannot contribute exact aggregate");
                var badNode=SceneParticleIndex.ClassifyInstance(cyclo.SourceContainer,instanceFrame.NativeId,actualLink with{NodeId=uint.MaxValue},instancePairs,instancePositions);
                var badEmitter=SceneParticleIndex.ClassifyInstance(cyclo.SourceContainer,instanceFrame.NativeId,actualLink with{EmitterType=2020},instancePairs,instancePositions);
                Check(badNode.Emitter.Target==classified.Emitter.Target&&badNode.Node.Status==ReferenceStatus.Missing&&badEmitter.Emitter.Target is null,"missing NODE and wrong emitter type remain distinct unresolved links");
                var globalBudget=new AssetMemoryBudget(512L*1024*1024);view.LinkedScriptBudgetProvider=()=>globalBudget;
                var globalRows=Control<ListBox>("ParticleIndexRows");var search=Control<TextBox>("ParticleIndexSearch");var range=Control<TextBlock>("ParticleIndexRange");var globalStatus=Control<TextBlock>("ParticleIndexStatus");var globalDetails=Control<TextBox>("ParticleIndexDetails");
                var open=Control<Button>("OpenParticleEmitterButton");var next=Control<Button>("ParticleNextButton");
                Check(view.CurrentParticleIndex is null&&globalRows.Items.Count==0&&!open.IsEnabled,"global browser starts empty on demand");
                using(var stopped=new CancellationTokenSource()){stopped.Cancel();await view.ReadGlobalParticleIndexAsync(stopped.Token);Check(view.CurrentParticleIndex is null&&globalBudget.UsedBytes==0,"pre-cancel does not retain partial index");}
                bool active=false;view.ActivityProgressChanged+=(_,p)=>active|=p.IsActive&&p.Stage=="Finding scene components";
                await view.ReadGlobalParticleIndexAsync(token);
                var index=view.CurrentParticleIndex??throw new InvalidOperationException("Global particle index unavailable: "+globalStatus.Text);
                Check(active&&!view.ActivityProgress.IsActive&&index.ParticleRows.Count==240&&index.ParticleCoverage?.QualifiedShapes==112&&index.ParticleCoverage.Sections==42&&index.CameraCoverage?.Qualified==217&&index.LightCoverage?.Rows.Sum(r=>r.Qualified)==7591&&index.LightCameraRows.Count==7808,"one actual bounded global discovery of all exact emitter, camera and light definitions");
                Check(globalRows.Items.Count==32&&range.Text=="1-32 / 240"&&globalStatus.Text.Contains("23,331")&&globalStatus.Text.Contains("exact stored emitter links"),"paged list and separate class-prefix count");
                var links=index.ParticleInstanceCoverage??throw new InvalidOperationException("Instance aggregate unavailable");
                Console.WriteLine($"INSTANCE PREFIXES {links.Prefixes} sampled={links.Sampled} emitter={links.ExactEmitterReferences} node={links.ExactNodeReferences} absent={links.AbsentEmitter} unresolved={links.Other} unavailable={links.Truncated} skipped={links.Skipped} physical={index.PhysicalBytesRead} peak={globalBudget.PeakBytes}");
                Check(links.Prefixes==23331&&links.Sampled>0&&links.Sampled<=links.Prefixes&&links.ExactEmitterReferences+links.AbsentEmitter+links.Other+links.Truncated==links.Sampled&&
                    links.ExactNodeReferences<=links.ExactEmitterReferences&&index.ParticleRows.Sum(r=>r.Instances?.ExactEmitterReferences??0)==links.ExactEmitterReferences&&
                    index.ParticleRows.Sum(r=>r.Instances?.ExactNodeReferences??0)==links.ExactNodeReferences&&index.PhysicalBytesRead<=128L*1024*1024,"global compact instance ledger reconciles exactly without dropping definitions");
                // Independently count the four pre-existing loaded section documents with exact local inspector references.
                foreach(var loaded in scenes)
                {
                    var doc=loaded.Result.Value!;var localCounts=new Dictionary<ResourceIdentity,(int Emitter,int Node)>();
                    var localPairs=doc.Objects.GroupBy(x=>(x.NativeType,x.NativeId)).ToDictionary(g=>g.Key,g=>g.ToArray());
                    var exactEmitters=doc.Objects.Where(x=>x.NativeType==2019&&localPairs[(2019,x.NativeId)].Length==1)
                        .ToDictionary(x=>x.NativeId,x=>SceneParticleReader.Read(x,doc.Revision,token).Identity);
                    foreach(var f in doc.Objects.Where(f=>f.NativeType==2220))
                    {
                        token.ThrowIfCancellationRequested();
                        if(localPairs[(2220,f.NativeId)].Length!=1||!instanceEntity.TryRead(f,out var entity,out _,token)||entity is null||entity.ClassCount!=4)continue;
                        int at=entity.NextClassOffset;var raw=f.RawPayload;
                        if(at>raw.Length-20||!raw.Span.Slice(at,8).SequenceEqual("PEMITINS"u8)||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[(at+8)..])!=1)continue;
                        uint type=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[(at+12)..]),id=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[(at+16)..]);
                        if(type!=2019||!exactEmitters.TryGetValue(id,out var target))continue;
                        bool localNode=entity.Node is {ResourceType:2002} node&&uint.TryParse(node.Id,out uint nodeId)&&localPairs.GetValueOrDefault((2002u,nodeId)) is {Length:1};
                        var tally=localCounts.GetValueOrDefault(target);localCounts[target]=(tally.Emitter+1,tally.Node+(localNode?1:0));
                    }
                    var localRows=index.ParticleRows.Where(r=>r.SceneOrdinal==doc.SourceContainer.Ordinal).ToArray();
                    Check(localRows.All(r=>r.Instances is {Complete:true} sum&&sum.ExactEmitterReferences==localCounts.GetValueOrDefault(r.Emitter.Identity).Emitter&&sum.ExactNodeReferences==localCounts.GetValueOrDefault(r.Emitter.Identity).Node),"actual local inspector cross-check scene "+doc.SourceContainer.Ordinal);
                }
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(range.Text=="33-64 / 240","next page changes list without scanning");
                search.Text="#64905";Check(globalRows.Items.Count==4&&range.Text=="1-4 / 4","filter exact scene scope");
                globalRows.SelectedItem=globalRows.Items.Cast<object>().Single(r=>r.GetType().GetProperty("Label")!.GetValue(r)!.ToString()!.Contains("Emitter 8574"));
                Check(open.IsEnabled&&globalDetails.Text.Contains("Shape LifeTime: 3")&&globalDetails.Text.Contains("SpawnVel")&&globalDetails.Text.Contains("Shader: 2133/85665 (Unique)")&&globalDetails.Text.Contains("Stored instance references in this scene:")&&globalDetails.Text.Contains("Not active spawned particles"),"selected real emitter/shape/shader compact stored fields");
                await view.OpenSelectedParticleEmitterAsync(token);Check(view.SelectedIdentity==cyclo.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486569).Identity&&details.Text.Contains("Selected particle emitter")&&view.CurrentRenderSnapshot is null,"open exact emitter validates actual section and selects node without rendering");
                search.Text="#61016";globalRows.SelectedItem=globalRows.Items.Cast<object>().Single(r=>r.GetType().GetProperty("Label")!.GetValue(r)!.ToString()!.Contains("Emitter 8300"));
                await view.OpenSelectedParticleEmitterAsync(token);
                Check(view.SelectedIdentity==index.ParticleRows.Single(r=>r.SceneOrdinal==61016&&r.Emitter.NativeId==8300).Emitter.Node!.Target&&ReferenceEquals(index,view.CurrentParticleIndex)&&view.CurrentRenderSnapshot is null,"independent scene navigation preserves global index, no geometry loaded");
                var indexed=index.ParticleRows.Single(r=>r.SceneOrdinal==64905&&r.Emitter.NativeId==8574);
                Check(SceneParticleIndex.CanOpen(indexed,scenes[0],cyclo.Revision)&&!SceneParticleIndex.CanOpen(indexed,scenes[1],cyclo.Revision),"exact source navigation rejects foreign scene");
                Check(!SceneParticleIndex.CanOpen(indexed,scenes[0],new("foreign","stamp")),"stale revision navigation rejected");
                Check(!SceneParticleIndex.CanOpen(indexed with{Emitter=indexed.Emitter with{UniqueSource=false}},scenes[0],cyclo.Revision),"duplicate emitter pair disables navigation");
                var counts=new Dictionary<(uint,uint),int>{{(2002,10),2},{(2002,11),1}};var positions=new Dictionary<(uint,uint),int>{{(2002,10),0},{(2002,11),1}};
                var sceneIdentity=cyclo.SourceContainer;
                Check(SceneParticleIndex.Resolve(sceneIdentity,2002,10,2002,counts,positions).Status==ReferenceStatus.Ambiguous&&
                    SceneParticleIndex.Resolve(sceneIdentity,2002,12,2002,counts,positions).Status==ReferenceStatus.Missing&&
                    SceneParticleIndex.Resolve(sceneIdentity,2019,11,2002,counts,positions).Target is null,"ambiguous missing and wrong typed references do not acquire ownership");
                var shapeSummary=indexed.Shape!;var foreign=shapeSummary with{Identity=shapeSummary.Identity with{Ordinal=61016}};
                Check(SceneParticleIndex.Join([indexed.Emitter,foreign]).Single().Shape is null,"foreign shape remains unavailable");
                Reject(()=>SceneParticleIndex.Join(Enumerable.Repeat(indexed.Emitter,SceneParticleIndex.MaximumFrames+1).ToArray()),"compact frame cap refuses silent truncation");
                await view.ReadGlobalParticleIndexAsync(token);
                Check(ReferenceEquals(index,view.CurrentComponentIndex),"explicit repeat request reuses same revision index");
                var classChoice=Control<ComboBox>("ComponentClassFilter");
                var expectedCounts=new[]{8048,240,217,3567,1364,54,2606};
                search.Text="";
                for(int classIndex=0;classIndex<expectedCounts.Length;classIndex++)
                {
                    classChoice.SelectedIndex=classIndex;
                    Check(range.Text==$"1-32 / {expectedCounts[classIndex]}"&&ReferenceEquals(index,view.CurrentComponentIndex),
                        $"class filter {classIndex} exact count without second scan");
                }
                classChoice.SelectedIndex=2;search.Text="#64905";
                var indexedCamera=index.LightCameraRows.First(r=>r.NativeType==2007&&r.SceneOrdinal==64905&&r.CanNavigate);
                globalRows.SelectedItem=globalRows.Items.Cast<object>().Single(r=>r.GetType().GetProperty("Label")!.GetValue(r)!.ToString()!.Contains($"Camera {indexedCamera.NativeId}"));
                Check(open.IsEnabled&&globalDetails.Text.Contains("FieldOfView")&&globalDetails.Text.Contains("raw 0x")&&globalDetails.Text.Contains("camera motion not inferred"),"real stored camera optics and raw units");
                await view.OpenSelectedParticleEmitterAsync(token);
                Check(view.SelectedIdentity==indexedCamera.Node!.Target&&details.Text.Contains("Stored CAMERA v20")&&view.CurrentRenderSnapshot is null,"camera opens exact local node without geometry");
                classChoice.SelectedIndex=3;search.Text="#61016";
                var indexedLight=index.LightCameraRows.First(r=>r.NativeType==2048&&r.SceneOrdinal==61016&&r.CanNavigate);
                // A filtered scene can have more than one page. Select an exact indexed ID via search within the class.
                search.Text=$"Spot light {indexedLight.NativeId}";
                globalRows.SelectedItem=globalRows.Items.Cast<object>().Single(r=>r.GetType().GetProperty("Label")!.GetValue(r)!.ToString()!.Contains($"(#61016) | Spot light {indexedLight.NativeId}"));
                Check(open.IsEnabled&&globalDetails.Text.Contains("Intensity")&&globalDetails.Text.Contains("Radius")&&globalDetails.Text.Contains("Stored associated reference"),"real stored light name, field values and conditional reference");
                await view.OpenSelectedParticleEmitterAsync(token);
                Check(view.SelectedIdentity==indexedLight.Node!.Target&&details.Text.Contains("Stored light")&&ReferenceEquals(index,view.CurrentComponentIndex)&&view.CurrentRenderSnapshot is null,"independent actual light opens exact component without geometry or rescan");
                Check(SceneStoredComponentIndex.CanOpen(indexedCamera,scenes[0],cyclo.Revision)&&!SceneStoredComponentIndex.CanOpen(indexedCamera,scenes[1],cyclo.Revision)&&
                    !SceneStoredComponentIndex.CanOpen(indexedCamera,scenes[0],new("foreign","stamp")),"camera exact source and stale/foreign rejection");
                Check(!SceneStoredComponentIndex.CanOpen(indexedLight with{UniqueSource=false},scenes[1],cyclo.Revision)&&
                    !SceneStoredComponentIndex.CanOpen(indexedLight with{Node=indexedLight.Node! with{Status=ReferenceStatus.Ambiguous,Target=null}},scenes[1],cyclo.Revision),"light duplicate/ambiguous node blocks navigation");
                Check(!SceneStoredComponentIndex.CanOpen(indexedLight with{Fields=[]},scenes[1],cyclo.Revision),"modified stored-field metadata cannot open as exact row");
                Reject(()=>SceneStoredComponentIndex.CheckCaps(1,SceneStoredComponentIndex.MaximumLights+1,1,0),"light family cap refuses silent truncation");
                Reject(()=>SceneStoredComponentIndex.CheckCaps(1,1,SceneStoredComponentIndex.MaximumCameras+1,0),"camera family cap refuses silent truncation");
                Reject(()=>SceneStoredComponentIndex.CheckCaps(4096,8192,1,0),"combined frame cap refuses silent truncation");
                Reject(()=>SceneStoredComponentIndex.CheckCaps(1,1,1,SceneStoredComponentIndex.MaximumNameCharacters+1),"combined name cap refuses silent truncation");
                classChoice.SelectedIndex=1;search.Text="definitely-no-match";Check(globalRows.Items.Count==0&&!open.IsEnabled&&range.Text=="0-0 / 0","empty particle filter not truncated or stale");
                await view.UnloadAsync();Check(details.Text==""&&view.CurrentParticleIndex is null&&globalRows.Items.Count==0&&globalBudget.UsedBytes==0,"unload clears particle details and releases compact index");Console.WriteLine($"Particle schema checks: {passed}");exit=0;
            }catch(Exception e){Console.Error.WriteLine(e);}finally{if(view is not null)await view.DisposeAsync();app.Shutdown(exit);}
        });app.Run();return exit;
    }
    private static async Task<SceneLoadedSection> ReadSection(ArchiveSnapshot snapshot,int ordinal,CancellationToken token)
    {
        var raw=await new SegsContainerReader().ReadAsync(snapshot,snapshot.Records[ordinal],new(16*1024*1024,64*1024*1024),token);
        var directory=new NativeObjectDirectoryLoader().Read(raw,token);
        var result=new SceneSectionReader().Read(directory,token);
        var section=result.Value ?? throw new InvalidDataException("Actual scene unavailable");
        var resolver=new NativeReferenceResolver(directory.Value!);
        var associations=new Dictionary<ResourceIdentity,List<SceneEntityRecord>>();
        foreach(var e in section.Entities)
        {
            if(e.Node is null || resolver.Resolve(e.Node) is not { Status:ReferenceStatus.Unique,Candidates.Count:1 } r)continue;
            if(!associations.TryGetValue(r.Candidates[0],out var list))associations.Add(r.Candidates[0],list=[]);
            list.Add(e);
        }
        var descriptor=new AssetDescriptor(section.Identity,section.Revision,SceneCatalogSession.AssetFamily,ordinal==64905?"FUN_FAIR_CYCLO":ordinal==61016?"FUN_FAIR_OUTSIDE":$"Scene {ordinal}",null,
            AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Json,[],result.Extents);
        return new(descriptor,result,new Dictionary<ResourceIdentity,IReadOnlyList<NameEvidence>>(),
            associations.ToDictionary(kv=>kv.Key,kv=>(IReadOnlyList<SceneEntityRecord>)kv.Value.AsReadOnly()),
            new Dictionary<ResourceIdentity,IReadOnlyList<AssetRelationship>>());
    }

    private sealed class ActualSectionFixture(ArchiveSnapshot snapshot,IReadOnlyList<SceneLoadedSection> sections):ISceneCatalogSession,IDisposable
    {
        public ArchiveSnapshot Snapshot=>snapshot;
        public SourceRevision Revision=>sections[0].Result.Revision;
        public SceneDiscoveryProgress Progress=>new(false,sections.Count,sections.Count,sections.Count,false);
        public event EventHandler? Updated{add{} remove{}}
        public Task DiscoverMoreAsync(CancellationToken token=default)=>Task.CompletedTask;
        public Task<SceneCatalogPage> QueryAsync(string? search=null,long offset=0,int limit=100,CancellationToken token=default)=>Task.FromResult(new SceneCatalogPage(sections.Select(s=>s.Descriptor).ToArray(),sections.Count,0));
        public Task<SceneLoadedSection> LoadAsync(ResourceIdentity identity,CancellationToken token=default){token.ThrowIfCancellationRequested();return Task.FromResult(sections.Single(s=>s.Result.Value!.SourceContainer.Ordinal==identity.Ordinal));}
        public Task RevalidateAsync(SceneLoadedSection value,CancellationToken token=default)=>Task.CompletedTask;
        public Task ExportMetadataAsync(SceneLoadedSection value,string destination,CancellationToken token=default)=>throw new NotSupportedException();
        public void CancelDiscovery(){}public void Dispose(){}public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
