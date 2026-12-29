"""Harvest a bounded existing quiet/paused DBH scene: disjoint registry buckets,
one exact source-lineage capture per distinct catalog/database/graph tuple.
Does not launch, resume, inject into, write to or automate the game.
"""
import argparse
import json
import time
from pathlib import Path
from capture import live, Unqualified, require
from scene_manifest import plan, qualify_lineages, load

MAX_PARTITIONS=64
MAX_LINEAGES=64
MAX_SECONDS=180


def write_new(path,value):
    with path.open('x',encoding='utf-8') as stream: json.dump(value,stream,indent=2)
    return path


def harvest(capture,out,partition_size=4,max_lineages=MAX_LINEAGES,seconds=MAX_SECONDS):
    require(1<=partition_size<=16 and 1<=max_lineages<=MAX_LINEAGES and 1<=seconds<=MAX_SECONDS,"harvest cap outside bounds")
    deadline=time.monotonic()+seconds
    partitions, partition_paths, lineages, lineage_paths, failures=[],[],[],[],[]
    def left(): return time.monotonic()<deadline
    def scan(start,count):
        if not left() or len(partitions)>=MAX_PARTITIONS:
            failures.append({'bucketStart':start,'bucketCount':count,'diagnostic':'Harvest time/partition budget exhausted'});return
        try:
            receipt=capture(bucket_start=start,bucket_count=count,active_state=True)
        except (Unqualified,OSError) as error:
            if count>1 and 'read count/deadline exhausted' in str(error):
                split=count//2;scan(start,split);scan(start+split,count-split);return
            failures.append({'bucketStart':start,'bucketCount':count,'diagnostic':str(error)});return
        path=write_new(out/f'partition-{start}-{count}.json',receipt)
        # Reject mismatched process/topology or overlapping data, retaining raw receipt for diagnosis.
        plan(partitions+[receipt]);partitions.append(receipt);partition_paths.append(path)
    scan(0,1)
    require(partitions,"First exact bucket not qualified; scene harvest stopped")
    n=partitions[0]['registryBucketCount']
    for start in range(1,n,partition_size):
        count=min(partition_size,n-start)
        if not left() or len(partitions)>=MAX_PARTITIONS:
            failures.append({'bucketStart':start,'bucketCount':n-start,'diagnostic':'Harvest time/partition budget exhausted'});break
        scan(start,count)
    planned=plan(partitions)
    for target in planned['representatives'][:max_lineages]:
        if not left(): break
        oid=target['ownerId']
        try:
            receipt=capture(owner_id=oid,catalog_lineage=True,active_state=True)
            path=write_new(out/f'lineage-{oid}.json',receipt)
            qualify_lineages(partitions,lineages+[receipt]);lineages.append(receipt);lineage_paths.append(path)
        except (Unqualified,OSError) as error:
            failures.append({'ownerId':oid,'diagnostic':str(error)})
    result=qualify_lineages(partitions,lineages)
    result.update(partitionReceiptSha256=[load(p)[1] for p in partition_paths],lineageReceiptSha256=[load(p)[1] for p in lineage_paths],
                  captureFailures=failures,elapsedSeconds=round(seconds-(deadline-time.monotonic()),3))
    write_new(out/'manifest.json',result)
    return result


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pid',type=int,required=True)
    parser.add_argument('--game-root',type=Path,required=True)
    parser.add_argument('--out',type=Path,required=True)
    parser.add_argument('--approved-quiet-session',action='store_true',required=True)
    args=parser.parse_args()
    try:
        require(args.pid>0,'invalid PID')
        root=args.game_root.resolve(strict=True);out=args.out.resolve()
        require(not out.is_relative_to(root),'output must be outside game source')
        out.mkdir(parents=True,exist_ok=False)
        result=harvest(lambda **kw:live(args.pid,root,**kw),out)
        print(json.dumps({k:result[k] for k in ('allBucketsVisited','missingBuckets','ownerCount','unresolvedOwnerCount','missingLineageOwnerIds','captureFailures','elapsedSeconds')},indent=2))
        print(f"Distinct tuples: {len(result['representatives'])}; qualified runtime lineages: {len(result['qualifiedRuntimeLineages'])}; archive proof still required.")
    except (Unqualified,OSError) as e:
        parser.exit(1,f'Unqualified: {e}\n')
