import copy, unittest
from emit_evidence import emit, EXE, INDEX

class EmitterChecks(unittest.TestCase):
    def setUp(self):
        self.h='a'*64;self.qh='b'*64
        self.t=dict(CatalogId=1,DatabaseId=2,GraphId=3,SourceSkeletonId=4,ContainerId=5,CatalogEntry=7,ContainerChild=8)
        self.m=dict(executableSha256=EXE,indexSha256=INDEX,qualification='same-owner runtime source lineages only; independently verify exact archived records and optional names',archiveLineageVerified=False,playbackVerified=False,qualifiedRuntimeLineages=[{k[0].lower()+k[1:]:v for k,v in self.t.items()}])
        def ident(o,p=None):return dict(IndexContentId=INDEX,Ordinal=o,MemberPath=p)
        self.q=dict(schema='deviant.runtime-archive-qualification/v1',sourceRevision=dict(IndexContentId=INDEX,PhysicalSourceStamp='c'*64),executableSha256=EXE,manifestSha256=self.h,archiveOnly=True,actualClipPlaybackVerified=False,results=[dict(Runtime=self.t,Diagnostic=None,Model=dict(Runtime=self.t,Catalog=ident(10),Container=ident(11),Rig=ident(11,'dc-object/8/2013/4'),CatalogSha256='d'*64,RigSha256='e'*64,HeadContext=None),Database=dict(Database=ident(12),Graph=ident(13),DatabaseSha256='f'*64,GraphSha256='1'*64))])
    def build(self):return emit(self.m,self.h,self.q,self.qh)
    def test_positive_and_additive(self):
        previous=self.build();self.q['futureOptional']={'opaque':1};self.m['future']=True
        self.assertEqual(previous,self.build());self.assertIn('new(1,10,5,11,4,8',previous);self.assertIn('(1,2),',previous)
    def test_wrong_manifest(self):
        self.q['manifestSha256']='2'*64
        with self.assertRaisesRegex(ValueError,'provenance'):self.build()
    def test_foreign_archive_member(self):
        self.q['results'][0]['Model']['Rig']['MemberPath']='dc-object/7/2013/4'
        with self.assertRaisesRegex(ValueError,'foreign archive'):self.build()
    def test_missing_runtime_candidate(self):
        self.m['qualifiedRuntimeLineages']=[]
        with self.assertRaisesRegex(ValueError,'independently observed'):self.build()
    def test_optional_name_bad_preserves_valid_tuple(self):
        self.q['results'][0]['Model']['HeadContext']={'StoredPrefix':'bad'}
        out=self.build();self.assertIn('(1,2),',out);self.assertNotIn('bad',out)
    def test_no_playback_claim(self):
        self.q['actualClipPlaybackVerified']=True
        with self.assertRaisesRegex(ValueError,'proof claims'):self.build()

if __name__=='__main__': unittest.main(verbosity=2)
