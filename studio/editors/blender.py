"""AgentDesk typed Blender adapter. Batch jobs and the dedicated live window share the same handlers."""
import bpy, json, math, os, sys, socket, threading, queue, traceback, time
from pathlib import Path
from mathutils import Vector
def reset():
    bpy.ops.object.select_all(action='SELECT')
    bpy.ops.object.delete(use_global=False)
def measure(objects,metric=True):
    pts=[ob.matrix_world @ Vector(corner) for ob in objects for corner in ob.bound_box]
    low=[min(p[i] for p in pts) for i in range(3)]
    high=[max(p[i] for p in pts) for i in range(3)]
    settings=bpy.context.scene.unit_settings
    scale=settings.scale_length if metric and settings.system!='NONE' else 1.0
    return dict(meshes=len(objects),triangles=sum(sum(len(p.vertices)-2 for p in ob.data.polygons) for ob in objects),
                bounds=[round((b-a)*scale,5) for a,b in zip(low,high)],bottom=round(low[2]*scale,5),units="m",up="Z")
def focus_meshes():
    objects=[o for o in bpy.context.scene.objects if o.type=='MESH']
    if not objects:return
    bpy.ops.object.select_all(action='DESELECT')
    for o in objects:o.select_set(True)
    bpy.context.view_layer.objects.active=objects[0]
    corners=[o.matrix_world@Vector(c) for o in objects for c in o.bound_box]
    mid=Vector([(min(p[i] for p in corners)+max(p[i] for p in corners))/2 for i in range(3)])
    for area in bpy.context.screen.areas if bpy.context.screen else []:
        if area.type=='VIEW_3D':
            space=area.spaces.active;space.region_3d.view_distance=max(measure(objects,False)['bounds'])*2.1
            space.region_3d.view_location=mid;space.shading.color_type='MATERIAL'
