import copy,unittest
import test_emit_evidence as fixture
from emit_archetype_evidence import emit_declared
from emit_evidence import emit

class DeclaredEmitterChecks(unittest.TestCase):
    def setUp(self):
        f=fixture.EmitterChecks();f.setUp()
        self.h,self.qh=f.h,f.qh;self.m,self.q=f.m,f.q
        self.m.pop("qualifiedRuntimeLineages")
        self.m.update(qualification="archetype-declared primary catalog/database lineages only; independently verify archived records",observedActiveCharacter=False,
                      declaredCatalogGraphs=[dict(catalogId=1,databaseId=2,graphId=3,archetypeIds=[9])])
        self.q.update(schema="deviant.archetype-archive-qualification/v1",observedActiveCharacterVerified=False,
                      declaredArchiveDiscoveries=[dict(Declaration=dict(CatalogId=1,DatabaseId=2,GraphId=3,ArchetypeIds=[9]),Candidate=f.t,Diagnostic=None)])
    def build(self):return emit_declared(self.m,self.h,self.q,self.qh)
    def test_declared_not_observed(self):
        text=self.build();self.assertIn("ArchetypeDeclared",text);self.assertIn("(1,2),",text);self.assertNotIn("BulkObserved",text)
        with self.assertRaises(ValueError):emit(self.m,self.h,self.q,self.qh)
    def test_additive_optional(self):
        old=self.build();self.m["futureOptional"]=True;self.q["futureOptional"]={"opaque":1};self.assertEqual(old,self.build())
    def test_false_active_claim(self):
        self.m["observedActiveCharacter"]=True
        with self.assertRaisesRegex(ValueError,"active-observed"):self.build()
    def test_missing_source(self):
        self.q["declaredArchiveDiscoveries"]=[]
        with self.assertRaisesRegex(ValueError,"missing archive discovery"):self.build()
    def test_foreign_source(self):
        self.q["declaredArchiveDiscoveries"][0]["Declaration"]["ArchetypeIds"]=[10]
        with self.assertRaisesRegex(ValueError,"foreign or duplicate"):self.build()
    def test_candidate_identity_mismatch(self):
        self.q["declaredArchiveDiscoveries"][0]["Candidate"]["GraphId"]=4
        with self.assertRaisesRegex(ValueError,"candidate mismatches"):self.build()
    def test_false_playback_claim(self):
        self.q["actualClipPlaybackVerified"]=True
        with self.assertRaisesRegex(ValueError,"proof claims"):self.build()
if __name__=="__main__":unittest.main(verbosity=2)
