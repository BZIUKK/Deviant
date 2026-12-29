import copy
import unittest
import tempfile
from pathlib import Path
from harvest import harvest
from capture import *
from scene_manifest import plan, qualify_lineages
from test_capture import Checks

class PartitionChecks(unittest.TestCase):
    def setUp(self):
        self.helper=Checks();self.helper.setUp();self.f=self.helper.f
        self.container,self.source=self.helper.setup_lineage()
        self.p,self.r=self.f.handle(4006,13)
        f=self.f; state,root=f.alloc(0xc00),f.alloc(8)
        f.put(self.r,"<Q",f.base+CHAR_VT-BASE)
        f.put(self.r+0x648,"<Q",state);f.put(self.r+0x5b0,"<Q",root)
        f.put(self.r+0x8a0,"<Q",f.catalog);f.put(self.r+0x5c8,"<Q",f.skeleton)
        f.put(state,"<QQ",f.base+STATE_VT-BASE,root);f.put(state+0xbf0,"<Q",self.r)
        f.put(state+0xbd0,"<Q",f.database);f.put(state+0xb0,"<Q",struct.unpack("<Q",f.read(f.database_runtime+0xb8,8))[0])
    def receipt(self,**kwargs):
        result=qualify(self.f.read,self.f.base,active_state=True,**kwargs)
        result.update(pid=101,processStartTimeFileTime=123456789,moduleBase=self.f.base,executableSha256=EXE_SHA,indexSha256=INDEX_SHA)
        return result
    def partitions(self): return [self.receipt(bucket_start=0,bucket_count=1),self.receipt(bucket_start=1,bucket_count=3)]
    def lineage(self): return self.receipt(owner_id=12,catalog_lineage=True)
    def test_disjoint_complete_dedup(self):
        p=self.partitions();self.assertEqual([r['owner']['id'] for r in p[0]['rows']],[12]);self.assertEqual([r['owner']['id'] for r in p[1]['rows']],[13]);result=plan(p)
        self.assertTrue(result['allBucketsVisited']);self.assertEqual(result['ownerCount'],2);self.assertEqual(len(result['representatives']),1);self.assertEqual(result['representatives'][0]['observedOwnerIds'],[12,13]);self.assertEqual(result['representatives'][0]['ownerId'],12)
        self.assertFalse(result['archiveLineageVerified'])
    def test_partial_explicit_missing(self):
        result=plan(self.partitions()[:1]);self.assertEqual(result['missingBuckets'],[1,2,3]);self.assertFalse(result['allBucketsVisited'])
    def test_empty_partition(self):
        p=self.receipt(bucket_start=2,bucket_count=2);self.assertFalse(p['rows']);self.assertEqual(plan([p])['coveredBuckets'],[2,3])
    def test_bounds(self):
        for args in ({'bucket_start':3,'bucket_count':2},{'bucket_count':0},{'bucket_count':2,'owner_limit':1},{'bucket_count':2,'owner_id':12}):
            with self.subTest(args=args),self.assertRaises(Unqualified): self.receipt(**args)
    def test_overlap(self):
        with self.assertRaisesRegex(Unqualified,'overlapping'): plan(self.partitions()*2)
    def test_changed_process(self):
        p=self.partitions();p[1]['processStartTimeFileTime']+=1
        with self.assertRaisesRegex(Unqualified,'foreign process'): plan(p)
    def test_changed_topology(self):
        p=self.partitions();p[1]['registryTopologySha256']='a'*64
        with self.assertRaisesRegex(Unqualified,'changed registry'): plan(p)
    def test_truncated_partition(self):
        p=self.partitions();p[0]['ownerLimit']=1
        with self.assertRaisesRegex(Unqualified,'truncated'): plan(p)
    def test_wrong_bucket(self):
        p=self.partitions();p[0]['rows'][0]['owner']['id']=14
        with self.assertRaisesRegex(Unqualified,'foreign or duplicate owner'):plan(p)
    def test_conflicting_catalog_identity(self):
        p=self.partitions();p[1]['rows'][0]['catalog']['runtime']+=8
        with self.assertRaisesRegex(Unqualified,'conflicting typed'):plan(p)
    def test_optional_unknowns_additions(self):
        p=self.partitions();p[0]['futureField']={'opaque':123};p[0]['rows'][0]['future']='abc';p[1]['rows'][0]['status']='unresolved active state';result=plan(p)
        self.assertEqual(result['unresolvedOwnerCount'],1);self.assertEqual(len(result['representatives']),1)
    def test_exact_lineage(self):
        r=qualify_lineages(self.partitions(),[self.lineage()]);row=r['qualifiedRuntimeLineages'][0];self.assertEqual(row['ownerId'],12);self.assertEqual(row['containerId'],8);self.assertEqual(row['sourceSkeletonId'],27);self.assertFalse(row['sameRuntimeSkeletonHandle']);self.assertFalse(row['archiveLineageVerified']);self.assertEqual(r['missingLineageOwnerIds'],[])
    def test_missing_lineage(self):
        r=qualify_lineages(self.partitions(),[]);self.assertEqual(r['missingLineageOwnerIds'],[12])
    def test_stale_lineage(self):
        l=self.lineage();l['rows'][0]['state']+=8
        with self.assertRaisesRegex(Unqualified,'source state changed'):qualify_lineages(self.partitions(),[l])
    def test_foreign_lineage(self):
        l=self.lineage();l['moduleBase']+=8
        with self.assertRaisesRegex(Unqualified,'foreign lineage'):qualify_lineages(self.partitions(),[l])
    def test_foreign_rig_equivalence(self):
        l=self.lineage();l['rows'][0]['catalogSkeletonLineage']['sameRuntimeSkeletonHandle']=True
        with self.assertRaisesRegex(Unqualified,'inconsistent source/dynamic'):qualify_lineages(self.partitions(),[l])

    def test_harvest_deduplicates_lineage(self):
        calls=[]
        def capture(**kwargs):
            calls.append(kwargs.copy());kwargs.pop('active_state');return self.receipt(**kwargs)
        with tempfile.TemporaryDirectory() as tmp:
            result=harvest(capture,Path(tmp));self.assertTrue(result['allBucketsVisited']);self.assertEqual(len(result['qualifiedRuntimeLineages']),1)
            self.assertEqual(sum('owner_id' in c for c in calls),1);self.assertTrue((Path(tmp)/'manifest.json').exists())
    def test_harvest_partitions_split_only_on_deadline(self):
        calls=[]
        def capture(**kwargs):
            calls.append(kwargs.copy());kwargs.pop('active_state')
            if kwargs.get('bucket_count',0)>1: raise Unqualified('read count/deadline exhausted')
            return self.receipt(**kwargs)
        with tempfile.TemporaryDirectory() as tmp:
            result=harvest(capture,Path(tmp));self.assertTrue(result['allBucketsVisited']);self.assertEqual(len(result['partitionReceiptSha256']),4)
            self.assertEqual(len(result['qualifiedRuntimeLineages']),1)
    def test_harvest_preserves_partial_diagnostic(self):
        def capture(**kwargs):
            kwargs.pop('active_state')
            if kwargs.get('bucket_start')==1:raise Unqualified('unreadable fixture extent')
            return self.receipt(**kwargs)
        with tempfile.TemporaryDirectory() as tmp:
            result=harvest(capture,Path(tmp));self.assertEqual(result['missingBuckets'],[1,2,3]);self.assertFalse(result['allBucketsVisited']);self.assertEqual(len(result['captureFailures']),1)
if __name__=='__main__': unittest.main(verbosity=2)
