using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AgentDeskStudio {
[InitializeOnLoad] public static class DeskUnity {
    [Serializable] public class Request {public string kind,asset,fbx,token;}
    [Serializable] class Endpoint {public int port,pid;public string token;}
    [Serializable] public class Result {public bool ok,collider;public string error,version,guid,prefab,scene,asset;public float height,bottom,sizeX,sizeZ;public int meshes,materialSlots,triangles;public string[] materialNames;public Vector3 colliderCenter,colliderSize;}
    static readonly ConcurrentQueue<Action> pending=new ConcurrentQueue<Action>();
    static string Root {get{return Directory.GetParent(Application.dataPath).FullName;}}
    static DeskUnity(){
        if(Application.isBatchMode)return;
        var marker=Path.Combine(Root,"ProjectSettings","AgentDeskPipe.txt");
        if(!File.Exists(marker))return;
        var pipe=File.ReadAllText(marker).Trim();if(!pipe.StartsWith("agentdesk-"))return;
        var options=Environment.GetCommandLineArgs();int pos=Array.IndexOf(options,"-agentDeskAsset");
        if(pos>=0&&pos+1<options.Length)EditorApplication.delayCall+=()=>{try{Focus(options[pos+1]);}catch(Exception e){Debug.LogWarning(e.Message);}};
        EditorApplication.update+=()=>{if(pending.TryDequeue(out var action))action();};
        var endpoint=Path.Combine(Root,"Library","AgentDeskLive.json");
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var token=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
        File.WriteAllText(endpoint,JsonUtility.ToJson(new Endpoint{port=((IPEndPoint)listener.LocalEndpoint).Port,token=token,pid=System.Diagnostics.Process.GetCurrentProcess().Id}));
        AssemblyReloadEvents.beforeAssemblyReload+=()=>listener.Stop();
        EditorApplication.quitting+=()=>listener.Stop();
        var thread=new Thread(()=>Listen(listener,token)){IsBackground=true};thread.Start();
    }
    static void Listen(TcpListener listener,string token){
        while(true){try{using(var client=listener.AcceptTcpClient())using(var server=client.GetStream()){
            client.ReceiveTimeout=10000;using(var reader=new StreamReader(server,Encoding.UTF8,false,4096,true))using(var writer=new StreamWriter(server,new UTF8Encoding(false),4096,true)){
                var line=reader.ReadLine();if(line==null)continue;
                string result=null;using(var done=new ManualResetEvent(false)){
                    pending.Enqueue(()=>{try{var req=JsonUtility.FromJson<Request>(line);result=req!=null&&req.token==token?Handle(line):"{\"ok\":false,\"error\":\"Invalid session\"}";}catch(Exception e){result=JsonUtility.ToJson(new Result{error=e.Message});}finally{done.Set();}});done.WaitOne();
                }
                writer.WriteLine(result);writer.Flush();
            }
        }}catch(ThreadAbortException){return;}catch(SocketException){return;}catch(ObjectDisposedException){return;}catch(Exception){Thread.Sleep(120);}}
    }
    public static void Batch(){
        var input=Environment.GetEnvironmentVariable("AGENTDESK_INPUT");var output=Environment.GetEnvironmentVariable("AGENTDESK_OUTPUT");
        File.WriteAllText(output,Handle(File.ReadAllText(input)),new UTF8Encoding(false));
    }
    static string Handle(string line){
        var request=JsonUtility.FromJson<Request>(line);
        if(request!=null&&request.kind=="selection")return JsonUtility.ToJson(new SelectionData{scene=SceneManager.GetActiveScene().path,selected=Selection.objects.Select(o=>o.name).Take(100).ToArray(),version=Application.unityVersion});
        try{return JsonUtility.ToJson(Execute(JsonUtility.FromJson<Request>(line)));}
        catch(Exception ex){return JsonUtility.ToJson(new Result{ok=false,error=ex.ToString()});}
    }
    [Serializable] class SelectionData {public bool ok=true;public string scene,version;public string[] selected;}
    static void Focus(string asset){
        if(!System.Text.RegularExpressions.Regex.IsMatch(asset,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$"))throw new ArgumentException("Invalid id");
        if(SceneManager.GetActiveScene().isDirty)throw new Exception("请先保存当前场景。");
        var scene=EditorSceneManager.OpenScene("Assets/AgentDesk/"+asset+"/"+asset+".unity");
        Selection.activeGameObject=scene.GetRootGameObjects().FirstOrDefault();
        if(SceneView.lastActiveSceneView)SceneView.lastActiveSceneView.FrameSelected();
    }
    static Result Execute(Request r){
        if(r==null||!System.Text.RegularExpressions.Regex.IsMatch(r.asset??"",@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$"))throw new ArgumentException("Invalid asset id");
        var folder="Assets/AgentDesk/"+r.asset;var model=folder+"/"+r.asset+".fbx";
        var prefab=folder+"/"+r.asset+".prefab";var scenePath=folder+"/"+r.asset+".unity";
        if(r.kind=="focus"){Focus(r.asset);return new Result{ok=true,asset=r.asset};}
        if(r.kind=="unity_import"){
            if(!Application.isBatchMode && SceneManager.GetActiveScene().isDirty)throw new Exception("Save the current scene before importing.");
            Directory.CreateDirectory(Path.Combine(Root,folder));
            var expected=Path.GetFullPath(Path.Combine(Root,"..","Art",r.asset,r.asset+".fbx"));
            if(!string.Equals(expected,Path.GetFullPath(r.fbx),StringComparison.OrdinalIgnoreCase))throw new Exception("Unexpected source path");
            File.Copy(expected,Path.Combine(Root,model),true);AssetDatabase.Refresh();
            AssetDatabase.ImportAsset(model,ImportAssetOptions.ForceSynchronousImport);
            var source=AssetDatabase.LoadAssetAtPath<GameObject>(model);if(!source)throw new Exception("FBX import failed");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            var wrapper=new GameObject(r.asset);var child=(GameObject)PrefabUtility.InstantiatePrefab(source);
            child.transform.SetParent(wrapper.transform,false);
            var bounds=BoundsOf(wrapper);var col=wrapper.AddComponent<BoxCollider>();col.center=bounds.center;col.size=bounds.size;
            PrefabUtility.SaveAsPrefabAsset(wrapper,prefab);UnityEngine.Object.DestroyImmediate(wrapper);
            var saved=AssetDatabase.LoadAssetAtPath<GameObject>(prefab);PrefabUtility.InstantiatePrefab(saved);
            if(!EditorSceneManager.SaveScene(SceneManager.GetActiveScene(),scenePath))throw new Exception("Scene save failed");
            AssetDatabase.SaveAssets();
        }else if(r.kind!="unity_inspect")throw new ArgumentException("Unsupported Unity operation");
        if(!Application.isBatchMode && SceneManager.GetActiveScene().isDirty)throw new Exception("Save current scene before readback.");
        var scene=EditorSceneManager.OpenScene(scenePath,OpenSceneMode.Single);
        var instance=scene.GetRootGameObjects().First(o=>PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(o)==prefab);
        var b=BoundsOf(instance);var filters=instance.GetComponentsInChildren<MeshFilter>();var renderers=instance.GetComponentsInChildren<Renderer>();
        var box=instance.GetComponent<BoxCollider>();
        return new Result{ok=true,asset=r.asset,version=Application.unityVersion,guid=AssetDatabase.AssetPathToGUID(prefab),
            scene=scenePath,prefab=prefab,height=b.size.y,bottom=b.min.y,meshes=filters.Length,
            collider=box!=null,sizeX=b.size.x,sizeZ=b.size.z,colliderCenter=box?box.bounds.center:Vector3.zero,colliderSize=box?box.bounds.size:Vector3.zero,
            materialNames=renderers.SelectMany(x=>x.sharedMaterials).Where(m=>m).Select(m=>m.name).Distinct().ToArray(),
            triangles=filters.Sum(f=>Enumerable.Range(0,f.sharedMesh.subMeshCount).Sum(i=>(int)f.sharedMesh.GetIndexCount(i)/3)),
            materialSlots=renderers.Sum(x=>x.sharedMaterials.Count(m=>m!=null))};
    }
    static Bounds BoundsOf(GameObject go){var rs=go.GetComponentsInChildren<Renderer>();if(rs.Length==0)throw new Exception("Missing renderers");var b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);return b;}
}}

