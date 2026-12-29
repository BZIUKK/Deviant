import struct
import unittest
from capture import *

class Fixture:
    def __init__(self):
        self.mem = {}
        self.base = BASE + 0x10000000
        self.next = 0x100000
        self.registry = self.alloc(0x100)
        self.put(self.base + REGISTRY - BASE, "<Q", self.registry)
        self.desc, self.tables, self.groups = {}, {}, {}
        for typ in (4006, 3, 4234, 2013, 15000, 29, ARCHETYPE_TYPE):
            group = typ // 1000
            if group not in self.groups:
                self.groups[group] = self.alloc(8000)
                self.put(self.registry+group*16, "<I", 1000)
                self.put(self.registry+group*16+8, "<Q", self.groups[group])
            desc = self.desc[typ] = self.alloc(0x240)
            self.put(self.groups[group]+8*(typ%1000), "<Q", desc)
            table = self.tables[typ] = self.alloc(32)
            self.put(desc+0x200, "<QI", table, 4)
        self.put(self.desc[4006], "<Q", self.base+CHAR_DESC_VT-BASE)
        self.put(self.desc[4006]+0x228, "<Q", self.base+CHAR_NAME-BASE)
        self.write(self.base+CHAR_NAME-BASE,b"CHARACTER\0")
        self.owner, self.runtime = self.handle(4006, 12)
        self.put(self.runtime, "<Q", self.base+CHAR_VT-BASE)
        self.catalog, self.catalog_runtime = self.handle(3, 4)
        self.database, self.database_runtime = self.handle(4234, 5)
        self.skeleton, self.skeleton_runtime = self.handle(2013, 6)
        for off, ptr in ((0x8a0,self.catalog),(0x8d0,self.database),(0x5c8,self.skeleton)):
            self.put(self.runtime+off,"<Q",ptr)

    def alloc(self,n):
        p=self.next
        self.next += (n+0xff)&~0xff
        self.write(p,bytes(n))
        return p

    def write(self,p,raw):
        self.mem.update({p+i:b for i,b in enumerate(raw)})

    def put(self,p,fmt,*v):
        self.write(p,struct.pack(fmt,*v))

    def read(self,p,n):
        # Missing memory fails rather than implicitly zero filling.
        try: return bytes(self.mem[p+i] for i in range(n))
        except KeyError: raise Unqualified("unreadable fixture extent")

    def handle(self,typ,ident):
        p,r,g=self.alloc(0x40),self.alloc(0x950),self.alloc(8)
        slot=self.tables[typ]+(ident&0x7fffffff)%4*8
        prev=struct.unpack("<Q",self.read(slot,8))[0]
        self.put(p+4,"<II",typ,ident)
        self.put(p+0x18,"<Q",prev)
        self.put(p+0x30,"<QQ",r,g)
        self.put(r+0x10,"<Q",p)
        self.put(slot,"<Q",p)
        return p,r

