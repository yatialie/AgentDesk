"""Run inside UnrealEditor-Cmd, in the space-owned content-only project."""
import json
import re
import os
import traceback
from pathlib import Path
import unreal as ue

def require(value, message):
    if not value:
        raise RuntimeError(message)
    return value

def apply_named_palette(mesh, folder):
    # Studio models may encode an sRGB palette in their FBX slot names.
    for index, slot in enumerate(mesh.static_materials):
        name = str(slot.material_slot_name)
        match = re.fullmatch(r'MAT_([0-9A-Fa-f]{6})',name)
        if not match:
            continue
        rgb = [int(match[1][i:i+2],16)/255.0 for i in (0,2,4)]
        color = [v/12.92 if v<=0.04045 else ((v+0.055)/1.055)**2.4 for v in rgb]
        asset_name = 'M_' + name[4:]
        material = ue.EditorAssetLibrary.load_asset(folder+'/'+asset_name) if ue.EditorAssetLibrary.does_asset_exist(folder+'/'+asset_name) else None
        if not material:
            material = ue.AssetToolsHelpers.get_asset_tools().create_asset(asset_name,folder,ue.Material,ue.MaterialFactoryNew())
            node = ue.MaterialEditingLibrary.create_material_expression(material,ue.MaterialExpressionConstant3Vector)
            node.set_editor_property('constant',ue.LinearColor(*color,1))
            ue.MaterialEditingLibrary.connect_material_property(node,'',ue.MaterialProperty.MP_BASE_COLOR)
            ue.MaterialEditingLibrary.recompile_material(material)
            require(ue.EditorAssetLibrary.save_loaded_asset(material,False),'Cannot save palette')
        mesh.set_material(index,material)

def make_preview(mesh_actor, center, extent, request):
    actors = ue.get_editor_subsystem(ue.EditorActorSubsystem)
    world = ue.get_editor_subsystem(ue.UnrealEditorSubsystem).get_editor_world()
    span = max(extent.x, extent.y, extent.z) * 2
    pos = center + ue.Vector(span * 1.4, span * 1.8, span * 1.1)
    camera = actors.spawn_actor_from_class(ue.SceneCapture2D, pos, ue.MathLibrary.find_look_at_rotation(pos, center), transient=True)
    light = actors.spawn_actor_from_class(ue.PointLight, pos, transient=True)
    try:
        light.light_component.set_mobility(ue.ComponentMobility.MOVABLE)
        light.light_component.set_intensity(0.012 * span * span)
        light.light_component.set_attenuation_radius(span*7)
        target = ue.RenderingLibrary.create_render_target2d(world, 640, 480, ue.TextureRenderTargetFormat.RTF_RGBA8)
        capture = camera.capture_component2d
        capture.set_editor_property('texture_target', target)
        capture.set_editor_property('projection_type', ue.CameraProjectionMode.ORTHOGRAPHIC)
        capture.set_editor_property('ortho_width', span * 1.65)
        capture.set_editor_property('capture_source', ue.SceneCaptureSource.SCS_FINAL_COLOR_LDR)
        ue.SystemLibrary.execute_console_command(world,'Editor.AsyncAssetCompilationFinishAll')
        settings = capture.post_process_settings
        for prop, value in [('auto_exposure_min_brightness',1.0),('auto_exposure_max_brightness',1.0),('bloom_intensity',0.0)]:
            settings.set_editor_property('override_'+prop, True)
            settings.set_editor_property(prop, value)
        capture.set_editor_property('post_process_settings',settings)
        capture.capture_scene()
        output = Path(request['preview'])
        ue.RenderingLibrary.export_render_target(world, target, str(output.parent), output.name)
        require(output.is_file() and output.read_bytes()[:8] == b'\x89PNG\r\n\x1a\n', 'UE did not export PNG')
    finally:
        actors.destroy_actor(camera)
        actors.destroy_actor(light)

