"""Independent binary FBX parser + local Blender evaluated-motion roundtrip.
Run only against this probe's owned, hash-pinned output, in background Blender.
"""
import bpy
import hashlib
import json
import math
import struct
import sys
import zlib
from pathlib import Path
from collections import Counter, defaultdict

CAP = 64 * 1024 * 1024
TICKS = 46_186_158_000


ORDERS=["XYZ","XZY","YZX","YXZ","ZXY","ZYX"]
def mm(a,b): return [sum(a[i*3+k]*b[k*3+j] for k in range(3)) for i in range(3) for j in range(3)]
def rot_row(angles,order):
    def r(axis):
        c=math.cos(math.radians(angles["XYZ".index(axis)]));s=math.sin(math.radians(angles["XYZ".index(axis)]))
        return {"X":[1,0,0,0,c,s,0,-s,c],"Y":[c,0,-s,0,1,0,s,0,c],"Z":[c,s,0,-s,c,0,0,0,1]}[axis]
    a,b,c=ORDERS[order]
    return mm(mm(r(a),r(b)),r(c))
def quat_row(q):
    x,y,z,w=q;n=x*x+y*y+z*z+w*w
    return [1-2*(y*y+z*z)/n,2*(x*y+z*w)/n,2*(x*z-y*w)/n,2*(x*y-z*w)/n,1-2*(x*x+z*z)/n,2*(y*z+x*w)/n,2*(x*z+y*w)/n,2*(y*z-x*w)/n,1-2*(x*x+y*y)/n]
def angle(a,b):return 2*math.asin(min(1,math.sqrt(sum((x-y)**2 for x,y in zip(a,b))/8)))
def trs_row(t,e,s,order):
    r=rot_row(e,order)
    return [r[0]*s[0],r[1]*s[0],r[2]*s[0],0,r[3]*s[1],r[4]*s[1],r[5]*s[1],0,r[6]*s[2],r[7]*s[2],r[8]*s[2],0,*t,1]
def evaluate(item,seconds):
    from bisect import bisect_right
    tick=seconds*TICKS;times=item["Times"]
    idx=min(max(bisect_right(times,tick)-1,0),len(times)-2)
    f=max(0,min(1,(tick-times[idx])/(times[idx+1]-times[idx])))
    return [item["Lanes"][i][idx]+(item["Lanes"][i][idx+1]-item["Lanes"][i][idx])*f for i in range(9)]
