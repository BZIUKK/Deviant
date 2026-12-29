"""Independent Blender check of the ordinary-node rigid animated FBX; no armature substitution."""
import bpy, sys, math, hashlib, struct, json
from pathlib import Path
path=Path(sys.argv[sys.argv.index("--")+1])
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=str(path))
scene=bpy.context.scene
meshes=[o for o in scene.objects if o.type=="MESH"]
assert meshes and not any(o.type=="ARMATURE" for o in scene.objects)
animated=[o for o in scene.objects if o.animation_data and o.animation_data.action]
assert animated and all(o.type=="EMPTY" for o in animated)
assert any("node-316618" in o.name and "BROOM" in o.animation_data.action.name for o in animated)
start=min(o.animation_data.action.frame_range[0] for o in animated)
end=max(o.animation_data.action.frame_range[1] for o in animated)
assert end>start
rows=[]
for frame in (round(start),round((start+end)/2),round(end)):
    scene.frame_set(frame)
    dg=bpy.context.evaluated_depsgraph_get(); dg.update()
    digest=hashlib.sha256(); count=0
    roots=[]
    for obj in sorted(meshes,key=lambda o:o.name):
        evaluated=obj.evaluated_get(dg); mesh=evaluated.to_mesh()
        assert all(math.isfinite(x) for row in evaluated.matrix_world for x in row)
        try:
            for vertex in mesh.vertices:
                co=evaluated.matrix_world @ vertex.co
                assert all(math.isfinite(x) for x in co)
                digest.update(struct.pack("<3f",*co)); count+=1
        finally:
            evaluated.to_mesh_clear()
    for obj in animated:
        roots.append({"name":obj.name,"translation":list(obj.matrix_world.translation)})
    rows.append({"frame":frame,"vertices":count,"sha256":digest.hexdigest(),"animatedNodes":roots})
assert len({r["sha256"] for r in rows})==3 and len({r["vertices"] for r in rows})==1
result={"meshCount":len(meshes),"animatedEmptyCount":len(animated),"armatures":0,
        "frameRange":[float(start),float(end)],"fps":scene.render.fps/scene.render.fps_base,"frames":rows}
print(json.dumps(result,indent=2))
