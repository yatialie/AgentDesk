'use strict';
const str=(description='',maxLength=6000)=>({type:'string',description,minLength:1,maxLength});
const name=str('ASCII workspace identifier',64);
const num=(min,max)=>({type:'number',minimum:min,maximum:max});
const arr=(items,maxItems,minItems=0)=>({type:'array',items,maxItems,minItems});
const xyz=(min,max)=>arr(num(min,max),3,3);
const obj=(properties,required=[])=>({type:'object',properties,required,additionalProperties:false});
const choice=(...values)=>({type:'string',enum:values});
const part=obj({name:str('mesh label',60),shape:choice('box','cylinder','sphere'),size:xyz(0.004,50),center:xyz(-50,50),color:xyz(0,1)},['name','shape','size','center','color']);
const tool=(name,description,properties={},required=[])=>({name,description,inputSchema:obj(properties,required)});
const handbook=require('./handbook.cjs');
const handbooks={roles:arr(choice(...handbook.roles),handbook.roles.length),software:arr(choice(...handbook.software),handbook.software.length)};
const work=obj({completed:{type:'integer',minimum:0,maximum:1000000000},total:{type:'integer',minimum:1,maximum:1000000000},unit:str('Counted unit, e.g. files, pages or tests',30)},['completed','total','unit']);
const collaborationTools=[
 tool('handbook_read','Read your effective role and client handbooks. Omit selections to resolve from assigned tasks.',{roles:handbooks.roles}),
 tool('workspace_inspect','Read the project directory, members, task graph and recent messages. Cursor is an event sequence.',{after:{type:'integer',minimum:0}}),
 tool('workspace_delta','Read a consistent desktop delta. Omit revision for the initial view.',{revision:{type:'integer',minimum:0},after:{type:'integer',minimum:0}}),
 tool('agent_join','Register or update your own workspace role.',{role:str('Role',100)},['role']),
 tool('inbox_read','Read directed messages and assignments for this member after a sequence cursor. Optionally wait for new activity.',{after:{type:'integer',minimum:0},wait_ms:{type:'integer',minimum:0,maximum:20000}}),
 tool('turn_sync','Read all new directed replies and claim their pending work in the current turn. Before asking, drain pages until more=false. Supply the turn_id from your prompt.',{turn_id:name}),
 tool('agent_message','Send a message to any member. request=true wakes a managed recipient for an answer. Native TRAE must include the current turn_id.',{to:name,text:str(),request:{type:'boolean'},turn_id:name},['to','text']),
 tool('task_assign','Create a task. Set requires_review to hold completion for desktop acceptance. Dependencies must already exist.',{id:name,title:str('',150),owner:name,detail:str(),depends:arr(name,12),requires_review:{type:'boolean'},roles:handbooks.roles},['id','title']),
 tool('task_update','Claim, start, block or deliver a task. While active, describe the current step in note. Supply work when units can be counted, or progress for a measured percent. When blocked describe what is needed. For tasks requiring acceptance, done plus a delivery note submits for review. A done update may include a final work count with completed equal to total.',{id:name,status:choice('open','active','blocked','done'),owner:name,note:str(),work,progress:{type:'integer',minimum:0,maximum:99}},['id','status']),
 tool('task_review','Desktop accepts or returns the displayed delivery. Use its submission event number. Include feedback when returning.',{id:name,submission:{type:'integer',minimum:1},decision:choice('accept','return'),note:str()},['id','submission','decision'])
];
const gameTools=[
 tool('blender_build','Build a multipart game mesh with Blender. Z-up, dimensions in meters, centers in world coordinates, RGB 0..1. Save blend, FBX and rendered preview. Returns job id.',{asset:name,parts:arr(part,100,1),request_id:name},['asset','parts','request_id']),
 tool('blender_inspect','Reopen the saved blend and measure meshes with Blender.',{asset:name,request_id:name},['asset','request_id']),
 tool('blender_export_scene','Export meshes from an existing .blend file inside this workspace in a separate Blender process. Creates a managed copy, FBX and preview.',{asset:name,source:str('Workspace-relative .blend file',512),request_id:name},['asset','source','request_id']),
 tool('editor_selection','Read live selection and active scene in the workspace editor window opened through AgentDesk.',{editor:choice('blender','unity')},['editor']),
 tool('unity_import','Import the workspace FBX into its Unity project, build a collider prefab, instantiate and save a test scene. Returns job id.',{asset:name,request_id:name},['asset','request_id']),
 tool('unity_inspect','Read the saved scene instance and prefab in Unity, measure renderer bounds, materials, collider and prefab GUID. Returns job id.',{asset:name,request_id:name},['asset','request_id']),
 tool('unreal_import','Import a workspace-relative FBX into a managed UE static mesh and placed instance in a saved test map.',{asset:name,source:str('Workspace-relative input FBX',512),collision:choice('imported','box'),request_id:name},['asset','source','request_id']),
 tool('unreal_inspect','Reopen saved UE map and measure XYZ bounds in metres, bottom, triangle count, material slots, collision and render an engine PNG.',{asset:name,request_id:name},['asset','request_id']),
 tool('unreal_review','Validate saved UE packages, source/version, dimensions in metres (X,Y,Z), grounding, budget and collision against independent readback.',{asset:name,bounds_m:xyz(.001,1000),max_triangles:{type:'integer',minimum:1,maximum:10000000},min_materials:{type:'integer',minimum:1,maximum:512},tolerance_m:num(.0001,.2),note:str()},['asset','bounds_m','max_triangles','min_materials','note']),
 tool('queue_stats','Summarize recorded queue, execution, and recovery durations in milliseconds.'),
 tool('job_get','Read editor job state, errors, verified output and measurement results.',{id:name},['id']),
 tool('asset_preview','Read the actual UE readback PNG or Blender-rendered PNG for a managed asset as an MCP image. Inspect the visible surfaces; one camera cannot establish hidden surfaces.',{asset:name},['asset']),
 tool('asset_inspect','Get workspace file references and the most recent editor evidence.',{asset:name},['asset']),
 tool('asset_review','Record an independent asset acceptance after Blender build, Unity import and Unity readback. Reject if measured size, collider, origin or material evidence fails.',{asset:name,height_m:num(0.01,50),tolerance_m:num(0.0001,0.2),note:str()},['asset','height_m','note'])
];
function validate(s,v,p='arguments'){
 const bad=()=>{throw Error('Invalid '+p+' ('+(s.enum?.join('|')||s.type)+')');};
 if(s.enum&&!s.enum.includes(v))bad();
 switch(s.type){
 case 'object':if(!v||typeof v!=='object'||Array.isArray(v))bad();for(const k of s.required||[])if(!(k in v))throw Error('Missing '+p+'.'+k);
 for(const k of Object.keys(v)){if(!Object.hasOwn(s.properties,k))throw Error('Unknown '+p+'.'+k);validate(s.properties[k],v[k],p+'.'+k);}break;
 case 'array':if(!Array.isArray(v)||v.length<s.minItems||v.length>s.maxItems)bad();v.forEach((x,i)=>validate(s.items,x,p+'['+i+']'));break;
 case 'string':if(typeof v!=='string'||(s.minLength&&v.trim().length<s.minLength)||v.length>s.maxLength)bad();break;
 case 'boolean':if(typeof v!=='boolean')bad();break;
 default:if(!Number.isFinite(v)||(s.type==='integer'&&!Number.isInteger(v))||v<s.minimum||v>s.maximum)bad();
 }
}
for(const t of [...collaborationTools,...gameTools])t.annotations={readOnlyHint:['handbook_read','workspace_inspect','inbox_read','editor_selection','job_get','asset_inspect','asset_preview'].includes(t.name),openWorldHint:false};
const tools=[...collaborationTools.map(t=>{
 if(!['handbook_read','task_assign'].includes(t.name))return t;
 return {...t,inputSchema:{...t.inputSchema,properties:{...t.inputSchema.properties,software:handbooks.software}}};
}),...gameTools];
const {hasGameTools}=require('./workspace-mode.cjs');
const toolsFor=info=>hasGameTools(info)?tools:collaborationTools;
module.exports={tools,toolsFor,validate};