def preview(scene,objects,file):
    b=measure(objects,False)['bounds']; span=max(b)
    points=[o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    mid=Vector([(min(p[i] for p in points)+max(p[i] for p in points))/2 for i in range(3)])
    bpy.ops.object.camera_add(location=mid+Vector((2.9,-3.8,2.45))*span)
    cam=bpy.context.object; cam.rotation_euler=(mid-cam.location).to_track_quat('-Z','Y').to_euler()
    scene.camera=cam;cam.data.type='ORTHO';cam.data.ortho_scale=span*2.05
    scene.render.engine='CYCLES';scene.cycles.samples=12;scene.cycles.use_denoising=True
    scene.world.color=(0.22,0.25,0.28)
    for v,power,size in [((2,-3,4),420,3),((-3,-1,2),280,3),((1,3,3),620,2)]:
        bpy.ops.object.light_add(type='AREA',location=mid+Vector(v)*span)
        lamp=bpy.context.object;lamp.rotation_euler=(mid-lamp.location).to_track_quat('-Z','Y').to_euler()
        lamp.data.energy=power*span*span;lamp.data.shape='DISK';lamp.data.size=size*span
    scene.render.resolution_x=720;scene.render.resolution_y=560;scene.render.resolution_percentage=100
    scene.render.image_settings.file_format='PNG';scene.render.filepath=str(file);bpy.ops.render.render(write_still=True)
def process(req):
    if req['kind']=='focus':
        if bpy.data.is_dirty and bpy.data.filepath!=req['file']:raise ValueError('Save the current Blender scene first')
        if bpy.data.filepath!=req['file']:bpy.ops.wm.open_mainfile(filepath=req['file'])
        focus_meshes();return {'file':bpy.data.filepath}
    if req['kind']=='selection':
        return {'scene':bpy.context.scene.name,'file':bpy.data.filepath,'version':bpy.app.version_string,
                'selected':[{'name':o.name,'type':o.type} for o in bpy.context.selected_objects[:100]]}
    dest=Path(req['art']);asset=req['asset'];blend=dest/(asset+'.blend')
    if req.get('_live') and bpy.data.is_dirty:raise ValueError('Save the current Blender scene before running this editor job')
    if req['kind']=='blender_inspect':
        bpy.ops.wm.open_mainfile(filepath=str(blend));objects=[o for o in bpy.context.scene.objects if o.type=='MESH']
        return {**measure(objects),'version':bpy.app.version_string}
    imported=req['kind']=='blender_export_scene'
    if imported:bpy.ops.wm.open_mainfile(filepath=req['source'],load_ui=False)
    else:reset()
    dest.mkdir(parents=True,exist_ok=True)
    scene=bpy.context.scene
    if not imported:scene.unit_settings.system='METRIC';scene.unit_settings.scale_length=1
    palette={};objects=[o for o in scene.objects if o.type=='MESH'] if imported else []
    if imported and not objects:raise ValueError('No mesh objects in source scene')
    for part in req.get('parts',[]):
        center=part['center'];shape=part['shape']
        if shape=='box':bpy.ops.mesh.primitive_cube_add(size=1,location=center)
        elif shape=='cylinder':bpy.ops.mesh.primitive_cylinder_add(vertices=16,radius=.5,depth=1,location=center)
        else:bpy.ops.mesh.primitive_uv_sphere_add(segments=16,ring_count=8,radius=.5,location=center)
        ob=bpy.context.object;ob.name=part['name'];ob.dimensions=part['size']
        bpy.ops.object.transform_apply(location=False,rotation=False,scale=True)
        rgb=tuple(part['color'])
        if rgb not in palette:
            mat=bpy.data.materials.new('MAT_'+''.join('%02X'%round(c*255) for c in rgb))
            mat.diffuse_color=(*rgb,1);mat.use_nodes=True
            bs=mat.node_tree.nodes.get('Principled BSDF');bs.inputs['Base Color'].default_value=(*rgb,1);bs.inputs['Roughness'].default_value=.38
            palette[rgb]=mat
        ob.data.materials.append(palette[rgb]);objects.append(ob)
    bpy.context.view_layer.update();metrics=measure(objects)
    bpy.ops.object.select_all(action='DESELECT')
    for ob in objects:ob.select_set(True)
    bpy.context.view_layer.objects.active=objects[0]
    fbx=dest/(asset+'.fbx')
    bpy.ops.export_scene.fbx(filepath=str(fbx),use_selection=True,object_types={'MESH'},axis_forward='-Z',axis_up='Y',
                              apply_unit_scale=True,apply_scale_options='FBX_SCALE_UNITS',add_leaf_bones=False)
    preview(scene,objects,dest/'preview.png')
    focus_meshes()
    bpy.context.preferences.filepaths.save_version=0
    bpy.ops.wm.save_as_mainfile(filepath=str(blend))
    return {**metrics,'version':bpy.app.version_string,'materials':len({m.name for o in objects for m in o.data.materials if m}),'files':['Art/'+asset+'/'+f for f in [asset+'.blend',asset+'.fbx','preview.png']]}
def respond(req):
    try:return {'ok':True,'data':process(req)}
    except Exception as e:return {'ok':False,'error':str(e),'trace':traceback.format_exc()}
def main():
    args=sys.argv[sys.argv.index('--')+1:]
    if args[0]=='batch':
        req=json.loads(Path(args[1]).read_text(encoding='utf-8-sig'))
        Path(args[2]).write_text(json.dumps(respond(req),ensure_ascii=False),encoding='utf-8');return
    # All bpy work stays on the UI thread. The listening socket is loopback-only and session-scoped.
    identity=Path(args[1]);token=os.urandom(32).hex();q=queue.Queue()
    if bpy.data.filepath:focus_meshes()
    listener=socket.socket();listener.bind(('127.0.0.1',0));listener.listen(3)
    identity.write_text(json.dumps(dict(port=listener.getsockname()[1],token=token,pid=os.getpid(),protocol=2)),encoding='utf-8')
    def listen():
        while True:
            conn,_=listener.accept()
            try:
                conn.settimeout(10);req=json.loads(conn.makefile('rb').readline(1048576))
                if req.pop('token','')!=token:conn.close();continue
                req['_live']=True;q.put((conn,req))
            except Exception:conn.close()
    def tick():
        if not q.empty():
            conn,req=q.get()
            try:conn.sendall((json.dumps(respond(req))+'\n').encode())
            finally:conn.close()
        return .12
    threading.Thread(target=listen,daemon=True).start();bpy.app.timers.register(tick,persistent=True)
if __name__=='__main__':main()

