using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
namespace AgentDesk;

public partial class MainWindow:Window {
    RunInfo? selected;
    string lastData="",lastList="";
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1.2)};
    static string ReplayFile => Path.Combine(AppContext.BaseDirectory,"实测记录","协作记录.html");
    static SolidColorBrush Brush(string color)=>(SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
    static TextBlock Text(string value,double size=14,string color="#203448")=>new(){Text=value,FontSize=size,Foreground=Brush(color),TextWrapping=TextWrapping.Wrap};
    public MainWindow(){
        InitializeComponent();
        Replay.Visibility=File.Exists(ReplayFile)?Visibility.Visible:Visibility.Collapsed;
        RefreshList();
        timer.Tick+=(_,_)=>{try{RefreshList();Render();}catch(IOException e){Hint.Text=e.Message;}};
        timer.Start();
        Closed+=(_,_)=>timer.Stop();
        Render();
    }
    void RefreshList(string? pick=null){
        var paths=Directory.GetDirectories(Disk.Root).Where(d=>File.Exists(Path.Combine(d,"run.json"))&&File.Exists(Path.Combine(d,"timeline.sqlite"))).ToArray();
        var signature=string.Join("|",paths);
        if(lastList==signature && pick==null)return;
        lastList=signature;
        var previous=pick??selected?.Id;
        var runs=new List<RunInfo>();
        foreach(var d in paths){try{runs.Add(Disk.Read<RunInfo>(Path.Combine(d,"run.json")));}catch(IOException){}catch(System.Text.Json.JsonException){}}
        Tasks.Items.Clear();
        foreach(var r in runs.OrderByDescending(r=>r.Created)){
            var panel=new StackPanel();
            var label=Text(r.Title,14,"#FFFFFF");label.FontWeight=FontWeights.SemiBold;panel.Children.Add(label);
            panel.Children.Add(Text(r.Created.ToLocalTime().ToString("MM/dd HH:mm")+(r.Demo?"   ·   样例":""),11,"#BDCED8"));
            Tasks.Items.Add(new ListBoxItem{Content=panel,Tag=r,ToolTip=r.Goal});
        }
        Tasks.SelectedItem=Tasks.Items.Cast<ListBoxItem>().FirstOrDefault(i=>((RunInfo)i.Tag).Id==previous)??Tasks.Items.Cast<ListBoxItem>().FirstOrDefault();
    }
    void TaskChanged(object sender,SelectionChangedEventArgs e){
        selected=(Tasks.SelectedItem as ListBoxItem)?.Tag as RunInfo;
        lastData="";if(Note!=null){Note.Clear();Render();Feed.ScrollToTop();}
    }
    void Render(){
        var r=selected;
        if(r==null){
            foreach(var b in new[]{Resume,Pause,Send,FilesButton,LogsButton})b.IsEnabled=false;
            Note.IsEnabled=false;Status.Text="就绪";Heading.Text="选择或创建任务";
            Timeline.Children.Clear();Timeline.Children.Add(Text("点击「运行销售汇总样例」，查看 Codex 与 TRAE 的真实协作。",15));return;
        }
        using var db=new Journal(r);
        var stage=db.State();var entries=db.Entries();
        bool active=Engine.IsWorking(r),paused=File.Exists(Path.Combine(Disk.Records(r),"pause")),done=stage.Phase=="done";
        string state=done?"已验收":paused?"已请求暂停":stage.Reason!=""?"待处理":!active?"可继续":Engine.Label(stage.Phase);
        Heading.Text=r.Title;Status.Text=state;GoalText.Text=r.Goal;ProjectText.Text=r.Project;ProjectText.ToolTip=r.Project;
        Hint.Text=stage.Reason!=""?stage.Reason:done?"验收结论和产物已保存。":paused?"当前已发出的 TRAE 操作可能继续。恢复后会读取回执。":"关闭协作台窗口后，后台任务会继续。补充要求会随下一轮交接送达。";
        Pause.IsEnabled=!done&&!paused&&active;Resume.IsEnabled=!done&&!active;FilesButton.IsEnabled=LogsButton.IsEnabled=true;Send.IsEnabled=Note.IsEnabled=!done;
        var key=r.Id+"|"+entries.Count;
        if(lastData==key)return;
        bool bottom=Feed.ScrollableHeight>0 && Feed.VerticalOffset>=Feed.ScrollableHeight-4;
        lastData=key;EventCount.Text=$"{entries.Count} 条记录";
        Timeline.Children.Clear();
        foreach(var entry in entries)Timeline.Children.Add(Card(entry));
        Artifacts.Items.Clear();
        var latest=entries.LastOrDefault(x=>x.Kind=="文件校验");
        if(latest!=null){
            foreach(var line in latest.Text.Split('\n')){
                var split=line.IndexOf("  ·  ",StringComparison.Ordinal);
                if(split<1)continue;
                var file=line[..split];string projectFile;
                try{projectFile=Evidence.CheckedFile(r.Project,file);}catch{continue;}
                var btn=new Button{Content="查看  "+file,Margin=new Thickness(0,4,0,0),ToolTip=projectFile};
                btn.Click+=(_,_)=>new FilePreviewWindow(projectFile){Owner=this}.ShowDialog();
                Artifacts.Items.Add(btn);
            }
        }
        if(bottom)Dispatcher.BeginInvoke(()=>Feed.ScrollToEnd(),DispatcherPriority.Background);
    }
    static UIElement Card(Entry e){
        var color=e.Who switch{"Codex"=>"#285E99","TRAE"=>"#08785F","用户"=>"#704B8F",_=>"#5C6975"};
        var content=new StackPanel();
        var header=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var stamp=Text(e.At.ToLocalTime().ToString("HH:mm:ss"),11,"#64798C");DockPanel.SetDock(stamp,Dock.Right);header.Children.Add(stamp);
        var title=Text(e.Who+"   /   "+e.Kind,14,color);title.FontWeight=FontWeights.SemiBold;header.Children.Add(title);content.Children.Add(header);
        var body=Text(e.Text,14);body.LineHeight=23;
        if(e.Text.Length>215){
            var excerpt=Text(e.Text[..195]+"…",14);excerpt.LineHeight=23;content.Children.Add(excerpt);
            var expand=new Expander{Header="展开全文",Content=body,Margin=new Thickness(0,4,0,0),Foreground=Brush(color)};
            expand.Expanded+=(_,_)=>{excerpt.Visibility=Visibility.Collapsed;expand.Header="收起";};expand.Collapsed+=(_,_)=>{excerpt.Visibility=Visibility.Visible;expand.Header="展开全文";};content.Children.Add(expand);
        } else content.Children.Add(body);
        return new Border{Child=content,Padding=new Thickness(12,10,12,12),Margin=new Thickness(0,0,0,8),BorderBrush=Brush(color),BorderThickness=new Thickness(3,0,0,0),CornerRadius=new CornerRadius(3),Background=Brush("#FFFFFF")};
    }
    static void Alert(string s)=>MessageBox.Show(s,"AgentDesk",MessageBoxButton.OK,MessageBoxImage.Information);
    void Begin(string title,string goal,string? project){
        try{var r=Disk.Create(title,goal,project);Engine.StartWorker(r);RefreshList(r.Id);}
        catch(Exception e){Alert(e.Message);}
    }
    void DemoClick(object sender,RoutedEventArgs e)=>Begin("地区销售额汇总",Engine.DemoGoal,null);
    void NewClick(object sender,RoutedEventArgs e){
        var dialog=new Window{Owner=this,Title="新建协作任务",Width=510,Height=385,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var form=new StackPanel{Margin=new Thickness(22)};dialog.Content=form;
        form.Children.Add(Text("项目目录",14));var row=new DockPanel{Margin=new Thickness(0,4,0,14)};
        var browse=new Button{Content="选择…",Margin=new Thickness(6,0,0,0)};DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);
        var folder=new TextBox();row.Children.Add(folder);form.Children.Add(row);
        browse.Click+=(_,_)=>{var p=new OpenFolderDialog();if(p.ShowDialog(dialog)==true)folder.Text=p.FolderName;};
        form.Children.Add(Text("希望两个 Agent 交付什么？",14));
        var goal=new TextBox{AcceptsReturn=true,Height=116,VerticalContentAlignment=VerticalAlignment.Top,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,10),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};form.Children.Add(goal);
        form.Children.Add(Text("TRAE 将在所选项目中读写文件，交接回执保存在 .agentdesk 文件夹。",12,"#576B7B"));
        var start=new Button{Content="开始协作",Style=(Style)FindResource("Primary"),HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,13,0,0)};form.Children.Add(start);
        start.Click+=(_,_)=>{if(string.IsNullOrWhiteSpace(goal.Text)||!Directory.Exists(folder.Text.Trim())){Alert("请选择有效的项目目录并填写目标。");return;}dialog.DialogResult=true;};
        if(dialog.ShowDialog()==true){var value=goal.Text.Trim();Begin(value.Split('\n')[0][..Math.Min(30,value.Split('\n')[0].Length)],value,folder.Text.Trim());}
    }
    void NoteClick(object sender,RoutedEventArgs e){
        if(selected==null || string.IsNullOrWhiteSpace(Note.Text))return;
        using var db=new Journal(selected);
        if(db.State().Phase=="done"){Render();return;}
        if(db.Update(null,[new Entry("用户","补充",Note.Text.Trim(),DateTimeOffset.Now)],onlyOpen:true))Note.Clear();
        Render();Feed.ScrollToEnd();
    }
    void FilesClick(object sender,RoutedEventArgs e){if(selected!=null)Disk.Open(selected.Project);}
    void LogsClick(object sender,RoutedEventArgs e){if(selected!=null)Disk.Open(Disk.Records(selected));}
    void LatestClick(object sender,RoutedEventArgs e)=>Feed.ScrollToEnd();
    void ReplayClick(object sender,RoutedEventArgs e){
        if(File.Exists(ReplayFile))Disk.Open(ReplayFile);else Alert("找不到实测记录。");
    }
    void ResumeClick(object sender,RoutedEventArgs e){
        if(selected==null || Engine.IsWorking(selected))return;
        using var db=new Journal(selected);
        var stage=db.State();
        var records=Disk.Records(selected);
        if(stage.Phase=="wait" && stage.Reason!="" && !File.Exists(Path.Combine(Disk.Inbox(selected),stage.Request+".json"))){
            var old=Disk.Read<Delivery>(Path.Combine(records,stage.Request+".request.json"));
            var fresh=Guid.NewGuid().ToString("N");
            var followup=old.prompt.Replace(stage.Request+".json",fresh+".json",StringComparison.Ordinal);
            Disk.Save(Path.Combine(records,fresh+".request.json"),new Delivery(fresh,"这是中断后的接续派单。先核对项目中的既有改动，再继续剩余工作。\n"+followup,old.first));
            db.Commit(stage with{Request=fresh,Reason=""},new Entry("系统","恢复","已请求 TRAE 先核对既有产物，再继续未完成的工作。",DateTimeOffset.Now));
        }
        File.Delete(Path.Combine(records,"pause"));Engine.StartWorker(selected);Render();
    }
    void PauseClick(object sender,RoutedEventArgs e){if(selected!=null)File.WriteAllText(Path.Combine(Disk.Records(selected),"pause"),"user");Render();}
}

