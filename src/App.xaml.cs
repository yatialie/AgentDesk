using System.IO;
using System.Windows;

namespace AgentDesk;
public partial class App:Application {
    protected override async void OnStartup(StartupEventArgs e) {
        base.OnStartup(e);
        try{
            if(e.Args is [var file] && File.Exists(file)){
                MainWindow=new FilePreviewWindow(Path.GetFullPath(file));
                MainWindow.Show();return;
            }
            if(e.Args is ["--studio-scheduler",var studio,var mode]){
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                await StudioScheduler.Run(studio,mode=="linger");Shutdown();return;
            }
            Directory.CreateDirectory(Disk.Root);
            if(e.Args is ["--worker",var id]){
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                if(Path.GetFileName(id)!=id)throw new ArgumentException("无效任务 ID");
                await new Engine(Disk.Read<RunInfo>(Path.Combine(Disk.Root,id,"run.json"))).Run();
                Shutdown();return;
            }
            if(e.Args is ["--demo"]){
                var sample=Disk.Create("地区销售额汇总",Engine.DemoGoal,null);
                Engine.StartWorker(sample);
            }
            Window window=e.Args.FirstOrDefault() is "--demo" or "--legacy"?new MainWindow():new StudioWindow(e.Args is ["--ue-replay"]?"ue-replay":null);MainWindow=window;window.Show();
        }catch(Exception ex){
            if(e.Args.FirstOrDefault()=="--studio-scheduler"){
                if(e.Args.Length>1 && System.Text.RegularExpressions.Regex.IsMatch(e.Args[1],@"^[a-zA-Z0-9_-]+$")){
                    try{File.AppendAllText(Path.Combine(StudioRuntime.Root,e.Args[1],"records","scheduler.log"),DateTimeOffset.UtcNow+" "+ex+Environment.NewLine);}catch{}
                }
                Shutdown(1);return;
            }
            if(e.Args.FirstOrDefault()=="--worker"){Shutdown(1);return;}
            MessageBox.Show(ex.Message,"AgentDesk");Shutdown(1);
        }
    }
}
