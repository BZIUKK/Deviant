"""Bounded explicit-PID, passive type4640 registry census; no active actor or playback claim."""
import argparse,json,time
from pathlib import Path
from capture import live, EXE_SHA, INDEX_SHA, MAX_BUCKETS, MAX_HANDLES, Unqualified, require
from scene_manifest import integer, sha, holder, load, QUALIFICATION
from harvest import write_new

DECLARATION = "archetype-declared primary catalog/database"
MANIFEST = "archetype-declared primary catalog/database lineages only; independently verify archived records"
MAX_PARTITIONS = 64
MAX_SECONDS = 180

def provenance(receipt):
    require(receipt.get("qualification")==QUALIFICATION and receipt.get("executableSha256")==EXE_SHA
            and receipt.get("indexSha256")==INDEX_SHA and receipt.get("archetypeRegistryOnly") is True
            and type(receipt.get("catalogLineage")) is bool and receipt.get("activeStateOnly") is False
            and receipt.get("databaseRegistryOnly") is False
            and all(receipt.get(k) is False for k in ("archiveLineageVerified","characterModelVerified","playbackVerified","observedActiveCharacter"))
            and receipt.get("ownerLimit") is None and receipt.get("ownerId") is None,
            "foreign or unsupported archetype provenance")
    topology=receipt.get("registryTopologySha256")
    require(sha(topology),"invalid archetype topology fingerprint")
    return (integer(receipt,"pid",1,0xffffffff),integer(receipt,"processStartTimeFileTime",1,0xffffffffffffffff),
            integer(receipt,"moduleBase",0x10000,0x7fffffffffff),integer(receipt,"registryBucketCount",1,MAX_BUCKETS),topology,receipt["catalogLineage"])

def manifest(partitions):
    require(0<len(partitions)<=MAX_PARTITIONS,"partition receipt count outside cap")
    stamp=provenance(partitions[0]);n=stamp[3]
    covered=set();ids=set();ptrs=set();tuples={};declarations={};unresolved=0;declared=0
    for receipt in partitions:
        require(provenance(receipt)==stamp,"foreign process or changed registry topology")
        start=integer(receipt,"bucketStart",0,n-1);length=integer(receipt,"bucketCount",1,n-start)
        buckets=set(range(start,start+length))
        require(not buckets&covered,"overlapping archetype partitions")
        covered.update(buckets)
        rows=receipt.get("rows")
        require(isinstance(rows,list) and len(rows)<=MAX_HANDLES,"invalid archetype rows")
        for row in rows:
            require(isinstance(row,dict) and isinstance(row.get("archetype"),dict),"invalid archetype row")
            owner=row["archetype"]
            require(owner.get("type")==4640,"foreign archetype type")
            oid=integer(owner,"id",0,0xffffffff);ptr=integer(owner,"handle",0x10000,0x7fffffffffff)
            require(ptr%8==0 and oid not in ids and ptr not in ptrs and (oid&0x7fffffff)%n in buckets,
                    "duplicate or foreign archetype owner")
            ids.add(oid);ptrs.add(ptr)
            if row.get("status")!=DECLARATION:
                require(row.get("status") in ("unloaded archetype","unresolved archetype declaration"),"unknown archetype status")
                unresolved+=1;continue
            declared+=1
            cat,db,graph=(holder(row,k,t) for k,t in (("catalog",3),("database",4234),("graph",15000)))
            require(row.get("graphReference")==[15000,graph[1]] and row.get("groupReference")==[4241,db[1]],"foreign archetype graph pair")
            declarations.setdefault((cat[1],db[1],graph[1]),[]).append(oid)
            lineage=row.get("catalogSkeletonLineage")
            if lineage is None:continue
            require(isinstance(lineage,dict) and "sameRuntimeSkeletonHandle" in lineage and lineage["sameRuntimeSkeletonHandle"] is None,
                    "archetype lineage must not claim same active skeleton")
            rig=holder(lineage,"skeleton",2013)
            if lineage.get("container") is None:continue # independent archive qualifier currently needs explicit type29 companion.
            container=holder(lineage,"container",29)
            t=(cat[1],db[1],graph[1],rig[1],container[1],integer(lineage,"catalogEntry",0,1023),integer(lineage,"containerChild",0,4095))
            tuples.setdefault(t,[]).append(oid)
    # Different exact source candidates are retained for archive-side conflict isolation.
    fields=("catalogId","databaseId","graphId","sourceSkeletonId","containerId","catalogEntry","containerChild")
    return {"qualification":MANIFEST,"executableSha256":EXE_SHA,"indexSha256":INDEX_SHA,
            "archiveLineageVerified":False,"playbackVerified":False,"observedActiveCharacter":False,
            "allBucketsVisited":len(covered)==n,"missingBuckets":sorted(set(range(n))-covered),
            "archetypeOwnerCount":len(ids),"declaredOwnerCount":declared,"unresolvedOwnerCount":unresolved,
            "declaredCatalogGraphs":[{"catalogId":t[0],"databaseId":t[1],"graphId":t[2],"archetypeIds":sorted(declarations[t])} for t in sorted(declarations)],
            "qualifiedArchetypeLineages":[dict(zip(fields,t)) for t in sorted(tuples)],
            "declarationSources":[{"lineage":dict(zip(fields,t)),"archetypeIds":sorted(tuples[t])} for t in sorted(tuples)]}

