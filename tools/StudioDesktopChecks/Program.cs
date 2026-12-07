using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AgentDesk;

internal static partial class Program {
    [STAThread] static int Main(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var dispatcher=Dispatcher.CurrentDispatcher;
        var result=0;
        dispatcher.BeginInvoke(new Action(async ()=>{
            try{await VerifyFilePreview();if(!args.Contains("--file-preview"))await Verify();}
            catch(Exception e){Console.Error.WriteLine(e);result=1;}
            finally{dispatcher.InvokeShutdown();}
        }));
        Dispatcher.Run();
        return result;
    }
    static async Task Until(Func<bool> predicate,int ms=12000){
        var elapsed=Stopwatch.StartNew();
        while(!predicate()){if(elapsed.ElapsedMilliseconds>ms)throw new TimeoutException("WPF view not updated");await Task.Delay(5);}
    }
    static async Task Verify(){
        if(Environment.GetEnvironmentVariable("AGENTDESK_HOST")==null){
            var host=Path.GetFullPath("src/bin/Release/net8.0-windows/AgentDesk.exe");
            if(!File.Exists(host))throw new FileNotFoundException("从源码根目录运行桌面测试",host);
            Environment.SetEnvironmentVariable("AGENTDESK_HOST",host);
        }
        var root=Directory.CreateTempSubdirectory("studio-desktop-").FullName;
        Environment.SetEnvironmentVariable("LOCALAPPDATA",root);
        var seed=new ProcessStartInfo(StudioRuntime.Node){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        seed.ArgumentList.Add("-e");
        seed.ArgumentList.Add("""
          const m=require(process.argv[1]),s=m.open(m.create('Desktop verification').Id);
          s.tx(()=>{const q=s.db.prepare("INSERT INTO tasks VALUES(?,?,?,'open','[]','detail')");
            for(let i=0;i<1000;i++)q.run('task-'+String(i).padStart(4,'0'),'Task '+i,'QA');});
          console.log(s.info.Id);s.db.close();
          """);
        seed.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"studio","store.cjs"));
        using var seeder=Process.Start(seed)!;
        var space=(await seeder.StandardOutput.ReadToEndAsync()).Trim();await seeder.WaitForExitAsync();
        if(seeder.ExitCode!=0||space.Length==0)throw new Exception("seed failed");
        var window=new StudioWindow{ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        window.Show();
        try{
            await VerifyModes(window,root);
            var tasks=(ListBox)window.FindName("Tasks");
            await Until(()=>tasks.Items.Count==1000);
            using(var participant=new StudioClient.Connection(StudioRuntime.Start("mcp",space,"TaskWorker"))){
                await participant.Call("initialize",new{protocolVersion="2025-11-25"});
                using var api=new StudioClient(space);
                await VerifyTaskCenter(window,space,participant,api);
            }
            await VerifyHandbook(window);
            for(DependencyObject? ancestor=tasks;ancestor!=null;ancestor=LogicalTreeHelper.GetParent(ancestor)){
                if(ancestor is TabItem tab){tab.IsSelected=true;break;}
            }
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var fixedRow=tasks.Items[0];
            using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            File.WriteAllText(Path.Combine(StudioRuntime.Root,space,"blender-live.json"),System.Text.Json.JsonSerializer.Serialize(new{port=((IPEndPoint)listener.LocalEndpoint).Port,token="fixture"}));
            async Task SlowEditor(){
                using var socket=await listener.AcceptTcpClientAsync();
                using var stream=socket.GetStream();
                using var reader=new StreamReader(stream);using var writer=new StreamWriter(stream){AutoFlush=true};
                await reader.ReadLineAsync();await Task.Delay(13200);
                await writer.WriteLineAsync("{\"ok\":true,\"data\":{\"scene\":\"delayed scene\"}}");
            }
            var editorServer=SlowEditor();
            using var desktop=new StudioClient(space);
            var selection=desktop.Tool("editor_selection",new{editor="blender"});
            var fast=await desktop.Tool("workspace_delta",new{revision=0,after=999999});
            if(fast["revision"]==null||selection.IsCompleted)throw new Exception("Desktop request blocked by editor");
            using var wire=new StudioClient.Connection(StudioRuntime.Start("mcp",space,"QA"));
            await wire.Call("initialize",new{protocolVersion="2025-11-25"});
            var stalled=wire.Call("tools/call",new{name="inbox_read",arguments=new{after=999999,wait_ms=13400}});
            var timeoutCheck=ExpectTimeout(stalled);
            var ping=Stopwatch.StartNew();await wire.Call("ping",new{});ping.Stop();
            var times=new List<double>();
            for(int i=0;i<30;i++){
                var status=i%2==0?"active":"blocked";var label=i%2==0?"执行中":"阻塞";
                var clock=Stopwatch.StartNew();
                await wire.Call("tools/call",new{name="task_update",arguments=new{id="task-0001",status}});
                await Until(()=>((TextBlock)((StackPanel)((ListBoxItem)tasks.Items[1]).Content).Children[0]).Text.Contains(label));
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                times.Add(clock.Elapsed.TotalMilliseconds);
                if(!ReferenceEquals(fixedRow,tasks.Items[0]))throw new Exception("Unchanged row rebuilt");
            }
            await timeoutCheck;
            // This request is still waiting when the previous request's late reply arrives.
            var second=wire.Call("tools/call",new{name="inbox_read",arguments=new{after=999998,wait_ms=2200}});
            var result=await second;
            if(result["structuredContent"]?["cursor"]?.GetValue<int>()!=999998)throw new Exception("Late RPC misdelivered");
            await wire.Call("ping",new{});
            await editorServer;if((await selection)["scene"]?.ToString()!="delayed scene")throw new Exception("Slow editor reply lost");
            times.Sort();
            Console.WriteLine($"1000 WPF rows; 30 external writes to visible controls: median {times[14]:F1} ms, p95 {times[28]:F1} ms. Fast ping during slow call {ping.Elapsed.TotalMilliseconds:F1} ms. 12 s timeout and late reply isolated.");
            var spaces=(ListBox)window.FindName("Spaces");
            if(spaces.Items.Count>1){
                spaces.SelectedIndex=1;
                try{await Until(()=>((TextBlock)window.FindName("Status")).Text.Contains("离线回放"));}catch(TimeoutException e){throw new Exception("Replay: "+((TextBlock)window.FindName("Status")).Text,e);}
                if((spaces.SelectedItem as ListBoxItem)?.Tag as string=="handbook-replay"){
                    var events=(ListBox)window.FindName("Events");
                    var review=events.Items.Cast<ListBoxItem>().First(i=>((TextBlock)((StackPanel)i.Content).Children[0]).Text.Contains("验收通过"));
                    events.SelectedItem=review;
                    _=window.Dispatcher.InvokeAsync(()=>events.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent}));
                    await Until(()=>Application.Current.Windows.Cast<Window>().Any(w=>w.Title.Contains("本轮实际提示词")));
                    var detail=Application.Current.Windows.Cast<Window>().Single(w=>w.Title.Contains("本轮实际提示词"));
                    var original=((DockPanel)detail.Content).Children.OfType<TextBox>().Single().Text;
                    if(!original.Contains("场景复尺")||!original.Contains("【独立验收】")||!original.Contains("SHA-256"))throw new Exception("Offline prompt trace missing");
                    detail.Close();Console.WriteLine("Offline replay opened the original reviewer prompt from the real acceptance event.");
                }
                var ue=spaces.Items.Cast<ListBoxItem>().SingleOrDefault(i=>i.Tag as string=="ue-replay");
                if(ue!=null){
                    spaces.SelectedItem=ue;
                    await Until(()=>((TextBlock)window.FindName("Metrics")).Text.Contains("Unreal Engine")&&((Image)window.FindName("Preview")).Source!=null);
                    if(!((TextBlock)window.FindName("ReviewText")).Text.Contains("已通过验收")||!((Button)window.FindName("UnrealOpen")).IsEnabled)throw new Exception("UE replay missing acceptance or map");
                    var sessions=(Button)window.FindName("SessionTrace");
                    _=window.Dispatcher.InvokeAsync(()=>sessions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                    await Until(()=>Application.Current.Windows.Cast<Window>().Any(w=>w.Title.Contains("当前空间的任务会话")));
                    var dialog=Application.Current.Windows.Cast<Window>().Single(w=>w.Title.Contains("当前空间的任务会话"));
                    var trace=((DockPanel)dialog.Content).Children.OfType<TextBox>().Single().Text;
                    if(!trace.Contains("dock-stop-brief")||!trace.Contains("dock-stop-import")||!trace.Contains("窗口宿主 PID")||!trace.Contains("续接"))throw new Exception("UE replay missing multi-session trace");
                    dialog.Close();Console.WriteLine("UE offline replay displayed its engine-rendered frame, acceptance, test map button and TRAE task sessions.");
                }
                spaces.SelectedIndex=0;await Until(()=>tasks.Items.Count==1002);
            }

        }finally{
            window.Close();
            File.WriteAllText(Path.Combine(StudioRuntime.Root,space,"pause"),"test finished");
            try{using var pipe=new NamedPipeClientStream(".","agentdesk-driver-"+space,PipeDirection.InOut);await pipe.ConnectAsync(500);}catch(TimeoutException){}
        }
    }
    static async Task VerifyHandbook(StudioWindow studio){
        var settings=(Button)studio.FindName("HandbookSettings");
        async Task<HandbookWindow> OpenSettings(){
            _=studio.Dispatcher.InvokeAsync(()=>settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            await Until(()=>Application.Current.Windows.OfType<HandbookWindow>().Any(w=>((TextBox)w.FindName("FullPrompt")).Text.Length>0));
            return Application.Current.Windows.OfType<HandbookWindow>().Single();
        }
        static void Select(HandbookWindow w,string id){
            var list=(ListBox)w.FindName("Library");
            list.SelectedItem=list.Items.Cast<ListBoxItem>().Single(i=>i.Tag as string==id);
        }
        var w=await OpenSettings();
        Select(w,"executor");Select(w,"trae");Select(w,"blender");Select(w,"executor");
        var body=(TextBox)w.FindName("Body");var preview=(TextBox)w.FindName("FullPrompt");
        const string marker="WPF 路径实测";
        body.Text+="\n"+marker;
        await Until(()=>preview.Text.Contains(marker)&&preview.Text.Contains("【TRAE】")&&preview.Text.Contains("【Blender】"));
        var save=(Button)w.FindName("SaveButton");save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>w.IsEnabled&&!save.IsEnabled);w.Close();
        w=await OpenSettings();Select(w,"executor");
        if(!((TextBox)w.FindName("Body")).Text.Contains(marker))throw new Exception("Space draft lost after reopening");
        ((ComboBox)w.FindName("Scope")).SelectedIndex=0;
        if(((TextBox)w.FindName("Body")).Text.Contains(marker))throw new Exception("Space edit leaked into global scope");
        ((ComboBox)w.FindName("Scope")).SelectedIndex=1;
        ((Button)w.FindName("ResetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        save=(Button)w.FindName("SaveButton");save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>w.IsEnabled&&!save.IsEnabled);
        if(((TextBox)w.FindName("Body")).Text.Contains(marker))throw new Exception("Reset did not restore inherited body");
        w.Close();Console.WriteLine("WPF settings button, multi-module preview, scoped save, reopen and reset passed.");
    }
    static async Task ExpectTimeout(Task<JsonNode> call){
        try{await call;}catch(TimeoutException){return;}
        throw new Exception("Expected desktop timeout");
    }
}
