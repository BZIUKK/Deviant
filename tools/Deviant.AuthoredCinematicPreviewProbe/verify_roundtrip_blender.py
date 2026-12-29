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
        assert depth<48 and nodes<100000
        end,count,prop_bytes,nlen = struct.unpack("<IIIB",take(13,bound))
        if not end:
            assert (count,prop_bytes,nlen)==(0,0,0)
            return None
        nodes += 1
        assert pos+nlen<=end<=bound and count<=100000
        name=take(nlen,end).decode("ascii")
        p_end=pos+prop_bytes
        assert p_end<=end
        relevant=(parent=="AnimationCurve" or name in ("Objects","Connections","Takes","AnimationStack","AnimationLayer","AnimationCurve","AnimationCurveNode","Model","Properties70","P","C","Current","Take","LocalTime","ReferenceTime"))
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
        return {p[1][0]:p[1][-1] for p in child(n,"Properties70")[2] if p[0]=="P"}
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
    assert sp["DeviantAnimationSkeleton" if expected["Kind"]=="rigged" else "DeviantAnimationHierarchy"]==expected["Target"]
    assert sp["LocalStart"]==sp["ReferenceStart"]==0
    assert sp["LocalStop"]==sp["ReferenceStop"]==expected["StopTick"]
    assert vals(root["Takes"],"Current")==[expected["Name"]]
    take_node=child(root["Takes"],"Take")
    assert vals(take_node,"LocalTime")==vals(take_node,"ReferenceTime")==[0,expected["StopTick"]]
    model_list=by_kind["Model"]
    tracks=expected["Tracks"]
    if expected["Kind"]=="rigged":
        models=[m for m in model_list if m[1][2]=="LimbNode"]
        assert len(models)==expected["Nodes"]==len(tracks)
        assert [m[1][1].split("\x00\x01")[0] for m in models]==[t["Target"] for t in tracks]
        model_track={m[1][0]:t for m,t in zip(models,tracks)}
        assert by_kind["Deformer"]
    else:
        assert not any(m[1][2]=="LimbNode" for m in model_list) and not by_kind["Deformer"]
        keymap={properties(m).get("DeviantSourceNodeKey"):m[1][0] for m in model_list}
        model_track={keymap[t["Target"]]:t for t in tracks}
        assert len(model_track)==len(tracks)
    connections=[tuple(c[1]) for c in root["Connections"][2] if c[0]=="C"]
    assert ("OO",layer[1][0],stack[1][0]) in connections
    by_child=defaultdict(list)
    for edge in connections: by_child[edge[1]].append(edge)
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
        for e in connections:
            if e[0]!="OP" or e[2]!=cid: continue
            _,curve_id,_,axis=e
            assert axis in ("d|X","d|Y","d|Z") and axis not in axes and curve_id not in all_curves
            axes.add(axis); all_curves.add(curve_id)
            curve=objects_by_id[curve_id]; assert curve[0]=="AnimationCurve"
            key_count,traw=array(curve,"KeyTime",b"l")
            value_count,vraw=array(curve,"KeyValueFloat",b"f")
            assert key_count==value_count==track["Keys"]>=2
            assert hashlib.sha256(traw).hexdigest()==track["TimeSha256"]
            times=[x[0] for x in struct.iter_unpack("<q",traw)]
            values=[x[0] for x in struct.iter_unpack("<f",vraw)]
            assert times[0]==0 and times[-1]==expected["StopTick"] and all(a<b for a,b in zip(times,times[1:]))
            assert all(math.isfinite(v) for v in values)
            assert array(curve,"KeyAttrFlags",b"i")== (1,struct.pack("<i",4))
            assert array(curve,"KeyAttrRefCount",b"i")== (1,struct.pack("<i",key_count))
            assert array(curve,"KeyAttrDataFloat",b"f")== (4,b"\x00"*16)
            time_count+=key_count; changing+=int(min(values)!=max(values))
            value_hasher.update(traw);value_hasher.update(vraw)
        assert axes=={"d|X","d|Y","d|Z"}
    assert len(all_groups)==len(tracks)*3 and len(all_curves)==len(tracks)*9==len(by_kind["AnimationCurve"])
    assert changing>0
    assert not by_kind["Video"] and not by_kind["Texture"]
    return dict(curves=len(all_curves),key_values=time_count,changing_curves=changing,
                channel_sha256=value_hasher.hexdigest(),stop_tick=expected["StopTick"],node_count=nodes)

def import_motion(path,expected):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    result=bpy.ops.import_scene.fbx(filepath=str(path))
    assert "FINISHED" in result
    scene=bpy.context.scene
    meshes=[o for o in scene.objects if o.type=="MESH"]
    arms=[o for o in scene.objects if o.type=="ARMATURE"]
    animated=[o for o in scene.objects if o.animation_data and o.animation_data.action]
    assert meshes and animated and len(meshes)==expected["MeshCount"]
    assert all(expected["Name"] in o.animation_data.action.name for o in animated)
    if expected["Kind"]=="rigged":
        assert len(arms)==1 and len(arms[0].data.bones)==expected["Nodes"]
        assert arms[0] in animated and all(any(m.type=="ARMATURE" for m in o.modifiers) for o in meshes)
    else:
        assert not arms and all(o.type=="EMPTY" for o in animated)
        assert len(animated)==len(expected["Tracks"])
    start=min(o.animation_data.action.frame_range[0] for o in animated)
    end=max(o.animation_data.action.frame_range[1] for o in animated)
    fps=scene.render.fps/scene.render.fps_base
    assert end>start and abs((end-start)/fps-expected["Duration"])<=1.01/fps
    frames=[]
    for frame in sorted({round(start+(end-start)*f) for f in (0,.25,.5,.75,1)}):
        scene.frame_set(frame)
        dg=bpy.context.evaluated_depsgraph_get();dg.update()
        digest=hashlib.sha256();count=0
        for o in sorted(meshes,key=lambda o:o.name):
            ev=o.evaluated_get(dg); mesh=ev.to_mesh()
            try:
                assert all(math.isfinite(x) for row in ev.matrix_world for x in row)
                for v in mesh.vertices:
                    xyz=ev.matrix_world @ v.co
                    assert all(math.isfinite(x) for x in xyz)
                    digest.update(struct.pack("<3f",*xyz));count+=1
            finally:ev.to_mesh_clear()
        for arm in arms:
            assert all(math.isfinite(x) for bone in arm.pose.bones for row in bone.matrix for x in row)
        assert count==expected["Vertices"],(count,expected["Vertices"])
        frames.append(dict(frame=frame,vertices=count,sha256=digest.hexdigest()))
    assert len({f["sha256"] for f in frames})>=2
    return dict(meshes=len(meshes),armatures=len(arms),bones=sum(len(a.data.bones) for a in arms),
                animated_objects=len(animated),fps=fps,frame_range=[float(start),float(end)],frames=frames)

manifest=Path(sys.argv[sys.argv.index("--")+1])
expected=json.loads(manifest.read_text(encoding="utf-8"))
assert manifest.name==expected["File"]+".json"
path=manifest.with_name(expected["File"])
assert path.parent==manifest.parent and path.is_file() and not path.is_symlink()
binary=inspect_binary(path,expected)
print("ROUNDTRIP BINARY "+json.dumps(binary),flush=True)
motion=import_motion(path,expected)
print("ROUNDTRIP BLENDER "+json.dumps(dict(file=path.name,sha256=expected["Sha256"],binary=binary,motion=motion)),flush=True)
