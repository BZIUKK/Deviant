import copy, unittest
from emit_evidence import emit, emit_many, EXE, INDEX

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

    def pair(self):return (self.m,self.h,self.q,self.qh)
    def other(self,cat=6,db=2):
        m,q=copy.deepcopy(self.m),copy.deepcopy(self.q);h,qh='3'*64,'4'*64;q['manifestSha256']=h
        t=q['results'][0]['Runtime'];t['CatalogId']=cat;t['DatabaseId']=db;t['SourceSkeletonId']=7;t['ContainerId']=8;t['ContainerChild']=9
        q['results'][0]['Model']['Runtime']=t.copy();m['qualifiedRuntimeLineages']=[{k[0].lower()+k[1:]:v for k,v in t.items()}]
        model=q['results'][0]['Model'];model['Catalog']['Ordinal']=15;model['Container']['Ordinal']=16;model['Rig']['Ordinal']=16;model['Rig']['MemberPath']='dc-object/9/2013/7'
        if db!=2:q['results'][0]['Database']['Database']['Ordinal']=17
        return (m,h,q,qh)
    def name(self,prefix):
        def ident(o,p=None):return dict(IndexContentId=INDEX,Ordinal=o,MemberPath=p)
        left=prefix+'.L_EyeLid_BS';right=prefix+'.R_EyeLid_BS'
        return dict(StoredPrefix=prefix,Mesh=ident(11,'dc-object/7/2130/10'),MeshSha256='e'*64,Group=0,LeftLabel=left,RightLabel=right,LeftExtent=dict(Container=ident(11),Offset=100,Length=len(left)),RightExtent=dict(Container=ident(11),Offset=200,Length=len(right)))
    def test_multi_scene_adds_and_deduplicates(self):
        a,b=self.pair(),self.other();one=emit_many([a,b]);two=emit_many([b,a,a]);self.assertEqual(one,two)
        self.assertIn('(1,2),',one);self.assertIn('(6,2),',one);self.assertIn('Runtime '+self.h.upper(),one);self.assertIn('Runtime '+b[1].upper(),one)
        self.assertEqual(emit_many([a,a]),self.build())
    def test_conflicting_scene_model_keeps_independent(self):
        a=self.pair();b=self.other(cat=1);c=self.other(cat=6);c[0]['futureOptional']='valid';c[2]['manifestSha256']='5'*64;c=(c[0],'5'*64,c[2],'6'*64)
        out=emit_many([a,b,c]);self.assertNotIn('(1,2),',out);self.assertIn('(6,2),',out)
    def test_conflicting_scene_db_keeps_independent(self):
        a=self.pair();b=self.other();b[2]['results'][0]['Database']['GraphSha256']='2'*64;c=self.other(cat=7,db=8);c[2]['manifestSha256']='5'*64;c=(c[0],'5'*64,c[2],'6'*64)
        out=emit_many([a,b,c]);self.assertNotIn('(1,2),',out);self.assertNotIn('(6,2),',out);self.assertIn('(7,8),',out)
    def test_conflicting_optional_head_context_keeps_link(self):
        a=self.pair();a[2]['results'][0]['Model']['HeadContext']=self.name('_CHA_:FIRST_HEAD_BS');b=copy.deepcopy(a);b[2]['manifestSha256']='3'*64;b=(b[0],'3'*64,b[2],'4'*64);b[2]['results'][0]['Model']['HeadContext']=self.name('_CHA_:SECOND_HEAD_BS')
        out=emit_many([a,b]);self.assertIn('(1,2),',out);self.assertNotIn('_HEAD_BS',out)
    def test_same_receipt_digest_conflicting_content_rejected(self):
        a=self.pair();b=copy.deepcopy(a);b[2]['results'][0]['Model']['CatalogSha256']='2'*64
        with self.assertRaisesRegex(ValueError,'same receipt digest'):emit_many([a,b])
    def test_bounded_receipt_and_tuple_counts(self):
        with self.assertRaisesRegex(ValueError,'receipt count'):emit_many([self.pair()]*65)
        self.m['qualifiedRuntimeLineages']*=4097
        with self.assertRaisesRegex(ValueError,'tuple count'):self.build()
if __name__=='__main__': unittest.main(verbosity=2)