def inspect_binary(path, expected):
    data = path.read_bytes()
    assert 0 < len(data) <= CAP and len(data) == expected["Bytes"]
    assert hashlib.sha256(data).hexdigest() == expected["Sha256"]
    assert data[:23] == b"Kaydara FBX Binary  \x00\x1a\x00"
    assert struct.unpack_from("<I", data, 23)[0] == 7400
    pos = 27
    nodes = 0

    def take(n, bound):
        nonlocal pos
        assert 0 <= n <= bound - pos
        val = data[pos:pos+n]
        pos += n
        return val

    def prop(bound, decode):
        t = take(1, bound)
        simple = {b"Y":"h", b"C":"?", b"I":"i", b"F":"f", b"D":"d", b"L":"q"}
        if t in simple:
            fmt = "<"+simple[t]
            return struct.unpack(fmt, take(struct.calcsize(fmt), bound))[0]
        if t in (b"S",b"R"):
            n = struct.unpack("<I",take(4,bound))[0]
            raw = take(n,bound)
            return raw.decode("utf-8") if t == b"S" and decode else raw if decode else None
        formats = {b"f":"f",b"d":"d",b"l":"q",b"i":"i",b"b":"B",b"c":"B"}
        assert t in formats, t
        n, enc, size = struct.unpack("<III",take(12,bound))
        elem = struct.calcsize("<"+formats[t])
        assert n*elem <= CAP and enc in (0,1)
        raw = take(size,bound)
        if not decode:
            return None
        if enc:
            dec = zlib.decompressobj()
            raw = dec.decompress(raw,n*elem+1)
            assert dec.eof and not dec.unused_data and not dec.unconsumed_tail
        assert len(raw)==n*elem
        return (t,n,raw)

    # Decode animation arrays only, never load geometry arrays.
    def node(bound, depth=0, parent=""):
        nonlocal pos,nodes
        assert depth<48 and nodes<300000
        end,count,prop_bytes,nlen = struct.unpack("<IIIB",take(13,bound))
        if not end:
            assert (count,prop_bytes,nlen)==(0,0,0)
            return None
        nodes += 1
        assert pos+nlen<=end<=bound and count<=100000
        name=take(nlen,end).decode("ascii")
        p_end=pos+prop_bytes
        assert p_end<=end
        relevant=(parent in ("AnimationCurve","PoseNode") or name in ("Pose","PoseNode","TransformLink","Deformer","Objects","Connections","Takes","AnimationStack","AnimationLayer","AnimationCurve","AnimationCurveNode","Model","Properties70","P","C","Current","Take","LocalTime","ReferenceTime"))
        props=[prop(p_end,relevant) for _ in range(count)]
        assert pos==p_end
        children=[]
        while pos<end:
            child=node(end,depth+1,name)
            if child is None:
                assert pos==end
                break
            children.append(child)
        assert pos==end
        return (name,props,children)

    roots=[]
    while True:
        r=node(len(data))
        if r is None: break
        roots.append(r)
    def child(n,name):
        return next(c for c in n[2] if c[0]==name)
    def vals(n,name):
        return child(n,name)[1]
    def properties(n):
        return {p[1][0]:(p[1][-3:] if p[1][0] in ("Lcl Translation","Lcl Rotation","Lcl Scaling") else p[1][-1]) for p in child(n,"Properties70")[2] if p[0]=="P"}
    def array(n,name,typ):
        a,=vals(n,name)
        assert a[0]==typ
        return a[1],a[2]
    root={r[0]:r for r in roots}
    objects=root["Objects"][2]
    by_kind=defaultdict(list)
    for o in objects: by_kind[o[0]].append(o)
    objects_by_id={o[1][0]:o for o in objects if o[1] and isinstance(o[1][0],int)}
    assert len(by_kind["AnimationStack"])==len(by_kind["AnimationLayer"])==1
    stack=by_kind["AnimationStack"][0]; layer=by_kind["AnimationLayer"][0]
    assert stack[1][1]==expected["Name"]+"\x00\x01AnimStack"
    sp=properties(stack)
    assert sp["DeviantAnimationIdentity"]==expected["Clip"]
    assert sp["DeviantAnimationRevision"]==expected["Revision"]
    assert sp["DeviantAnimationSkeleton"]==expected["Target"]
    assert sp["LocalStart"]==sp["ReferenceStart"]==0
    assert sp["LocalStop"]==sp["ReferenceStop"]==expected["StopTick"]
    assert vals(root["Takes"],"Current")==[expected["Name"]]
    take_node=child(root["Takes"],"Take")
    assert vals(take_node,"LocalTime")==vals(take_node,"ReferenceTime")==[0,expected["StopTick"]]
    model_list=by_kind["Model"]
    tracks=expected["Tracks"]
    models=[m for m in model_list if m[1][2]=="LimbNode"]
    assert len(models)==expected["Nodes"]==len(tracks)
    assert [m[1][1].split("\x00\x01")[0] for m in models]==[t["Target"] for t in tracks]
    model_track={m[1][0]:t for m,t in zip(models,tracks)}
    assert by_kind["Deformer"]
    alt={}
    for m,t in zip(models,tracks):
        p=properties(m); order=t["RotationOrder"]
        assert p["RotationOrder"]==order and (p.get("RotationActive",False)==(order!=0))
        if order: assert type(p["RotationActive"]) is int and p["RotationActive"]==1
        actual=trs_row(p["Lcl Translation"],p["Lcl Rotation"],p["Lcl Scaling"],order)
        expected_local=t["PoseLocal"]
        assert max(abs(x-y)/max(1,abs(x),abs(y)) for x,y in zip(actual,expected_local))<=0.0001
        if order: alt[m[1][0]]={"Track":t,"Lanes":{}}
    assert len(alt)==1 and next(iter(alt.values()))["Track"]["Ordinal"]==19 and next(iter(alt.values()))["Track"]["RotationOrder"]==1
    # Exact source bind matrices remain unchanged for every limb and skin cluster.
    binds=0
    for pose in by_kind["Pose"]:
        for pn in pose[2]:
            if pn[0]!="PoseNode": continue
            mid,=vals(pn,"Node")
            if mid not in model_track:continue
            count,raw=array(pn,"Matrix",b"d")
            assert count==16 and list(struct.unpack("<16d",raw))==model_track[mid]["BindWorld"]
            binds+=1
    assert binds>=len(tracks)
    connections=[tuple(c[1]) for c in root["Connections"][2] if c[0]=="C"]
    assert ("OO",layer[1][0],stack[1][0]) in connections
    by_child=defaultdict(list);by_parent=defaultdict(list)
    for edge in connections: by_child[edge[1]].append(edge);by_parent[edge[2]].append(edge)
    clusters=0
    for obj in by_kind["Deformer"]:
        if len(obj[1])<3 or obj[1][2]!="Cluster":continue
        cid=obj[1][0]; links=[e[1] for e in by_parent[cid] if e[0]=="OO" and e[1] in model_track]
        assert len(links)==1
        n,raw=array(obj,"TransformLink",b"d"); assert n==16 and list(struct.unpack("<16d",raw))==model_track[links[0]]["BindWorld"]
        clusters+=1
    assert clusters>=len(tracks)
    all_groups=set(); all_curves=set(); time_count=0; changing=0; value_hasher=hashlib.sha256()
    for cn in by_kind["AnimationCurveNode"]:
        cid=cn[1][0]
        assert ("OO",cid,layer[1][0]) in by_child[cid]
        op=[e for e in by_child[cid] if e[0]=="OP"]
        assert len(op)==1
        _,_,mid,prop_name=op[0]
        assert mid in model_track and prop_name in ("Lcl Translation","Lcl Rotation","Lcl Scaling")
        assert (mid,prop_name) not in all_groups
        all_groups.add((mid,prop_name)); track=model_track[mid]
        axes=set()
        for e in by_parent[cid]:
            if e[0]!="OP": continue
            _,curve_id,_,axis=e
            assert axis in ("d|X","d|Y","d|Z") and axis not in axes and curve_id not in all_curves
            axes.add(axis); all_curves.add(curve_id)
            curve=objects_by_id[curve_id]; assert curve[0]=="AnimationCurve"
            key_count,traw=array(curve,"KeyTime",b"l")
            value_count,vraw=array(curve,"KeyValueFloat",b"f")
            assert key_count==value_count==track["Keys"]>=2
            assert hashlib.sha256(traw).hexdigest()==track["TimeSha256"]
            lane=("Lcl Translation","Lcl Rotation","Lcl Scaling").index(prop_name)*3+("d|X","d|Y","d|Z").index(axis)
            assert hashlib.sha256(vraw).hexdigest()==track["LaneSha256"][lane],(track["Ordinal"],lane)
            times=[x[0] for x in struct.iter_unpack("<q",traw)]
            values=[x[0] for x in struct.iter_unpack("<f",vraw)]
            assert times[0]==0 and times[-1]==expected["StopTick"] and all(a<b for a,b in zip(times,times[1:]))
            assert all(math.isfinite(v) for v in values)
            assert array(curve,"KeyAttrFlags",b"i")== (1,struct.pack("<i",4))
            assert array(curve,"KeyAttrRefCount",b"i")== (1,struct.pack("<i",key_count))
            assert array(curve,"KeyAttrDataFloat",b"f")== (4,b"\x00"*16)
            if mid in alt:
                entry=alt[mid];entry.setdefault("Times",times)
                assert entry["Times"]==times
                entry["Lanes"][lane]=values
            time_count+=key_count; changing+=int(min(values)!=max(values))
            value_hasher.update(traw);value_hasher.update(vraw)
        assert axes=={"d|X","d|Y","d|Z"}
    assert len(all_groups)==len(tracks)*3 and len(all_curves)==len(tracks)*9==len(by_kind["AnimationCurve"])
    assert changing>0
    assert not by_kind["Video"] and not by_kind["Texture"]
    # Independently evaluate actual emitted alternative order from stored float
    # channels at native source witness times, including the prior failed interval.
    max_rotation=0.0
    for sample in expected["Samples"]:
        for r in sample["Rotations"]:
            item=next(a for a in alt.values() if a["Track"]["Ordinal"]==r["Ordinal"])
            v=evaluate(item,sample["Time"])
            err=angle(rot_row(v[3:6],item["Track"]["RotationOrder"]),quat_row(r["Quaternion"]))
            max_rotation=max(max_rotation,err)
    assert max_rotation<=0.0001,max_rotation
    return alt,dict(curves=len(all_curves),key_values=time_count,changing_curves=changing,
                channel_sha256=value_hasher.hexdigest(),stop_tick=expected["StopTick"],node_count=nodes,binds=binds,clusters=clusters,alternate_source_rotation=max_rotation)


