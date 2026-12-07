using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AgentDesk;

public partial class TaskCenter : UserControl {
    public sealed record Entry(JsonNode Data, long Position) {
        public string Field(string name) => Data[name]?.ToString() ?? "";
        public string Id => Field("id");
        public string Title => Field("title");
        public string Owner => Field("owner");
        public string Status => Field("status");
        public int Order => Status switch { "active"=>0, "blocked"=>1, "open"=>2, "review"=>3, _=>4 };
        public string StatusLabel => Status switch { "open"=>"排队中","active"=>"执行中","blocked"=>"阻塞","review"=>"待验收","done"=>"已完成",_=>Status };
        public string Badge => Status switch { "active"=>"#483C6C","review"=>"#63482F","done"=>"#2D5041","blocked"=>"#623D49",_=>"#373C4E" };
        public int? Progress => Status switch { "done" or "review"=>100, "open"=>0, _=>Data["progress"]?.GetValue<int>() };
        public string ProgressLabel => Progress is int p ? p+"%" : "待回报";
        public string Units => Data["total_units"]==null?"":$"{Field("completed_units")} / {Field("total_units")} {Field("unit")}";
    }
    readonly ObservableCollection<Entry> entries = new();
    readonly Dictionary<string,Entry> byId = new();
    readonly ListCollectionView view;
    readonly Border[] segments = new Border[4];
    string? pinnedId;
    bool applying;
    internal event Action<Entry>? Inspect;
    public TaskCenter() {
        InitializeComponent();
        view = new(entries);
        view.SortDescriptions.Add(new(nameof(Entry.Order),ListSortDirection.Ascending));
        view.SortDescriptions.Add(new(nameof(Entry.Position),ListSortDirection.Ascending));
        view.Filter = Matches;
        Queue.ItemsSource = view;
        InitializeActivity();
        string[] names = ["排队","执行","交付","验收"];
        for(int i=0;i<names.Length;i++){
            segments[i]=new Border { Margin=new Thickness(0,0,3,0), Padding=new Thickness(2,3,2,3),CornerRadius=new CornerRadius(3),
                Child=new TextBlock{Text=names[i],FontSize=11,TextAlignment=TextAlignment.Center} };
            Stages.Children.Add(segments[i]);
        }
        UpdateCards();
    }
    bool Matches(object item) => (Filter.SelectedItem as ComboBoxItem)?.Tag is not string tag || tag=="" || ((Entry)item).Status==tag;
    void ChangeFilter(object s,SelectionChangedEventArgs e){if(view==null)return;view.Refresh();if(Queue.SelectedItem==null)pinnedId=null;UpdateCards();}
    void UpdateEmpty(){Empty.Text=entries.Count==0?"空间中还没有任务":"当前筛选下没有任务";Empty.Visibility=view.IsEmpty?Visibility.Visible:Visibility.Collapsed;}
    public void Reset(){
        pinnedId=null;ResetActivity();byId.Clear();entries.Clear();Filter.SelectedIndex=0;UpdateCards();
    }
    static Dictionary<string,(ListBoxItem Item,double Y)> VisibleRows(ListBox list){
        var rows=new Dictionary<string,(ListBoxItem,double)>();
        void Visit(DependencyObject d){
            if(d is ListBoxItem item){if(item.DataContext is Entry e)rows[e.Id]=(item,item.TranslatePoint(new Point(),list).Y);return;}
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(d);i++)Visit(VisualTreeHelper.GetChild(d,i));
        }
        Visit(list);return rows;
    }
    internal void Apply(JsonArray changed, JsonArray removed){
        if(changed.Count==0 && removed.Count==0)return;
        bool motion=IsVisible && SystemParameters.ClientAreaAnimation && entries.Count>0;
        var previous=motion?VisibleRows(Queue):null;
        var selected=(Queue.SelectedItem as Entry)?.Id;
        applying=true;
        foreach(var id in removed){if(byId.Remove(id!.ToString(),out var old))entries.Remove(old);}
        foreach(var data in changed){
            if(data==null)continue;
            var item=new Entry(data,data["position"]?.GetValue<long>()??entries.Count);
            if(byId.TryGetValue(item.Id,out var old))entries[entries.IndexOf(old)]=item;
            else entries.Add(item);
            byId[item.Id]=item;
        }
        if(selected!=null && byId.TryGetValue(selected,out var replacement))Queue.SelectedItem=replacement;
        applying=false;
        if(pinnedId!=null&&!byId.ContainsKey(pinnedId))pinnedId=null;
        UpdateCards();
        if(previous==null)return;
        Queue.UpdateLayout();
        foreach(var (id,(row,y)) in VisibleRows(Queue)){
            double offset=previous.TryGetValue(id,out var before)?Math.Clamp(before.Y-y,-70,70):8;
            if(Math.Abs(offset)<1)continue;
            var shift=new TranslateTransform();row.RenderTransform=shift;
            shift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(offset,0,TimeSpan.FromMilliseconds(240)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
        }
    }
    Entry? awaiting;
    void SelectMonitor(object sender,SelectionChangedEventArgs e){
        if(applying||view==null||ActivityAgent==null)return;
        pinnedId=(Queue.SelectedItem as Entry)?.Id;
        UpdateCards();
    }
    void FollowActive(object sender,RoutedEventArgs e){pinnedId=null;Queue.SelectedItem=null;UpdateCards();}
    void UpdateCards(){
        var focus=(pinnedId!=null?byId.GetValueOrDefault(pinnedId):null)
            ??entries.Where(t=>t.Status=="active").OrderByDescending(t=>t.Field("updated_at"),StringComparer.Ordinal).ThenBy(t=>t.Position).FirstOrDefault()
            ??entries.Where(t=>t.Status=="blocked").MinBy(t=>t.Position)
            ??entries.Where(t=>t.Status=="open").MinBy(t=>t.Position)
            ??entries.Where(t=>t.Status=="review").MinBy(t=>t.Position)
            ??entries.Where(t=>t.Status=="done").MaxBy(t=>t.Position);
        AutoFocus.Visibility=pinnedId==null?Visibility.Collapsed:Visibility.Visible;
        MonitorTitle.Text=focus?.Title??"暂无待执行任务";MonitorTitle.ToolTip=MonitorTitle.Text;
        MonitorOwner.Text=focus==null?"":focus.Owner+"   ·   "+focus.StatusLabel;
        MonitorOwner.ToolTip=focus?.Id;
        UpdatedAt.Text=DateTimeOffset.TryParse(focus?.Field("updated_at"),out var at)?"更新于 "+at.ToLocalTime().ToString("HH:mm:ss"):"";
        UpdatedAt.ToolTip=at==default?null:at.ToLocalTime().ToString("g");
        MonitorNote.Text=focus?.Status switch{
            "open" when focus.Field("decision")=="return"=>"退回修改 · "+focus.Field("feedback"),
            "open"=>"等待负责人开始执行",
            "blocked"=>"阻塞 · "+(focus.Field("progress_note") is {Length:>0} reason?reason:"等待负责人说明原因"),
            "review"=>"等待验收 · "+focus.Field("delivery"),
            "done"=>focus.Field("delivery") is {Length:>0} delivered?"已交付 · "+delivered:focus.Field("progress_note") is {Length:>0} result?result:"任务已完成",
            "active"=>focus.Field("progress_note") is {Length:>0} step?step:"执行中，等待负责人回报当前步骤",
            _=>"等待新的任务"};
        MonitorNote.ToolTip=MonitorNote.Text;
        var deps=(focus?.Data["depends"] as JsonArray)?.Select(n=>n!.ToString()).ToArray()??[];
        var pending=deps.Where(id=>!byId.TryGetValue(id,out var d)||d.Status!="done").ToArray();
        DependencyNote.Text=deps.Length==0?"":$"前置任务 {deps.Length-pending.Length} / {deps.Length} 已完成"
            +(pending.Length>0?"  ·  等待 "+(byId.GetValueOrDefault(pending[0])?.Title??pending[0]):"");
        DependencyNote.ToolTip=string.Join("\n",pending.Select(id=>byId.GetValueOrDefault(id)?.Title??id));
        DependencyNote.Visibility=deps.Length==0?Visibility.Collapsed:Visibility.Visible;
        var p=focus?.Progress;
        Percent.Text=p.HasValue?p+"%":"—";TaskBar.Value=p??0;
        MeasureText.Text=focus?.Units is {Length:>0} units
            ?(focus.Status is "review" or "done"?"上次计数 ":"已完成 ")+units
            +(focus.Status is "active" or "blocked"?$"   ·   剩余 {focus.Data["total_units"]!.GetValue<long>()-focus.Data["completed_units"]!.GetValue<long>()} {focus.Field("unit")}":"")
            :focus?.Status switch{
            "active" or "blocked"=>p.HasValue?"上次回报的执行进度":"尚无可量化的进度",
            "review"=>"执行已交付，待确认","done"=>"执行已完成","open"=>"尚未开始",_=>""};
        MeasureText.ToolTip=MeasureText.Text;
        int stage=focus?.Status switch{"open"=>0,"active" or "blocked"=>1,"review"=>2,"done"=>3,_=>-1};
        for(int i=0;i<segments.Length;i++){
            bool current=i==stage;
            segments[i].Background=current?(focus?.Status=="blocked"?Brushes.Maroon:Brushes.DarkSlateBlue):Brushes.Transparent;
            var label=(TextBlock)segments[i].Child;label.Foreground=i<=stage?Brushes.White:Brushes.LightSlateGray;
            label.Text=i switch{0=>"排队",1=>"执行",2=>"交付",_=>focus?.Data["requires_review"]?.GetValue<int>()==1?"验收":"完成"};
        }
        monitorOwner=focus?.Owner;
        UpdateActivityScope();
        var review=entries.Where(t=>t.Status=="review").OrderBy(t=>t.Data["submission"]?.GetValue<long>()).ToList();
        awaiting=review.FirstOrDefault();ReviewCount.Text=review.Count.ToString("00");
        InspectDelivery.ToolTip=awaiting==null?"暂无待验收任务":awaiting.Owner+" 已提交「"+awaiting.Title+"」，点击验收";
        InspectDelivery.IsEnabled=awaiting!=null;Total.Text=entries.Count+" 项";UpdateEmpty();
    }
    void OpenReview(object s,RoutedEventArgs e){if(awaiting!=null)Inspect?.Invoke(awaiting);}
    void OpenRow(object s,MouseButtonEventArgs e){if(Queue.SelectedItem is Entry row)Inspect?.Invoke(row);}
    void QueueKey(object s,KeyEventArgs e){if(e.Key==Key.Enter && Queue.SelectedItem is Entry row){e.Handled=true;Inspect?.Invoke(row);}}
}