def work(r):
    name = r['asset'].replace('-', '_')
    # Use the exact asset id as directory; Unreal package names disallow hyphens.
    # Hex preserves distinct workspace identifiers even on case-insensitive filesystems.
    folder = '/Game/AgentDesk/A' + r['asset'].encode('ascii').hex()
    mesh_name = 'SM_' + name
    mesh_path = folder + '/' + mesh_name
    level_path = folder + '/Map_' + name
    levels = ue.get_editor_subsystem(ue.LevelEditorSubsystem)
    actors = ue.get_editor_subsystem(ue.EditorActorSubsystem)
    meshes = ue.get_editor_subsystem(ue.StaticMeshEditorSubsystem)
    if r['kind'] == 'unreal_import':
        options = ue.FbxImportUI()
        options.set_editor_property('import_mesh', True)
        options.set_editor_property('import_as_skeletal', False)
        options.set_editor_property('automated_import_should_detect_type', False)
        options.set_editor_property('mesh_type_to_import', ue.FBXImportType.FBXIT_STATIC_MESH)
        options.set_editor_property('import_materials',True)
        options.static_mesh_import_data.set_editor_property('combine_meshes', True)
        options.static_mesh_import_data.set_editor_property('convert_scene', True)
        options.static_mesh_import_data.set_editor_property('convert_scene_unit', True)
        task = ue.AssetImportTask()
        for k,v in dict(filename=r['sourceFile'], destination_path=folder, destination_name=mesh_name, automated=True, replace_existing=True, save=True, options=options).items():
            task.set_editor_property(k,v)
        ue.AssetToolsHelpers.get_asset_tools().import_asset_tasks([task])
        mesh = require(ue.EditorAssetLibrary.load_asset(mesh_path), 'FBX import failed: '+str(task.imported_object_paths))
        apply_named_palette(mesh,folder)
        if r.get('collision')=='box':
            meshes.remove_collisions(mesh)
        if not meshes.get_simple_collision_count(mesh):
            meshes.add_simple_collisions(mesh, ue.ScriptingCollisionShapeType.BOX)
        require(ue.EditorAssetLibrary.save_loaded_asset(mesh, False), 'Cannot save static mesh')
        if ue.EditorAssetLibrary.does_asset_exist(level_path):
            require(levels.load_level(level_path), 'Cannot open the test map')
        else:
            require(levels.new_level(level_path, False), 'Cannot create the test map')
        existing = [a for a in actors.get_all_level_actors() if a.get_actor_label() == mesh_name]
        instance = existing[0] if existing else actors.spawn_actor_from_object(mesh, ue.Vector(0,0,0))
        instance.static_mesh_component.set_static_mesh(mesh)
        instance.set_actor_label(mesh_name)
        if not any(a.get_actor_label()=='AgentDesk Key' for a in actors.get_all_level_actors()):
            key=actors.spawn_actor_from_class(ue.DirectionalLight,ue.Vector(0,0,250),ue.Rotator(0,-48,45))
            key.set_actor_label('AgentDesk Key')
            key.light_component.set_mobility(ue.ComponentMobility.MOVABLE)
            key.light_component.set_intensity(4)
        if not any(a.get_actor_label()=='AgentDesk Fill' for a in actors.get_all_level_actors()):
            fill=actors.spawn_actor_from_class(ue.SkyLight,ue.Vector(0,0,150))
            fill.set_actor_label('AgentDesk Fill')
            fill.light_component.set_mobility(ue.ComponentMobility.MOVABLE)
        require(levels.save_current_level(), 'Cannot save the test map')
    else:
        require(levels.load_level(level_path), 'Cannot independently reopen saved map')
    mesh = require(ue.EditorAssetLibrary.load_asset(mesh_path), 'Missing static mesh')
    instances = [a for a in actors.get_all_level_actors() if isinstance(a,ue.StaticMeshActor) and a.static_mesh_component.static_mesh == mesh]
    require(len(instances)==1, 'Expected one saved mesh instance')
    actor = instances[0]
    center, extent = actor.get_actor_bounds(False)
    triangles = mesh.get_num_triangles(0)
    result = dict(version=ue.SystemLibrary.get_engine_version(), mesh=mesh_path, level=level_path, asset=r['asset'],
                  bounds=[round(v*0.02,6) for v in [extent.x,extent.y,extent.z]], bottom=round((center.z-extent.z)/100,6),
                  triangles=triangles, materialNames=[str(m.material_slot_name) for m in mesh.static_materials],
                  collisions=meshes.get_simple_collision_count(mesh), source=r['source'], instances=len(instances))
    bounds=mesh.get_bounding_box()
    def vector_cm(v):
        return [round(v.x,4),round(v.y,4),round(v.z,4)]
    result['localMinCm']=vector_cm(bounds.min)
    result['localMaxCm']=vector_cm(bounds.max)
    result['originWorldCm']=vector_cm(actor.get_actor_location())
    agg=mesh.get_editor_property('body_setup').get_editor_property('agg_geom')
    result['simpleBoxes']=[dict(centerCm=vector_cm(b.get_editor_property('center')),sizeCm=[round(b.get_editor_property(k),4) for k in ('x','y','z')]) for b in agg.get_editor_property('box_elems')]
    result['convexCount']=len(agg.get_editor_property('convex_elems'))
    if r['kind']=='unreal_inspect':
        # Sweep a small bumper from the approach side through the saved static mesh.
        lateral = ue.Vector(0,extent.y + 70,0) if extent.x >= extent.y else ue.Vector(extent.x + 70,0,0)
        half = max(0.1,min(5.0,extent.z * 0.4))
        hit = ue.SystemLibrary.box_trace_single_for_objects(ue.get_editor_subsystem(ue.UnrealEditorSubsystem).get_editor_world(),center-lateral,center+lateral,ue.Vector(half,half,half),ue.Rotator(),[ue.ObjectTypeQuery.OBJECT_TYPE_QUERY1],False,[],ue.DrawDebugTrace.NONE,True)
        result['sweepBlocked'] = False
        if hit:
            info = hit.to_tuple()
            result['sweepBlocked'] = bool(info[0] and info[9] == actor)
            result['sweepDistanceCm'] = round(float(info[3]),4)
        make_preview(actor,center,extent,r)
        result['preview']='Art/'+r['asset']+'/unreal-preview.png'
    return result

if __name__=='__main__':
    dest=Path(os.environ['AGENTDESK_OUTPUT'])
    try:
        receipt={'ok':True,'data':work(json.loads(Path(os.environ['AGENTDESK_INPUT']).read_text(encoding='utf-8-sig')))}
    except Exception:
        receipt={'ok':False,'error':traceback.format_exc()}
        ue.log_error(receipt['error'])
    temp=dest.with_suffix('.writing')
    temp.write_text(json.dumps(receipt),encoding='utf-8')
    temp.replace(dest)