def harvest(capture,out,seconds=MAX_SECONDS):
    require(1<=seconds<=MAX_SECONDS,"archetype harvest deadline outside cap")
    deadline=time.monotonic()+seconds
    partitions=[];paths=[];failures=[]
    def scan(start,count):
        if time.monotonic()>=deadline or len(partitions)>=MAX_PARTITIONS:
            failures.append({"bucketStart":start,"bucketCount":count,"diagnostic":"archetype harvest cap exhausted"});return
        try:receipt=capture(bucket_start=start,bucket_count=count,archetype_registry=True,catalog_lineage=False)
        except (Unqualified,OSError) as error:
            if count>1 and "read count/deadline exhausted" in str(error):
                split=count//2;scan(start,split);scan(start+split,count-split);return
            failures.append({"bucketStart":start,"bucketCount":count,"diagnostic":str(error)});return
        path=write_new(out/f"archetype-{start}-{count}.json",receipt)
        manifest(partitions+[receipt]);partitions.append(receipt);paths.append(path)
    scan(0,1)
    require(partitions,"first archetype bucket unqualified; stop: "+(failures[0]["diagnostic"] if failures else "no receipt"))
    n=partitions[0]["registryBucketCount"]
    for start in range(1,n,4):
        if time.monotonic()>=deadline or len(partitions)>=MAX_PARTITIONS:break
        scan(start,min(4,n-start))
    result=manifest(partitions)
    result.update(partitionReceiptSha256=[load(p)[1] for p in paths],captureFailures=failures,
                  elapsedSeconds=round(seconds-(deadline-time.monotonic()),3))
    write_new(out/"archetype-manifest.json",result)
    return result

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("--pid",type=int,required=True)
    p.add_argument("--game-root",type=Path,required=True);p.add_argument("--out",type=Path,required=True)
    p.add_argument("--approved-quiet-session",action="store_true",required=True)
    a=p.parse_args()
    try:
        require(a.pid>0,"invalid PID")
        root=a.game_root.resolve(strict=True);out=a.out.resolve()
        require(not out.is_relative_to(root),"output must be outside game source")
        out.mkdir(parents=True,exist_ok=False)
        r=harvest(lambda **kw:live(a.pid,root,**kw),out)
        print(json.dumps({k:v for k,v in r.items() if k not in ("qualifiedArchetypeLineages","declarationSources","declaredCatalogGraphs")},indent=2))
        print(f"Distinct declaration tuples: {len(r['declaredCatalogGraphs'])}; archive proof pending.")
    except (Unqualified,OSError) as error:p.exit(1,f"Unqualified: {error}\n")