def import_proof(path,expected,alternatives):
    # Capture the independent importer's exact actual rest-axis basis, without
    # changing its output or selecting bones by display-name proximity.
    from mathutils import Matrix
    import io_scene_fbx.import_fbx as imp
    seen={}
    original=imp._transformation_curves_gen
    def observe(item,values_arrays,channel_keys):
        if item.is_bone and item.fbx_elem and item.fbx_elem.props[0] in alternatives:
            mid=item.fbx_elem.props[0];assert mid not in seen
            tr=item.fbx_transform_data
            assert tr.rot_ord==ORDERS[alternatives[mid]["Track"]["RotationOrder"]]
            for v in (tr.rot_ofs,tr.rot_piv,tr.pre_rot,tr.pst_rot,tr.sca_ofs,tr.sca_piv,tr.geom_loc,tr.geom_rot):
                assert all(abs(i)<1e-8 for i in v)
            assert all(abs(i-1)<1e-8 for i in tr.geom_sca)
            assert tr.rot_alt_mat==Matrix()
            pre=item.get_bind_matrix().inverted_safe()
            if item.pre_matrix:pre=pre@item.pre_matrix
            post=item.anim_compensation_matrix.copy() if item.anim_compensation_matrix else Matrix()
            if item.post_matrix:post=post@item.post_matrix
            seen[mid]=(item.bl_obj.name,item.bl_bone,pre.copy(),post.copy(),tr.rot_ord)
        return original(item,values_arrays,channel_keys)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    imp._transformation_curves_gen=observe
    try: result=bpy.ops.import_scene.fbx(filepath=str(path))
    finally:imp._transformation_curves_gen=original
    assert "FINISHED" in result and set(seen)==set(alternatives)
    scene=bpy.context.scene
    arms=[o for o in scene.objects if o.type=="ARMATURE"];meshes=[o for o in scene.objects if o.type=="MESH"]
    assert len(arms)==1 and len(arms[0].data.bones)==expected["Nodes"] and meshes
    if expected["MeshCount"] is not None:assert len(meshes)==expected["MeshCount"]
    assert arms[0].animation_data and arms[0].animation_data.action
    assert expected["Name"] in arms[0].animation_data.action.name
    action=arms[0].animation_data.action;start,end=action.frame_range;fps=scene.render.fps/scene.render.fps_base
    assert abs((end-start)/fps-expected["Duration"])<=1.01/fps
    max_rot=max_pos=max_scale=0;transform_checks=0
    for mid,(arm_name,bone_name,pre,post,order) in seen.items():
        item=alternatives[mid];arm=bpy.data.objects[arm_name];bone=arm.pose.bones[bone_name]
        ts=item["Times"];from bisect import bisect_left
        indices={0,len(ts)-1}
        for f in (.125,.25,.5,.75,.875):indices.add(round(f*(len(ts)-1)))
        for sec in (3.94062516027,3.94114599039):
            i=bisect_left(ts,sec*TICKS);indices.update(j for j in (i-1,i,i+1) if 0<=j<len(ts))
        for i in sorted(indices):
            sec=ts[i]/TICKS;frame=start+sec*fps
            scene.frame_set(math.floor(frame),subframe=frame-math.floor(frame))
            bpy.context.evaluated_depsgraph_get().update()
            exact=[item["Lanes"][j][i] for j in range(9)]
            raw=trs_row(exact[:3],exact[3:6],exact[6:],item["Track"]["RotationOrder"])
            matrix=Matrix([raw[j:j+4] for j in range(0,16,4)]).transposed()
            predicted=pre@matrix@post
            actual=bone.matrix_basis.copy()
            pt,pq,ps=predicted.decompose();at,aq,ass=actual.decompose()
            # Source and importer may use different coordinate bases. The
            # captured exact FBX-ID importer correction accounts for that.
            re=pq.rotation_difference(aq).angle
            re=min(re,abs(2*math.pi-re));te=(pt-at).length;se=(ps-ass).length
            max_rot=max(max_rot,re);max_pos=max(max_pos,te);max_scale=max(max_scale,se)
            assert all(math.isfinite(x) for row in actual for x in row)
            transform_checks+=1
        assert max_rot<=.0001 and max_pos<=.00002 and max_scale<=.00002,(max_rot,max_pos,max_scale)
    frames=[]
    for frame in sorted({round(start+(end-start)*f) for f in (0,.25,.5,.75,1)}):
        scene.frame_set(frame);dg=bpy.context.evaluated_depsgraph_get();dg.update()
        digest=hashlib.sha256();count=0
        for o in sorted(meshes,key=lambda o:o.name):
            ev=o.evaluated_get(dg);mesh=ev.to_mesh()
            try:
                for v in mesh.vertices:
                    xyz=ev.matrix_world@v.co;assert all(math.isfinite(x) for x in xyz)
                    digest.update(struct.pack("<3f",*xyz));count+=1
            finally:ev.to_mesh_clear()
        assert count==expected["Vertices"],(count,expected["Vertices"])
        frames.append({"frame":frame,"sha":digest.hexdigest(),"vertices":count})
    assert len({f["sha"] for f in frames})>1
    return dict(armatures=len(arms),meshes=len(meshes),bones=len(arms[0].data.bones),fps=fps,transform_checks=transform_checks,
                max_rotation=max_rot,max_translation=max_pos,max_scale=max_scale,frames=frames,bones_verified={str(mid):v[1] for mid,v in seen.items()})
manifest=Path(sys.argv[sys.argv.index("--")+1]);expected=json.loads(manifest.read_text(encoding="utf-8"))
assert manifest.name==expected["File"]+".json";path=manifest.with_name(expected["File"])
assert path.is_file() and not path.is_symlink()
alternatives,binary=inspect_binary(path,expected)
print("ORDER BINARY "+json.dumps(binary),flush=True)
motion=import_proof(path,expected,alternatives)
print("ORDER BLENDER "+json.dumps(motion),flush=True)
