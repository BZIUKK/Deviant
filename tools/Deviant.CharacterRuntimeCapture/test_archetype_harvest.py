import copy,unittest
from capture import EXE_SHA, INDEX_SHA, Unqualified, qualify
from test_capture import Checks
from archetype_harvest import manifest

class ManifestChecks(unittest.TestCase):
    def setUp(self):
        c=Checks();c.setUp();c.setup_archetype();self.f=c.f
        f=self.f
        container,cr=f.handle(29,8)
        t=f.alloc(24);f.put(t,"<Q",container)
        f.put(f.catalog_runtime+0x38,"<QI",t,2)
        ar=f.alloc(8);f.put(ar,"<Q",f.skeleton)
        f.put(cr+0x34,"<IQ",1,ar)
    def receipt(self,start,count):
        row=qualify(self.f.read,self.f.base,bucket_start=start,bucket_count=count,archetype_registry=True,catalog_lineage=True)
        return dict(row,executableSha256=EXE_SHA,indexSha256=INDEX_SHA,pid=123,processStartTimeFileTime=456,moduleBase=self.f.base)
    def test_positive_disjoint_full(self):
        r=manifest([self.receipt(0,1),self.receipt(1,3)])
        self.assertTrue(r["allBucketsVisited"])
        self.assertFalse(r["observedActiveCharacter"])
        self.assertEqual(r["archetypeOwnerCount"],1)
        self.assertEqual(r["qualifiedArchetypeLineages"],[dict(catalogId=4,databaseId=5,graphId=17,sourceSkeletonId=6,containerId=8,catalogEntry=0,containerChild=0)])
        self.assertEqual(r["declarationSources"][0]["archetypeIds"],[9])
        self.assertNotIn("qualifiedRuntimeLineages",r)
    def test_partial(self):
        r=manifest([self.receipt(1,1)]);self.assertEqual(r["missingBuckets"],[0,2,3]);self.assertFalse(r["allBucketsVisited"])
    def test_overlap(self):
        with self.assertRaisesRegex(Unqualified,"overlapping"):manifest([self.receipt(0,3),self.receipt(2,2)])
    def test_foreign_process(self):
        a,b=self.receipt(0,1),self.receipt(1,3);b["pid"]=124
        with self.assertRaisesRegex(Unqualified,"foreign process"):manifest([a,b])
    def test_false_playback_claim(self):
        a=self.receipt(0,4);a["observedActiveCharacter"]=True
        with self.assertRaisesRegex(Unqualified,"provenance"):manifest([a])
    def test_false_skeleton_claim(self):
        a=self.receipt(0,4);a["rows"][0]["catalogSkeletonLineage"]["sameRuntimeSkeletonHandle"]=True
        with self.assertRaisesRegex(Unqualified,"must not claim"):manifest([a])
    def test_unknown_lineage_preserves_declaration_only(self):
        a=self.receipt(0,4);del a["rows"][0]["catalogSkeletonLineage"]
        r=manifest([a]);self.assertEqual(r["declaredOwnerCount"],1);self.assertEqual(r["qualifiedArchetypeLineages"],[])
    def test_duplicate_archetype(self):
        a=self.receipt(0,4);a["rows"].append(copy.deepcopy(a["rows"][0]))
        with self.assertRaisesRegex(Unqualified,"duplicate"):manifest([a])
if __name__=="__main__":unittest.main(verbosity=2)
