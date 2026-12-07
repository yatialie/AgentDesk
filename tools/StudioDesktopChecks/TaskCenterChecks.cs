using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentDesk;

internal static partial class Program {
    static async Task VerifyTaskCenter(StudioWindow window,string space,StudioClient.Connection worker,StudioClient desktop){
        async Task<JsonNode> Worker(string name,object args){
            var response=await worker.Call("tools/call",new{name,arguments=args});
            return response["structuredContent"]??throw new Exception(response.ToJsonString());
        }
        static IEnumerable<T> Elements<T>(DependencyObject root) where T:DependencyObject{
            if(root is T found)yield return found;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Elements<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task<Window> Dialog(Button trigger,string title){
            if(!trigger.IsEnabled)throw new Exception("Disabled action: "+trigger.Content+" / "+((TextBlock)window.FindName("Status")).Text);
            _=window.Dispatcher.InvokeAsync(()=>Click(trigger));
            await Until(()=>Application.Current.Windows.Cast<Window>().Any(w=>w.Title==title&&w.IsLoaded));
            return Application.Current.Windows.Cast<Window>().Single(w=>w.Title==title);
        }
        var home=(TaskCenter)window.FindName("Home");
        var queue=(ListBox)home.FindName("Queue");
        var title="检查导航信标尺寸";
        await Worker("agent_join",new{role="尺寸检查"});
        await Until(()=>((ComboBox)window.FindName("Recipients")).Items.Contains("TaskWorker"));
        var form=await Dialog((Button)window.FindName("PublishTask"),"发布任务");
        Elements<ComboBox>(form).First().SelectedItem="TaskWorker";
        var fields=Elements<TextBox>(form).Where(b=>!b.IsReadOnly).ToList();
        fields[0].Text=title;fields[1].Text="交付包含三轴实测尺寸的报告。";
        Click(Elements<Button>(form).Single(b=>Equals(b.Content,"发布到任务队列")));
        TaskCenter.Entry? Row()=>queue.Items.Cast<TaskCenter.Entry>().SingleOrDefault(t=>t.Title==title);
        await Until(()=>Row()?.Status=="open");
        var id=Row()!.Id;
        await desktop.Tool("task_assign",new{id="dependent-measure",title="下游核对",owner="TaskWorker",depends=new[]{id}});
        await Worker("task_update",new{id,status="active",progress=64,note="已读回 Unity 场景尺寸"});
        await Until(()=>Row()?.Progress==64);
        if(((TextBlock)home.FindName("Percent")).Text!="64%")throw new Exception("Active task progress missing from monitor");
        var monitor=(TextBlock)home.FindName("MonitorNote");
        if(!monitor.Text.Contains("已读回 Unity"))throw new Exception("Current step hidden");
        var feed=(ListBox)home.FindName("ActivityFeed");
        await Worker("agent_message",new{to="Desktop",text="正在核对测试场景"});
        await Until(()=>feed.Items.Cast<TaskCenter.Activity>().Any(a=>a.Body=="正在核对测试场景"));
        if(feed.Items.Cast<TaskCenter.Activity>().Any(a=>a.Actor!="TaskWorker"&&a.Target!="TaskWorker"))throw new Exception("Unrelated member activity");
        queue.SelectedItem=queue.Items.Cast<TaskCenter.Entry>().Single(t=>t.Id=="dependent-measure");
        if(!((TextBlock)home.FindName("DependencyNote")).Text.Contains(title))throw new Exception("Missing dependency blocker");
        Click((Button)home.FindName("AutoFocus"));
        await Worker("task_update",new{id,status="active",work=new{completed=2,total=3,unit="个尺寸"},note="已核对宽度和高度，正在核对深度"});
        await Until(()=>((TextBlock)home.FindName("MeasureText")).Text.Contains("2 / 3"));
        if(!monitor.Text.Contains("深度")||((TextBlock)home.FindName("Percent")).Text!="66%")throw new Exception("Measured work or step missing");
        var picker=(ComboBox)home.FindName("ActivityAgent");picker.SelectedItem="Codex";
        if(feed.Items.Cast<TaskCenter.Activity>().Any(a=>a.Actor!="Codex"&&a.Target!="Codex"))throw new Exception("Agent filter mixed records");
        picker.SelectedIndex=0;
        var snapshot=await desktop.Tool("workspace_inspect",new{});
        var project=snapshot["space"]!["Project"]!.ToString();
        var path=Path.Combine(project,"尺寸报告.txt");
        await File.WriteAllTextAsync(path,"高度 1.00 m");
        await Worker("task_update",new{id,status="done",note="尺寸报告.txt 已记录高度，请复核。"});
        await Until(()=>Row()?.Status=="review");
        var first=Row()!.Data["submission"]!.GetValue<long>();
        var blocked=await worker.Call("tools/call",new{name="task_update",arguments=new{id="dependent-measure",status="active"}});
        if(blocked["isError"]?.GetValue<bool>()!=true)throw new Exception("Dependency released before acceptance");
        var inspect=(Button)home.FindName("InspectDelivery");
        var review=await Dialog(inspect,"任务验收");
        Elements<TextBox>(review).Single(b=>!b.IsReadOnly).Text="补充 X 和 Z 尺寸";
        Click(Elements<Button>(review).Single(b=>Equals(b.Content,"退回修改")));
        await Until(()=>Row()?.Status=="open"&&Row()?.Field("feedback")=="补充 X 和 Z 尺寸");
        await Worker("task_update",new{id,status="active",progress=90,note="已核对三轴尺寸"});
        const string report="X 0.40 m，Y 1.00 m，Z 0.35 m";
        await File.WriteAllTextAsync(path,report);
        await Worker("task_update",new{id,status="done",note="尺寸报告.txt："+report});
        await Until(()=>Row()?.Status=="review");
        try{await desktop.Tool("task_review",new{id,submission=first,decision="accept"});throw new InvalidDataException("Stale approval succeeded");}
        catch(Exception e) when(e.Message.Contains("交付版本")){}
        review=await Dialog(inspect,"任务验收");
        if(!Elements<TextBox>(review).Any(b=>b.Text.Contains(report)))throw new Exception("Revised evidence missing");
        Click(Elements<Button>(review).Single(b=>Equals(b.Content,"通过验收")));
        await Until(()=>Row()?.Status=="done");
        await Worker("task_update",new{id="dependent-measure",status="active",progress=35,note="开始下游复核"});
        using var reopened=new StudioClient(space);
        var recovered=await reopened.Tool("workspace_delta",new{});
        var persisted=recovered["tasks"]!.AsArray().Single(n=>n!["id"]!.ToString()==id)!;
        if(persisted["decision"]?.ToString()!="accept"||persisted["status"]?.ToString()!="done"||await File.ReadAllTextAsync(path)!=report)throw new Exception("Persisted review or deliverable missing");
        Console.WriteLine("Task center: WPF publish → queued → external MCP execution (64%) → delivery → UI return → revised file → UI accept → dependent starts; stale submission rejected; SQLite reopen verified.");
    }
}
