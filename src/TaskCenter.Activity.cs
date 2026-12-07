using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace AgentDesk;

public partial class TaskCenter {
    public sealed record Activity(string Time,string Date,string Actor,string Target,string Title,string Body,string TaskId){
        public string Heading=>(Target.Length>0&&Target!=Actor?Actor+" → "+Target:Actor)+" · "+Title;
        public string Summary=>Body.ReplaceLineEndings(" ");
        public string FullText=>Date+"  "+Heading+(TaskId.Length>0?"\n任务 "+TaskId:"")+"\n\n"+Body;
    }
    readonly ObservableCollection<Activity> activity=new();
    ListCollectionView activityView=null!;
    string? monitorOwner,visibleAgent;
    long activityCursor;
    internal event Action<string>? InspectActivity;
    void InitializeActivity(){
        activityView=new ListCollectionView(activity);
        activityView.Filter=item=>item is Activity row&&visibleAgent!=null&&(row.Actor==visibleAgent||row.Target==visibleAgent);
        ActivityFeed.ItemsSource=activityView;
        ActivityAgent.Items.Add("自动跟随");
        ActivityAgent.SelectedIndex=0;
    }
    void ResetActivity(){
        activityCursor=0;monitorOwner=null;visibleAgent=null;activity.Clear();
        ActivityAgent.SelectedIndex=0;
        while(ActivityAgent.Items.Count>1)ActivityAgent.Items.RemoveAt(ActivityAgent.Items.Count-1);
        UpdateActivityScope();
    }
    internal void ApplyActivity(JsonArray events,IEnumerable<string> members){
        var names=members.ToHashSet(StringComparer.Ordinal);
        foreach(var name in names)if(!ActivityAgent.Items.Contains(name))ActivityAgent.Items.Add(name);
        for(int i=ActivityAgent.Items.Count-1;i>0;i--){
            if(!names.Contains((string)ActivityAgent.Items[i]))ActivityAgent.Items.RemoveAt(i);
        }
        if(ActivityAgent.SelectedIndex<0)ActivityAgent.SelectedIndex=0;
        foreach(var e in events){
            if(e==null)continue;
            var seq=e["seq"]?.GetValue<long>()??0;if(seq<=activityCursor)continue;activityCursor=seq;
            if(e["kind"]?.ToString()=="space")continue;
            string Field(string key)=>e[key]?.ToString()??"";
            var at=DateTimeOffset.TryParse(Field("at"),out var time)?time.ToLocalTime():default;
            activity.Insert(0,new Activity(at==default?"—":at.ToString("HH:mm:ss"),at==default?"":at.ToString("G"),
                Field("actor"),Field("target"),Field("title"),Field("body"),Field("task_id")));
            if(activity.Count>600)activity.RemoveAt(activity.Count-1);
        }
        UpdateActivityScope();
    }
    void ChangeAgent(object sender,SelectionChangedEventArgs e)=>UpdateActivityScope();
    void UpdateActivityScope(){
        if(activityView==null)return;
        string? next=ActivityAgent.SelectedIndex>0?ActivityAgent.SelectedItem as string:null;
        if(next==null && monitorOwner is {Length:>0} && monitorOwner!="Unassigned")next=monitorOwner;
        if(next==null){
            foreach(var row in activity){
                if(ActivityAgent.Items.Contains(row.Actor)){next=row.Actor;break;}
                if(ActivityAgent.Items.Contains(row.Target)){next=row.Target;break;}
            }
        }
        if(visibleAgent!=next){visibleAgent=next;activityView.Refresh();}
        ActivityScope.Text=next==null?"等待成员活动":next+"   ·   最近活动";
        ActivityEmpty.Visibility=activityView.IsEmpty?Visibility.Visible:Visibility.Collapsed;
    }
    void OpenActivity(object sender,MouseButtonEventArgs e){if(ActivityFeed.SelectedItem is Activity row)InspectActivity?.Invoke(row.FullText);}
    void ActivityKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter&&ActivityFeed.SelectedItem is Activity row){e.Handled=true;InspectActivity?.Invoke(row.FullText);}}
}