class Checks(unittest.TestCase):
    def setUp(self): self.f=Fixture()
    def run_fixture(self): return qualify(self.f.read,self.f.base)
    def reject(self,match):
        with self.assertRaisesRegex(Unqualified,match): self.run_fixture()
    def setup_archetype(self):
        f=self.f
        desc=f.desc[ARCHETYPE_TYPE]
        f.put(desc,"<Q",f.base+ARCHETYPE_DESC_VT-BASE)
        f.put(desc+0x10,"<Q",f.base+ARCHETYPE_NAME-BASE)
        f.write(f.base+ARCHETYPE_NAME-BASE,b"PEDESTRIAN_ARCHETYPE\0")
        f.put(desc+0x40,"<I",0x1c8)
        f.put(desc+0x48,"<I",ARCHETYPE_TYPE)
        h,r=f.handle(ARCHETYPE_TYPE,9)
        f.put(r,"<Q",f.base+ARCHETYPE_VT-BASE)
        f.put(r+0x128,"<Q",f.catalog)
        f.put(r+0x138,"<Q",f.database)
        graph,gr=f.handle(15000,17)
        f.put(f.database_runtime+0xa8,"<IIIIQ",4241,5,15000,17,graph)
        self.archetype,self.archetype_runtime=h,r
        self.archetype_graph=graph
    def archetype_fixture(self, **kwargs):
        return qualify(self.f.read,self.f.base,archetype_registry=True,**kwargs)
    def test_archetype_declared_not_observed(self):
        self.setup_archetype()
        self.f.put(self.archetype_runtime+0x130,"<Q",self.f.database)
        result=self.archetype_fixture()
        row,=result["rows"]
        self.assertEqual(row["status"],"archetype-declared primary catalog/database")
        self.assertTrue(row["alternateCatalogListPresent"])
        self.assertEqual((row["catalog"]["id"],row["database"]["id"],row["graph"]["id"]),(4,5,17))
        for key in ("observedActiveCharacter","characterModelVerified","archiveLineageVerified","playbackVerified"):
            self.assertFalse(result[key])
    def test_archetype_unique_catalog_lineage_not_same_actor(self):
        self.setup_archetype()
        f=self.f
        t=f.alloc(24);f.put(t,"<Q",f.skeleton)
        f.put(f.catalog_runtime+0x38,"<QI",t,2)
        row,=self.archetype_fixture(catalog_lineage=True)["rows"]
        self.assertEqual(row["catalogSkeletonLineage"]["skeleton"]["id"],6)
        self.assertIsNone(row["catalogSkeletonLineage"]["sameRuntimeSkeletonHandle"])
        self.assertFalse(self.archetype_fixture(catalog_lineage=True)["archiveLineageVerified"])
    def test_archetype_ambiguous_optional_lineage(self):
        self.setup_archetype()
        f=self.f
        t=f.alloc(48);f.put(t,"<Q",f.skeleton);f.put(t+24,"<Q",f.skeleton)
        f.put(f.catalog_runtime+0x38,"<QI",t,4)
        row,=self.archetype_fixture(catalog_lineage=True)["rows"]
        self.assertNotIn("catalogSkeletonLineage",row)
        self.assertEqual(row["catalogSkeletonLineageStatus"],"catalog skeleton count is not exactly one")
    def test_archetype_null_primary_not_alternate(self):
        self.setup_archetype()
        self.f.put(self.archetype_runtime+0x128,"<Q",0)
        self.f.put(self.archetype_runtime+0x130,"<Q",self.f.catalog)
        row,=self.archetype_fixture()["rows"]
        self.assertEqual(row["status"],"unresolved archetype declaration")
        self.assertIsNone(row["catalog"])
    def test_archetype_foreign_descriptor(self):
        self.setup_archetype();self.f.put(self.f.desc[ARCHETYPE_TYPE]+0x48,"<I",4006)
        with self.assertRaisesRegex(Unqualified,"descriptor identity"):self.archetype_fixture()
    def test_archetype_foreign_runtime(self):
        self.setup_archetype();self.f.put(self.archetype_runtime,"<Q",self.f.base)
        with self.assertRaisesRegex(Unqualified,"foreign PEDESTRIAN_ARCHETYPE runtime"):self.archetype_fixture()
    def test_archetype_wrong_database_type(self):
        self.setup_archetype();self.f.put(self.archetype_runtime+0x138,"<Q",self.f.catalog)
        with self.assertRaisesRegex(Unqualified,"foreign holder type"):self.archetype_fixture()
    def test_archetype_mismatching_graph_pair(self):
        self.setup_archetype();self.f.put(self.f.database_runtime+0xb4,"<I",18)
        with self.assertRaisesRegex(Unqualified,"foreign archetype database graph"):self.archetype_fixture()
    def test_archetype_stable_disjoint_partition(self):
        self.setup_archetype()
        a=self.archetype_fixture(bucket_start=0,bucket_count=1)
        b=self.archetype_fixture(bucket_start=1,bucket_count=3)
        self.assertEqual(a["registryTopologySha256"],b["registryTopologySha256"])
        self.assertEqual(a["rows"],[])
        self.assertEqual(len(b["rows"]),1)
    def test_archetype_mutation(self):
        self.setup_archetype()
        n=0;f=self.f
        def read(p,size):
            nonlocal n
            if p==self.archetype_runtime+0x138:
                n+=1
                if n==2:return bytes(size)
            return f.read(p,size)
        with self.assertRaisesRegex(Unqualified,"mutating"):qualify(read,f.base,archetype_registry=True)
    def test_positive(self):
        result=self.run_fixture()
        row,=result["rows"]
        self.assertEqual(row["status"],"same-owner holders")
        self.assertEqual([row[key]["id"] for key in ("catalog","database","skeleton")],[4,5,6])
        self.assertFalse(result["characterModelVerified"])
        self.assertFalse(result["archiveLineageVerified"])
        self.assertFalse(result["playbackVerified"])
    def test_unloaded(self):
        self.f.put(self.f.owner+0x30,"<Q",0)
        self.assertEqual(self.run_fixture()["rows"][0]["status"],"unloaded")
    def test_null_catalog(self):
        self.f.put(self.f.runtime+0x8a0,"<Q",0)
        self.f.put(self.f.runtime+0x8b0,"<I",4)
        self.assertEqual(self.run_fixture()["rows"][0]["status"],"unresolved")
    def test_wrong_type(self):
        self.f.put(self.f.runtime+0x5c8,"<Q",self.f.database)
        self.reject("foreign holder type")
    def test_backref(self):
        self.f.put(self.f.skeleton_runtime+0x10,"<Q",self.f.owner)
        self.reject("foreign runtime backref")
    def test_foreign_membership(self):
        self.f.put(self.f.tables[2013]+16,"<Q",0)
        self.reject("foreign holder membership")
    def test_cycle(self):
        self.f.put(self.f.owner+0x18,"<Q",self.f.owner)
        self.reject("cyclic")
    def test_duplicate_id(self):
        self.f.handle(4006,12)
        # Make both records otherwise valid, reach duplicate chain validation.
        p=struct.unpack("<Q",self.f.read(self.f.tables[4006],8))[0]
        self.f.put(p+0x30,"<Q",0)
        self.reject("duplicate native ID")
    def test_foreign_vtable(self):
        self.f.put(self.f.runtime,"<Q",self.f.base)
        self.reject("foreign CHARACTER runtime")
    def test_foreign_descriptor(self):
        self.f.put(self.f.desc[4006],"<Q",self.f.base)
        self.reject("foreign CHARACTER descriptor")
    def test_partial(self):
        def partial(p,n): return self.f.read(p,n)[:-1]
        with self.assertRaisesRegex(Unqualified,"partial"): qualify(partial,self.f.base)
    def test_mutation(self):
        f=self.f
        counter=0
        def changing(p,n):
            nonlocal counter
            if p==f.runtime+0x8a0:
                counter+=1
                if counter==2: return bytes(n)
            return f.read(p,n)
        with self.assertRaisesRegex(Unqualified,"mutating"): qualify(changing,f.base)
    def test_foreign_bucket(self):
        self.f.put(self.f.catalog+8,"<I",7)
        self.f.put(self.f.tables[3]+24,"<Q",self.f.catalog)
        self.f.put(self.f.catalog+0x18,"<Q",self.f.handle(3,9)[0])
        self.reject("foreign handle bucket")
    def test_unproven_source_group(self):
        self.f.put(self.f.skeleton+0x38,"<Q",0)
        self.assertEqual(self.run_fixture()["rows"][0]["status"],"unresolved")
    def test_invalid_bucket_count(self):
        self.f.put(self.f.desc[4006]+0x208,"<I",4097)
        self.reject("bucket count")

    def test_unqualified_volatile_bytes(self):
        f=self.f
        count=0
        def fluctuating(p,n):
            nonlocal count
            data=f.read(p,n)
            if p==f.owner and n==0x40:
                count+=1
                data=bytes([count])+data[1:]
            return data
        self.assertEqual(qualify(fluctuating,f.base)["rows"][0]["status"],"same-owner holders")
    def test_known_handle_identity_mutation(self):
        f=self.f
        count=0
        def fluctuating(p,n):
            nonlocal count
            data=bytearray(f.read(p,n))
            if p==f.owner and n==0x40:
                count+=1
                if count==2: struct.pack_into("<Q",data,0x38,0x12345678)
            return bytes(data)
        with self.assertRaisesRegex(Unqualified,"mutating"): qualify(fluctuating,f.base)
    def test_database_only_unknown(self):
        self.f.put(self.f.runtime+0x8d0,"<Q",0)
        # Other holder is unreadable/invalid but intentionally out of scope.
        self.f.put(self.f.runtime+0x8a0,"<Q",1)
        row,=qualify(self.f.read,self.f.base,database_only=True)["rows"]
        self.assertEqual(row["status"],"null database holder; other holders not read")
        self.assertNotIn("catalog",row)
    def test_database_only_positive(self):
        row,=qualify(self.f.read,self.f.base,database_only=True)["rows"]
        self.assertEqual(row["status"],"same-owner holders")
    def test_database_registry(self):
        self.f.put(self.f.database_runtime+0xa8,"<IIII",4241,5,15000,4)
        result=qualify(self.f.read,self.f.base,database_registry=True)
        row,=result["rows"]
        self.assertEqual(row["graphReference"],[15000,4])
        self.assertEqual(row["groupReference"],[4241,5])
        self.assertFalse(result["characterModelVerified"])
    def test_owner_limit_and_bucket_scope(self):
        p,r=self.f.handle(4006,13)
        self.f.put(p+0x30,"<Q",0)
        result=qualify(self.f.read,self.f.base,owner_limit=1,bucket_start=1)
        self.assertEqual(result["ownerLimit"],1)
        self.assertEqual(result["bucketStart"],1)
        self.assertEqual(len(result["rows"]),1)
        self.assertEqual(result["rows"][0]["owner"]["id"],13)

    def setup_active(self):
        f=self.f
        graph, runtime=f.handle(15000,4)
        state, root=f.alloc(0xc00), f.alloc(8)
        f.put(f.runtime+0x648,"<Q",state)
        f.put(f.runtime+0x5b0,"<Q",root)
        f.put(f.runtime+0x8d0,"<Q",0)
        f.put(state,"<QQ",f.base+STATE_VT-BASE,root)
        f.put(state+0xbf0,"<Q",f.runtime)
        f.put(state+0xbd0,"<Q",f.database)
        f.put(state+0xb0,"<Q",graph)
        f.put(f.database_runtime+0xa8,"<IIIIQ",4241,5,15000,4,graph)
        return state,graph
    def active(self): return qualify(self.f.read,self.f.base,active_state=True)
    def test_active_state_positive(self):
        self.setup_active()
        row,=self.active()["rows"]
        self.assertEqual(row["status"],"active animation state holders")
        self.assertEqual(row["graph"]["id"],4)
        self.assertEqual(row["database"]["id"],5)
        self.assertFalse(self.active()["characterModelVerified"])
    def test_active_state_unknown(self):
        self.assertEqual(self.active()["rows"][0]["status"],"unresolved active state")
    def test_active_foreign_actor(self):
        state,graph=self.setup_active()
        self.f.put(state+0xbf0,"<Q",self.f.skeleton_runtime)
        with self.assertRaisesRegex(Unqualified,"actor backref"): self.active()
    def test_active_stale_root(self):
        state,graph=self.setup_active()
        self.f.put(state+8,"<Q",self.f.skeleton_runtime)
        with self.assertRaisesRegex(Unqualified,"stale animation state"): self.active()
    def test_active_foreign_vtable(self):
        state,graph=self.setup_active()
        self.f.put(state,"<Q",self.f.base)
        with self.assertRaisesRegex(Unqualified,"state vtable"): self.active()
    def test_active_foreign_db_type(self):
        state,graph=self.setup_active()
        self.f.put(state+0xbd0,"<Q",self.f.catalog)
        with self.assertRaisesRegex(Unqualified,"foreign holder type"): self.active()
    def test_active_foreign_graph_pointer(self):
        state,graph=self.setup_active()
        self.f.put(self.f.database_runtime+0xb8,"<Q",self.f.catalog)
        with self.assertRaisesRegex(Unqualified,"foreign database graph holder"): self.active()
    def test_active_foreign_graph_pair(self):
        state,graph=self.setup_active()
        self.f.put(self.f.database_runtime+0xb4,"<I",5)
        with self.assertRaisesRegex(Unqualified,"foreign database graph typed reference"): self.active()
    def test_active_duplicate_state(self):
        state,graph=self.setup_active()
        p,r=self.f.handle(4006,13)
        self.f.put(r,"<Q",self.f.base+CHAR_VT-BASE)
        self.f.put(r+0x648,"<Q",state)
        with self.assertRaisesRegex(Unqualified,"duplicate animation state"): self.active()
    def test_active_conflicting_direct(self):
        state,graph=self.setup_active()
        self.f.put(self.f.runtime+0x8d0,"<Q",self.f.catalog)
        with self.assertRaisesRegex(Unqualified,"conflicting direct"): self.active()
    def test_capture_mode_conflict(self):
        with self.assertRaisesRegex(Unqualified,"mutually exclusive"): qualify(self.f.read,self.f.base,database_registry=True,active_state=True)

    def setup_lineage(self, same=False, duplicate=False):
        self.setup_active();f=self.f
        container, cr=f.handle(29,8)
        source, sr=(f.skeleton, f.skeleton_runtime) if same else f.handle(2013,27)
        entries=f.alloc(24); f.put(entries,"<Q",container)
        f.put(f.catalog_runtime+0x38,"<QI",entries,2)
        children=f.alloc(16); f.put(children,"<QQ",source,source)
        f.put(cr+0x34,"<I",2 if duplicate else 1)
        f.put(cr+0x38,"<Q",children)
        return container,source
    def lineage(self): return qualify(self.f.read,self.f.base,active_state=True,owner_id=12,catalog_lineage=True)
    def test_catalog_lineage_distinct_runtime(self):
        c,h=self.setup_lineage();r=self.lineage()["rows"][0]["catalogSkeletonLineage"]
        self.assertEqual(r["container"]["id"],8)
        self.assertEqual(r["skeleton"]["id"],27)
        self.assertFalse(r["sameRuntimeSkeletonHandle"])
        self.assertFalse(self.lineage()["characterModelVerified"])
    def test_catalog_lineage_same_handle(self):
        self.setup_lineage(same=True)
        self.assertTrue(self.lineage()["rows"][0]["catalogSkeletonLineage"]["sameRuntimeSkeletonHandle"])
    def test_catalog_lineage_duplicate_skeleton(self):
        self.setup_lineage(duplicate=True)
        with self.assertRaisesRegex(Unqualified,"count is not exactly one"):self.lineage()
    def test_catalog_lineage_owner_missing(self):
        with self.assertRaisesRegex(Unqualified,"missing or ambiguous exact owner"):qualify(self.f.read,self.f.base,active_state=True,owner_id=13,catalog_lineage=True)
    def test_catalog_lineage_requires_exact_owner(self):
        with self.assertRaisesRegex(Unqualified,"requires exact owner"):qualify(self.f.read,self.f.base,active_state=True,catalog_lineage=True)

if __name__=="__main__": unittest.main(verbosity=2)
