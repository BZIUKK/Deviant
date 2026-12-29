using System.IO;
using System.Numerics;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

internal static class OccurrenceChecks
{
    public static async Task<int> Run(string[] args)
    {
        int passed=0;
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);passed++;}
        void Reject(Action action,string label){try{action();throw new Exception("Invalid evidence accepted: "+label);}catch(InvalidDataException){Check(true,label);}}
        try
        {
            var rev=new SourceRevision("test","pinned");ResourceIdentity scene=new("test",1),catalog=new("test",20),other=new("test",21),companion=new("test",30);
            ResourceIdentity root0=new("test",1,"entity0"),root1=new("test",1,"entity1"),leaf=new("test",30,"entity2"),node=new("test",30,"node");
            var extent=new DecodedExtent(companion,0,8);var table=new SourceExtent("fixture",10,20,"test");
            SceneCatalogOccurrence Make(ResourceIdentity key)=>new(scene,rev,3,catalog,companion,node,[key,leaf],Matrix4x4.CreateTranslation(2,3,4),extent,extent,table);
            var a=Make(root0);var b=Make(root1);
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a],false) is {Multiplicity:SceneCatalogOccurrenceMultiplicity.One,ScopeComplete:false},"one exact typed candidate remains incomplete");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,other,[a],true) is {Multiplicity:SceneCatalogOccurrenceMultiplicity.Zero,ScopeComplete:true},"same typed ID different archive ordinal not a candidate");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,4,catalog,[a],true).Multiplicity==SceneCatalogOccurrenceMultiplicity.Zero,"same archive identity different typed ID not a candidate");
            Check(SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a,b],true).Multiplicity==SceneCatalogOccurrenceMultiplicity.Multiple,"same leaf and catalog under distinct exact parent paths are two occurrences");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a,a],false),"duplicate exact path not a second occurrence");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{Revision=rev with{PhysicalSourceStamp="stale"}}],false),"stale revision refusal");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{SceneOwner=new("test",2)}],false),"foreign scene owner refusal");
            Reject(()=>SceneCatalogOccurrenceLedger.Match(scene,rev,3,catalog,[a with{World=Matrix4x4.CreateTranslation(float.NaN,0,0)}],false),"nonfinite stored transform refusal");
            Check(SceneCatalogOccurrenceLedger.TryCompose(Matrix4x4.CreateTranslation(1,0,0),Matrix4x4.CreateScale(2)*Matrix4x4.CreateTranslation(3,4,5),out var composed)&&composed.Translation==new Vector3(5,4,5),"exact row-vector nested transform composition");
            Check(!SceneCatalogOccurrenceLedger.TryCompose(Matrix4x4.CreateScale(float.MaxValue),Matrix4x4.CreateScale(2),out _),"finite inputs with overflowed composition refused");
            var perspective=Matrix4x4.Identity;perspective.M14=1;Check(!SceneCatalogOccurrenceLedger.TryCompose(perspective,Matrix4x4.Identity,out _),"non-affine placement refused");
            if(args.Length==0){Console.WriteLine($"PASS {passed} pure occurrence checks");return 0;}
            var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var token=timeout.Token;
            foreach(var (ordinal,placedId,placedOrdinal,registryId,registryOrdinal) in new[]{(64905,2666,64906,2667,64904),(61016,1068,61017,1071,61015)})
            {
                var raw=await new SegsContainerReader().ReadAsync(snapshot,snapshot.Records[ordinal],new(16*1024*1024,64*1024*1024),token);
                var decode=new NativeObjectDirectoryLoader().Read(raw,token);var directory=decode.Value??throw new InvalidDataException("Actual directory unavailable");
                var section=new SceneSectionReader().Read(decode,token).Value??throw new InvalidDataException("Actual scene unavailable");
                var budget=new AssetMemoryBudget(512L*1024*1024);
                using(var ledger=new SceneCatalogOccurrenceLedger(section.SourceContainer,section.Revision,budget))
                {
                    try{await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:new CancellationToken(true));throw new Exception("Cancellation ignored");}
                    catch(OperationCanceledException){Check(budget.UsedBytes==0&&ledger.Occurrences.Count==0,"actual precancel leaves empty ledger");}
                    await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:token);
                    var exact=ledger.Find((uint)placedId,new(snapshot.IndexContentId,placedOrdinal));
                    var registry=ledger.Find((uint)registryId,new(snapshot.IndexContentId,registryOrdinal));
                    Console.WriteLine($"Actual {ordinal}: {ledger.Occurrences.Count} placed catalog candidates, {ledger.Unresolved} unresolved, placed {exact.Multiplicity}, registry {registry.Multiplicity}, complete={ledger.ScopeComplete}");
                    Check(exact.Multiplicity==SceneCatalogOccurrenceMultiplicity.One&&!exact.ScopeComplete&&exact.Candidates[0].InstancePath.Count==1,"actual exact placed catalog candidate, nested bodies not assumed");
                    Check(registry.Multiplicity==SceneCatalogOccurrenceMultiplicity.Zero&&!registry.ScopeComplete,"actual registry root catalog not the named placed instance; unknown nested scope");
                    Check(exact.Candidates[0].Node.Ordinal==ordinal&&exact.Candidates[0].Node.MemberPath is not null&&budget.UsedBytes>0,"actual node and budgeted candidate provenance retained");
                    try{await ledger.ObserveAsync(snapshot,directory,decode.Extents,token:token);throw new Exception("Duplicate admitted");}catch(InvalidDataException){Check(true,"actual duplicate root scope refusal");}
                }
                Check(budget.UsedBytes==0,"actual occurrence ledger released");
            }
            Console.WriteLine($"PASS {passed} occurrence checks");return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
