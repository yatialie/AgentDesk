using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
namespace AgentDesk;
public partial class StudioWindow:Window {
    StudioClient? client;
    string? space;
    JsonObject? snapshot;
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(5)};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(35)};
    FileSystemWatcher? watcher;
    long cursor,revision=-1,assetRequest,selectionRequest;
    bool updating,dirty,blocked;
    string assetStamp="";
    int doneCount;
    readonly Dictionary<string,JsonNode> taskData=new();
    readonly Dictionary<string,ListBoxItem> taskRows=new(),jobRows=new();
    readonly Dictionary<string,TextBlock> memberRows=new();
    readonly Dictionary<string,JsonNode?> assetDetails=new();
    static string V(JsonNode? n,string k)=>n?[k]?.ToString()??"";
    static JsonArray A(JsonNode? n,string k)=>n?[k] as JsonArray??new();
    static Brush B(string s)=>(Brush)new BrushConverter().ConvertFromString(s)!;
    static TextBlock Txt(string text,double size=13,string color="#DBE5E1")=>new(){Text=text,FontSize=size,Foreground=B(color),TextWrapping=TextWrapping.Wrap};
    static void Alert(string text)=>MessageBox.Show(text,"AgentDesk",MessageBoxButton.OK,MessageBoxImage.Information);
    public StudioWindow(string? initialSpace=null){
        InitializeComponent();
        mode=initialSpace!=null?"studio":LastMode();
        ApplyMode();
        Home.Inspect+=InspectTask;
        Home.InspectActivity+=text=>ShowText("Agent 活动详情",text);
        bool loadedCatalog=false;
        Loaded+=async(_,_)=>{await LoadSpaces(initialSpace);loadedCatalog=true;clock.Start();};
        Activated+=async(_,_)=>{if(loadedCatalog)await LoadSpaces(SelectedId);};
        clock.Tick+=async(_,_)=>await Refresh();
        debounce.Tick+=async(_,_)=>{debounce.Stop();await Refresh();};
        Closed+=(_,_)=>{listRequest++;selectionRequest++;clock.Stop();debounce.Stop();watcher?.Dispose();watcher=null;client?.Dispose();client=null;};
    }
    static string? ReplayFolder(string? id)=>id switch{
        "replay"=>Path.Combine(AppContext.BaseDirectory,"showcase"),
        "ue-replay"=>Path.Combine(AppContext.BaseDirectory,"UE实测"),
        "handbook-replay"=>Path.Combine(AppContext.BaseDirectory,"手册实测"),
        _=>null};
    void SpaceChanged(object sender,SelectionChangedEventArgs e)=>SelectLibraryRow();
    async void SelectLibraryRow(){
        if(updatingLibrary)return;
        UpdateLibraryActions();
        var id=TrashView?null:(Spaces.SelectedItem as ListBoxItem)?.Tag as string;
        if(id==space){
            if(id!=null && ReplayFolder(id)==null && SelectedSpace is { } selected)TitleText.Text=V(selected,"Title");
            return;
        }
        var request=++selectionRequest;
        bool details=WorkspaceTools.IsVisible;
        watcher?.Dispose();watcher=null;space=id;client?.Dispose();client=null;ClearView();
        Message.Clear();TitleText.Text="选择工作空间";Status.Text="";SetWorkspaceView(details);
        if(id==null)return;
        try{
            if(ReplayFolder(id) is string replay){
                var demo=JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(replay,"workspace.json")))!.AsObject();
                if(selectionRequest!=request)return;Render(demo,true);return;
            }
            var conn=new StudioClient(id);client=conn;await conn.Connect();
            if(selectionRequest!=request)return;Watch(id);await Refresh();
        }catch(Exception err){if(selectionRequest==request)Status.Text=err.Message;}
    }
    void ClearView(){
        Home.Reset();PublishTask.IsEnabled=false;
        cursor=0;revision=-1;assetStamp="";assetRequest++;snapshot=null;blocked=false;doneCount=0;
        taskData.Clear();taskRows.Clear();jobRows.Clear();memberRows.Clear();assetDetails.Clear();
        Events.Items.Clear();Tasks.Items.Clear();Jobs.Items.Clear();Members.Children.Clear();
        Recipients.Items.Clear();Assets.Items.Clear();Preview.Source=null;
    }
    void Watch(string id){
        var watch=new FileSystemWatcher(Path.Combine(StudioRuntime.Root,id),"space.signal");
        void Changed(object sender,FileSystemEventArgs e)=>Dispatcher.BeginInvoke(new Action(()=>{
            if(watcher!=watch)return;
            if(!debounce.IsEnabled)debounce.Start();
        }));
        watch.Changed+=Changed;watch.Created+=Changed;watch.Renamed+=(s,e)=>Changed(s,e);
        watcher=watch;watch.EnableRaisingEvents=true;
    }
    async Task Refresh(){
        if(client==null)return;
        dirty=true;if(updating)return;
        updating=true;
        try{
            while(dirty && client is StudioClient c){
                dirty=false;
                var args=new Dictionary<string,long>{{"after",cursor}};
                if(revision>=0)args["revision"]=revision;
                try{
                    var node=(await c.Tool("workspace_delta",args)).AsObject();
                    if(c!=client)continue;
                    if(node["reset"]?.GetValue<bool>()==true && revision>=0)ClearView();
                    Render(node,false);
                    revision=node["revision"]!.GetValue<long>();
                    dirty|=node["moreEvents"]?.GetValue<bool>()==true;
                }catch(Exception e){if(c==client)Status.Text=e.Message;}
            }
        }finally{updating=false;}
    }
    static ListBoxItem Row(string label,string detail,string color,string full,object? tag=null){
        var panel=new StackPanel();panel.Children.Add(Txt(label,12,color));
        var body=Txt(detail.Replace("\r"," ").Replace("\n","  "),13);body.TextWrapping=TextWrapping.NoWrap;body.TextTrimming=TextTrimming.CharacterEllipsis;panel.Children.Add(body);
        return new ListBoxItem{Content=panel,ToolTip=full.Length<=400?full:full[..400]+"…",Tag=tag??full};
    }
    void Render(JsonObject n,bool replay){
        if(n["space"]!=null){
            snapshot=new JsonObject{["space"]=n["space"]!.DeepClone()};TitleText.Text=!replay&&SelectedSpace is { } row?V(row,"Title"):V(n["space"],"Title");
            if(Studio)Editors.Text=replay?"实测记录随包保存":(V(n["editors"],"blender")!=""?"Blender 已安装":"Blender 未发现")+"  ·  "+(V(n["editors"],"unity")!=""?"Unity 已安装":"Unity 未发现")+"  ·  "+(V(n["editors"],"unreal")!=""?"UE 已安装":"UE 未发现");
        }
        foreach(var e in A(n,"events")){
            var who=V(e,"actor");var seq=e!["seq"]!.GetValue<long>();if(seq<=cursor)continue;cursor=seq;
            var target=V(e,"target");var title=V(e,"title");var body=V(e,"body");
            var label=DateTimeOffset.Parse(V(e,"at")).ToLocalTime().ToString("HH:mm:ss")+"    "+who+(target!=""?"  →  "+target:"")+"   /   "+title;
            var color=who=="TRAE"?"#AACFFF":who=="Codex"?"#AFE7BD":who=="Unity"||who=="Blender"||who=="Unreal Engine"?"#E4C390":"#BCC8C5";
            var turn=V(e,"turn_id");var detail=label+"\n\n"+body;
            Events.Items.Insert(0,Row(label,body,color,detail,turn.Length==0?detail:new TurnRecord(who,turn,detail)));
            if(Events.Items.Count>600)Events.Items.RemoveAt(Events.Items.Count-1);
        }
        foreach(var item in A(n,"members")){
            var name=V(item,"name");var label=name+"    "+V(item,"role");
            if(memberRows.TryGetValue(name,out var old)){old.Text=label;continue;}
            var row=Txt(label,12,name=="TRAE"?"#AACFFF":"#C1DCCA");
            memberRows[name]=row;Members.Children.Add(row);if(name!="Desktop")Recipients.Items.Add(name);
        }
        foreach(var id in A(n["removed"],"members").Select(x=>x!.ToString())){
            if(memberRows.Remove(id,out var row))Members.Children.Remove(row);
            Recipients.Items.Remove(id);
        }
        if(Recipients.SelectedIndex<0 && Recipients.Items.Count>0)Recipients.SelectedIndex=0;
        foreach(var item in A(n,"tasks")){
            var t=item!;var id=V(t,"id");if(taskData.TryGetValue(id,out var old)&&V(old,"status")=="done")doneCount--;
            taskData[id]=t;if(V(t,"status")=="done")doneCount++;
            var deps=A(t,"depends");var desc=V(t,"detail")+(deps.Count>0?"\n依赖："+string.Join(", ",deps.Select(x=>x?.ToString())):"");
            SetRow(Tasks,taskRows,id,Row(V(t,"owner")+"   /   "+Label(V(t,"status")),V(t,"title"),"#B9DEC3",id+"\n"+desc));
        }
        foreach(var id in A(n["removed"],"tasks").Select(x=>x!.ToString())){
            if(taskData.Remove(id,out var t)&&V(t,"status")=="done")doneCount--;
            if(taskRows.Remove(id,out var row))Tasks.Items.Remove(row);
        }
        foreach(var item in A(n,"jobs").Reverse()){
            var j=item!;var id=V(j,"id");var pos=j["position"]?.GetValue<long>()??long.MaxValue;
            var row=Row(V(j,"agent")+"   /   "+Label(V(j,"status")),V(j,"kind")+"   ·   "+V(j,"asset"),"#B6D8E7",id,j);
            if(jobRows.ContainsKey(id))SetRow(Jobs,jobRows,id,row);
            else{
                var at=0;while(at<Jobs.Items.Count && ((JsonNode)((ListBoxItem)Jobs.Items[at]).Tag)["position"]?.GetValue<long>()>pos)at++;
                Jobs.Items.Insert(at,row);jobRows[id]=row;
                if(Jobs.Items.Count>50){var tail=(ListBoxItem)Jobs.Items[50];jobRows.Remove(V((JsonNode)tail.Tag,"id"));Jobs.Items.RemoveAt(50);}
            }
        }
        foreach(var id in A(n["removed"],"jobs").Select(x=>x!.ToString()))
            if(jobRows.Remove(id,out var row))Jobs.Items.Remove(row);
        Home.Apply(A(n,"tasks"),A(n["removed"],"tasks"));
        Home.ApplyActivity(A(n,"events"),Recipients.Items.Cast<string>());
        PublishTask.IsEnabled=!replay && Recipients.Items.Count>0;
        bool reload=false;
        foreach(var a in A(n,"assets")){
            var id=V(a,"id");if(!assetDetails.ContainsKey(id))Assets.Items.Add(id);
            assetDetails[id]=replay?a:null;reload|=Equals(Assets.SelectedItem,id);
        }
        foreach(var id in A(n["removed"],"assets").Select(x=>x!.ToString())){assetDetails.Remove(id);Assets.Items.Remove(id);}
        if(Assets.SelectedIndex<0 && Assets.Items.Count>0)Assets.SelectedIndex=0;
        else if(reload)SelectedAsset();
        if(n["drivers"]!=null)blocked=A(n,"drivers").Any(x=>V(x,"state")=="failed");
        var paused=!replay&&File.Exists(Path.Combine(StudioRuntime.Root,space!,"pause"));
        Status.Text=(replay?"离线回放":paused?"调度已暂停":blocked?"存在待重试的 Agent 回合":"本机共享空间")+"    ·    "+doneCount+" / "+taskData.Count+" 项任务已完成"+(Studio?"    ·    "+jobRows.Count+" 个近期编辑器作业":"");
        UnrealOpen.IsEnabled=!replay||space=="ue-replay";QueueMetrics.IsEnabled=BlenderOpen.IsEnabled=UnityOpen.IsEnabled=!replay;
    }
    static void SetRow(ListBox list,Dictionary<string,ListBoxItem> rows,string id,ListBoxItem row){
        if(rows.TryGetValue(id,out var old)){
            var content=row.Content;row.Content=null;
            old.Content=content;old.ToolTip=row.ToolTip;old.Tag=row.Tag;
        }else{rows[id]=row;list.Items.Add(row);}
    }
    static string Label(string value)=>value switch{"review"=>"待验收","open"=>"待接手","active"=>"执行中","blocked"=>"阻塞","queued"=>"排队","running"=>"处理中","done"=>"完成","failed"=>"失败",_=>value};
    void AssetChanged(object sender,SelectionChangedEventArgs e)=>SelectedAsset();
    async void SelectedAsset(){
        if(Preview==null)return;var id=Assets.SelectedItem as string;
        var request=++assetRequest;
        JsonNode? a=null;
        if(id!=null && assetDetails.TryGetValue(id,out a) && a==null && client is StudioClient c){
            try{var detail=await c.Tool("asset_inspect",new{asset=id});
                if(request!=assetRequest||client!=c)return;assetDetails[id]=a=detail;
            }catch(Exception e){if(request==assetRequest)Status.Text=e.Message;return;}
        }
        var b=a?["blender_build"];var u=a?["unity_inspect"]??a?["unity_import"];var ue=a?["unreal_inspect"]??a?["unreal_import"];var proof=ue!=null?a?["unreal_review"]:a?["review"];
        AssetLabel.Text=id??"尚无资产";ReviewText.Text=proof!=null?(proof["passed"]?.GetValue<bool>()==true?"●  已通过验收":"●  验收退回"):id!=null?"●  制作中":"等待编辑器产物";
        Metrics.Text=(b!=null?"网格对象    "+V(b,"meshes")+"\n三角面数    "+V(b,"triangles")+"\nBlender      "+V(b,"version"):"")+
            (u!=null?"\nUnity          "+V(u,"version")+"\n场景高度    "+V(u,"height")+" m\n碰撞体        "+(u["collider"]?.GetValue<bool>()==true?"已验证":"缺失")+(A(u,"materialNames").Count>0?"\n材质            "+A(u,"materialNames").Count+" 种":"")+"\nPrefab GUID\n"+V(u,"guid"):"");
        if(ue!=null)Metrics.Text="Unreal Engine    "+V(ue,"version").Split('-')[0]+"\nXYZ 尺寸（米）    "+string.Join(" × ",A(ue,"bounds").Select(v=>v!.ToString()))+"\n三角面    "+V(ue,"triangles")+"    简单碰撞    "+V(ue,"collisions")+"\n材质槽    "+A(ue,"materialNames").Count+"\n测试关卡\n"+V(ue,"level");
        PreviewCaption.Text=ue!=null?"UNREAL ENGINE   /   RENDER":"BLENDER   /   RENDER";
        string? file=null;
        if(id!=null&&snapshot!=null){file=ReplayFolder(space) is string replay?Path.Combine(replay,"preview.png"):Path.Combine(V(snapshot["space"],"Project"),"Art",id,ue!=null?"unreal-preview.png":"preview.png");}
        var stamp=file+V(ue??b,"job");
        if(stamp!=assetStamp){
            assetStamp=stamp;Preview.Source=null;
            if(file!=null&&File.Exists(file)){try{using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();Preview.Source=bitmap;}catch(IOException){assetStamp="";}}
        }
        PreviewEmpty.Visibility=Preview.Source==null?Visibility.Visible:Visibility.Collapsed;PreviewTag.Visibility=Preview.Source==null?Visibility.Collapsed:Visibility.Visible;
    }
    async void OpenUnreal(object s,RoutedEventArgs e){
        if(space!="ue-replay"){await Editor("unreal");return;}
        try{await StudioRuntime.Command("ue-showcase");}catch(Exception ex){Alert(ex.Message);}
    }
    void TraeSessions(object sender,RoutedEventArgs e){
        if(space==null)return;
        var file=Path.Combine(ReplayFolder(space)??Path.Combine(StudioRuntime.Root,space,"records"),"trae-connection.jsonl");
        try{
            var rows=File.Exists(file)?File.ReadLines(file).Select(l=>JsonNode.Parse(l)).Where(n=>V(n,"event")=="delivery").Select(n=>DateTimeOffset.Parse(V(n,"at")).ToLocalTime().ToString("HH:mm:ss")+"    "+V(n,"task")+"    "+(n!["reuse"]!.GetValue<bool>()?"续接":"新会话")+"\nTRAE 会话 "+V(n,"session")+"    窗口宿主 PID "+V(n,"hostPid")).ToArray():Array.Empty<string>();
            ShowText("TRAE · 当前空间的任务会话",rows.Length>0?string.Join("\n\n",rows):"此空间还没有共享窗口的投递记录。");
        }catch(Exception ex){Alert(ex.Message);}
    }
    async void UeGame(object s,RoutedEventArgs e)=>await Create("ue-game","地下车库 · UE 停车挡");
    async void Game(object s,RoutedEventArgs e){await Create("game","中继站 · 导航信标");}
    async Task Create(params string[] args){
        var requested=mode;var request=listRequest;
        try{
            var n=JsonNode.Parse(await StudioRuntime.Command(args));var actual=n?["Mode"]?.ToString()??"studio";
            var id=V(n,"Id");
            if(mode!=requested||request!=listRequest)return;
            if(actual==mode)await LoadSpaces(id,true);
            else await ChangeMode(actual,id,true);
        }catch(Exception e){Alert(e.Message);}
    }
    void NewSpace(object s,RoutedEventArgs e){
        var folder=new OpenFolderDialog{Title=Studio?"选择游戏项目目录":"选择文档目录或代码仓库"};if(folder.ShowDialog(this)!=true)return;
        var title=new DirectoryInfo(folder.FolderName).Name;_=Create("new",title,folder.FolderName,mode);
    }
    async void OpenBlender(object s,RoutedEventArgs e)=>await Editor("blender");
    async void OpenUnity(object s,RoutedEventArgs e)=>await Editor("unity");
    async void BlenderSelection(object s,RoutedEventArgs e)=>await Selection("blender");
    async void UnitySelection(object s,RoutedEventArgs e)=>await Selection("unity");
    async Task Selection(string editor){
        if(!Live())return;
        var connection=client!;
        try{var data=await connection.Tool("editor_selection",new{editor});if(client==connection)ShowText(editor+" · 当前场景与选择",data.ToJsonString(Disk.Json));}catch(Exception ex){if(client==connection)Alert(ex.Message);}
    }
    async Task Editor(string editor){if(!Live())return;try{var args=new List<string>{"open",space!,editor};if(Assets.SelectedItem is string asset)args.Add(asset);await StudioRuntime.Command(args.ToArray());}catch(Exception e){Alert(e.Message);}}
    bool Live(){if(space!=null&&ReplayFolder(space)==null&&client!=null)return true;Alert("请选择本机空间或创建新的空间。");return false;}
    void OpenFolder(object s,RoutedEventArgs e){var dir=ReplayFolder(space)??V(snapshot?["space"],"Project");if(Directory.Exists(dir))Disk.Open(dir);}
    void PreviewFile(object s,RoutedEventArgs e)=>FilePreviewWindow.PickAndShow(this,ReplayFolder(space)??V(snapshot?["space"],"Project"));
    async void Pause(object s,RoutedEventArgs e)=>await Control("pause");
    async void Resume(object s,RoutedEventArgs e)=>await Control("resume");
    async Task Control(string action){if(!Live())return;try{await StudioRuntime.Command(action,space!);await Refresh();}catch(Exception e){Alert(e.Message);}}
    void Settings(object s,RoutedEventArgs e)=>new HandbookWindow(ReplayFolder(space)!=null?null:space,TitleText.Text,mode){Owner=this}.ShowDialog();
    void Legacy(object s,RoutedEventArgs e)=>new MainWindow{Owner=this}.Show();
    void Mcp(object s,RoutedEventArgs e){
        if(!Live())return;
        var obj=new{mcpServers=new{agentdesk=new{command=StudioRuntime.Node,args=new[]{StudioRuntime.Script,"mcp",space!,"MyAgent"}}}};
        var json=JsonSerializer.Serialize(obj,new JsonSerializerOptions{WriteIndented=true});
        ShowText("MCP 接入 · 将 MyAgent 换成成员名称",json,true);
    }
    async void Send(object s,RoutedEventArgs e)=>await SendText();
    async void MessageKey(object s,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;await SendText();}}
    async Task SendText(){if(!Live()||string.IsNullOrWhiteSpace(Message.Text)||Recipients.SelectedItem is not string recipient)return;var msg=Message.Text.Trim();var connection=client!;try{await connection.Tool("agent_message",new{to=recipient,text=msg,request=true});if(client==connection && Message.Text.Trim()==msg)Message.Clear();await Refresh();}catch(Exception e){if(client==connection)Alert(e.Message);}}
    void Assign(object s,RoutedEventArgs e){
        if(!Live())return;var connection=client!;var taskId="task-"+Guid.NewGuid().ToString("N")[..12];
        var w=TaskDialog("发布任务",560,595);
        var p=new StackPanel{Margin=new Thickness(22)};w.Content=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var who=new ComboBox{ItemsSource=Recipients.Items.Cast<string>().ToArray(),SelectedIndex=0};var title=new TextBox{MaxLength=150};var details=new TextBox{MaxLength=6000,Height=84,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap};var deps=new ComboBox();
        deps.Items.Add("无");foreach(var task in taskData.Values)deps.Items.Add(V(task,"id"));deps.SelectedIndex=0;
        foreach(var pair in new (string,Control)[]{("负责人",who),("任务名称",title),("交付与验收要求",details),("前置任务",deps)}){p.Children.Add(new TextBlock{Text=pair.Item1,Margin=new Thickness(0,5,0,3)});p.Children.Add(pair.Item2);}
        var roleChoices=new[]{("planner","规划"),("executor","执行"),("integrator","集成"),("reviewer","验收"),("coordinator","协调")};
        var appChoices=new[]{("blender","Blender"),("unity","Unity"),("unreal","Unreal Engine"),("maya","Maya")};
        CheckBox[] Choices(string label,(string id,string name)[] options){
            p.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,8,0,2)});var wrap=new WrapPanel();p.Children.Add(wrap);
            return options.Select(option=>{var box=new CheckBox{Content=option.name,Tag=option.id,Margin=new Thickness(0,2,12,2)};wrap.Children.Add(box);return box;}).ToArray();
        }
        var roleChecks=Choices("岗位手册（可多选，留空自动匹配）",roleChoices);
        var appChecks=Studio?Choices("专业软件手册",appChoices):Array.Empty<CheckBox>();
        var submit=new Button{Content="发布到任务队列",Margin=new Thickness(0,8,0,0)};p.Children.Add(submit);
        submit.Click+=async(_,_)=>{
            if(who.SelectedItem==null||string.IsNullOrWhiteSpace(title.Text)||string.IsNullOrWhiteSpace(details.Text)){Alert("请选择负责人，填写任务名称和交付验收要求。");return;}
            submit.IsEnabled=false;
            var request=new Dictionary<string,object?>{
                ["id"]=taskId,["requires_review"]=true,["title"]=title.Text.Trim(),["owner"]=who.SelectedItem.ToString(),
                ["roles"]=roleChecks.Where(b=>b.IsChecked==true).Select(b=>(string)b.Tag).ToArray(),
                ["detail"]=details.Text.Trim(),["depends"]=deps.SelectedIndex>0?new[]{deps.SelectedItem.ToString()}:Array.Empty<string>()};
            if(Studio)request["software"]=appChecks.Where(b=>b.IsChecked==true).Select(b=>(string)b.Tag).ToArray();
            try{await connection.Tool("task_assign",request);w.Close();await Refresh();}catch(Exception ex){Alert(ex.Message);submit.IsEnabled=true;}
        };
        w.ShowDialog();
    }
    sealed record TurnRecord(string Actor,string Id,string Detail);
    void ReadRow(object sender,MouseButtonEventArgs e){
        if(((ListBox)sender).SelectedItem is not ListBoxItem row)return;
        if(row.Tag is not TurnRecord t || space==null){ShowText("协作详情",row.Tag?.ToString()??"");return;}
        if(!System.Text.RegularExpressions.Regex.IsMatch(t.Id,"^[0-9a-f]{32}$") || t.Actor is not ("Codex" or "TRAE")){ShowText("协作详情",t.Detail);return;}
        var folder=ReplayFolder(space) is string replay?Path.Combine(replay,"prompts"):Path.Combine(StudioRuntime.Root,space,"records");
        var prefix=Path.Combine(folder,t.Actor+"-"+t.Id);
        if(!File.Exists(prefix+".handbook.json")){ShowText("协作详情",t.Detail);return;}
        try{
            var manifest=JsonNode.Parse(File.ReadAllText(prefix+".handbook.json"))!;
            var bytes=File.ReadAllBytes(prefix+".prompt.txt");
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if(!hash.Equals(V(manifest,"promptSha256"),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("回合原文校验失败");
            var modules=string.Join(" / ",A(manifest,"modules").Select(m=>V(m,"label")+"（"+V(m,"source")+"）"));
            ShowText("协作详情 · 本轮实际提示词",t.Detail+"\n\n──── 本轮实际提示词 ────\n"+modules+"\n手册版本 "+V(manifest,"version")+"\n"+t.Actor+"  ·  "+t.Id+"\nSHA-256  "+hash+"\n\n"+System.Text.Encoding.UTF8.GetString(bytes));
        }catch(Exception err){Alert(err.Message);}
    }
    async void QueueStats(object sender,RoutedEventArgs e){
        if(!Live())return;
        try{
            var stats=await client!.Tool("queue_stats",new{});
            var lines=new List<string>();
            foreach(var (key,label) in new[]{("queue_ms","排队"),("execution_ms","执行"),("recovery_ms","恢复核对")}){
                var metric=stats[key]!;
                lines.Add(label+"    "+V(metric,"count")+" 个样本    中位数 "+(metric["p50"]?.ToString()??"—")+" ms    P95 "+(metric["p95"]?.ToString()??"—")+" ms");
            }
            ShowText("本空间作业耗时统计",string.Join("\n",lines));
        }catch(Exception ex){Alert(ex.Message);}
    }
    async void ReadJob(object sender,MouseButtonEventArgs e){
        if(Jobs.SelectedItem is not ListBoxItem row||row.Tag is not JsonNode j)return;
        try{var detail=client==null?j:await client.Tool("job_get",new{id=V(j,"id")});ShowText("编辑器作业",detail.ToJsonString(Disk.Json));}catch(Exception ex){Alert(ex.Message);}
    }
    void ShowText(string caption,string value,bool copy=false){
        var w=TaskDialog(caption,690,440);var grid=new DockPanel{Margin=new Thickness(12)};w.Content=grid;
        if(copy){var b=new Button{Content="复制配置",Margin=new Thickness(0,7,0,0)};DockPanel.SetDock(b,Dock.Bottom);grid.Children.Add(b);b.Click+=(_,_)=>Clipboard.SetText(value);}
        grid.Children.Add(new TextBox{Text=value,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top});w.ShowDialog();
    }
}

