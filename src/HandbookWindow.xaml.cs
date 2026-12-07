using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentDesk;

public partial class HandbookWindow : Window {
    readonly string? space;
    readonly string mode;
    readonly Dictionary<string, JsonNode> entries = new();
    readonly Dictionary<string, string?> drafts = new();
    readonly DispatcherTimer timer = new(){Interval=TimeSpan.FromMilliseconds(300)};
    bool loading=true, saving;
    int previewGeneration;
    string? selected;
    bool Global => Scope.SelectedIndex==0;
    public HandbookWindow(string? space, string title, string mode="studio") {
        InitializeComponent();
        this.space=space;
        this.mode=mode;
        SpaceName.Text=(mode=="desk"?"Desk":"Studio")+"  ·  "+(space==null?"全局默认手册":title+"  ·  空间设置优先于全局默认");
        Scope.Items.Add("全局默认");if(space!=null)Scope.Items.Add("当前工作空间");
        Scope.SelectedIndex=space==null?0:1;
        foreach(var name in new[]{"Codex","TRAE","External"}) Actor.Items.Add(name);
        Actor.SelectedIndex=0;
        timer.Tick+=async (_,_)=>{timer.Stop();await RefreshPreview();};
        Loaded+=async (_,_)=>{
            try{
                var rows=await Request("catalog",new{});
                LoadEntries(rows);
                string group="";
                foreach(var (id,m) in entries){
                    var kind=Field(m,"group");
                    if(kind!=group){
                        Library.Items.Add(new ListBoxItem{Content=kind,IsHitTestVisible=false,Focusable=false,IsEnabled=false,FontSize=11,Foreground=Brushes.LightGray,Margin=new Thickness(0,5,0,0)});
                        group=kind;
                    }
                    Library.Items.Add(new ListBoxItem{Tag=id,Content=Field(m,"label")});
                    if(kind=="岗位"||kind=="专业软件"){
                        var item=new CheckBox{Content=Field(m,"label"),Tag=id,IsChecked=id=="planner"};
                        (kind=="岗位"?Roles:Software).Children.Add(item);
                        item.Checked+=SelectionUpdated;item.Unchecked+=SelectionUpdated;
                    }
                }
                loading=false;Library.SelectedIndex=1;
            }catch(Exception e){Feedback.Text=e.Message;Body.IsEnabled=false;SaveButton.IsEnabled=false;}
        };
        Closing+=CheckClose;
        Closed+=(_,_)=>{timer.Stop();previewGeneration++;};
    }
    static string Field(JsonNode row,string field)=>row[field]!.ToString();
    void LoadEntries(JsonNode rows){
        foreach(var row in rows.AsArray()){var m=row!;entries[Field(m,"id")]=m;}
    }
    internal async Task<JsonNode> Request(string op,object data) {
        using var p=StudioRuntime.Start("handbook",op,space??"global",mode);
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteAsync(JsonSerializer.Serialize(data));p.StandardInput.Close();
        await p.WaitForExitAsync();var output=await stdout;var error=await stderr;
        if(p.ExitCode!=0)throw new IOException(error.Split('\n').FirstOrDefault(l=>l.StartsWith("Error:"))??error.Trim());
        return JsonNode.Parse(output)!;
    }
    string Inherited(JsonNode m)=>Field(m,Global?"text":"global");
    string Saved(JsonNode m)=>Field(m,Global?"global":"effective");
    void DisplayEntry(){
        if(selected==null)return;
        loading=true;
        var m=entries[selected];
        EntryName.Text=Field(m,"label");
        var overridden=m[Global?"globalEdited":"localEdited"]!.GetValue<bool>();
        SourceLabel.Text=(Global?"全局":"当前空间")+"  ·  "+(drafts.ContainsKey(selected)?"草稿":overridden?"已自定义":Global?"继承内置正文":"继承全局默认");
        if(Global&&m["localEdited"]!.GetValue<bool>())SourceLabel.Text+=" · 此空间预览采用空间覆盖";
        Body.Text=drafts.TryGetValue(selected,out var draft)?draft??Inherited(m):Saved(m);
        ResetButton.Content=Global?"恢复内置正文":"恢复全局默认";
        loading=false;Mark();
    }
    void EntryChanged(object sender,SelectionChangedEventArgs e){
        if(loading||Library.SelectedItem is not ListBoxItem {Tag:string id})return;
        selected=id;DisplayEntry();
        var group=Field(entries[id],"group");
        if(group=="Agent")Actor.SelectedItem=id=="codex"?"Codex":id=="trae"?"TRAE":"External";
        if(group is "岗位" or "专业软件"){
            foreach(CheckBox b in (group=="岗位"?Roles:Software).Children)if((string)b.Tag==id)b.IsChecked=true;
        }
        Schedule();
    }
    void ScopeChanged(object sender,SelectionChangedEventArgs e){if(!loading){DisplayEntry();Schedule();}}
    void Mark(){
        SaveButton.IsEnabled=drafts.Count>0&&!saving;
        Scope.IsEnabled=!saving&&drafts.Count==0;
        Feedback.Text=drafts.Count>0?$"{drafts.Count} 份手册待保存 · 保存后从下一回合生效":"更改从下一回合生效，历史回合保留当时的原文。";
    }
    void BodyChanged(object sender,TextChangedEventArgs e){
        if(loading||selected==null)return;
        if(Body.Text==Saved(entries[selected]))drafts.Remove(selected);else drafts[selected]=Body.Text;
        Mark();Schedule();
    }
    void Reset(object sender,RoutedEventArgs e){
        if(selected==null)return;
        if(entries[selected][Global?"globalEdited":"localEdited"]!.GetValue<bool>())drafts[selected]=null;else drafts.Remove(selected);
        DisplayEntry();Schedule();
    }
    void SelectionUpdated(object sender,RoutedEventArgs e){if(!loading)Schedule();}
    void Schedule(){previewGeneration++;timer.Stop();timer.Start();}
    async Task RefreshPreview(){
        var generation=previewGeneration;
        string[] Checked(Panel panel)=>panel.Children.Cast<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToArray();
        try{
            var overrides=new Dictionary<string,string>();
            foreach(var (id,value) in drafts){
                var m=entries[id];
                if(Global&&m["localEdited"]!.GetValue<bool>())continue;
                overrides[id]=value??Inherited(m);
            }
            var node=await Request("preview",new{actor=Actor.SelectedItem?.ToString(),roles=Checked(Roles),software=Checked(Software),overrides});
            if(generation!=previewGeneration||!IsLoaded)return;
            PreviewMeta.Text="手册 "+Field(node,"version")[..12]+" · "+string.Join(" / ",node["modules"]!.AsArray().Select(x=>x!.ToString()));
            FullPrompt.Text=Field(node,"text");
        }catch(Exception e){if(generation==previewGeneration){FullPrompt.Clear();PreviewMeta.Text=e.Message;}}
    }
    async void Save(object sender,RoutedEventArgs e){
        if(saving||!drafts.Any())return;
        saving=true;IsEnabled=false;
        try{
            var changes=drafts.Select(d=>new{id=d.Key,body=d.Value,rev=entries[d.Key][Global?"globalRev":"localRev"]!.GetValue<int>()}).ToArray();
            LoadEntries(await Request("save",new{scope=Global?"global":"space",changes}));
            drafts.Clear();DisplayEntry();Schedule();Feedback.Text="已保存。下一回合将加载更新后的手册。";
        }catch(Exception ex){Feedback.Text=ex.Message;}
        finally{saving=false;IsEnabled=true;SaveButton.IsEnabled=drafts.Count>0;Scope.IsEnabled=drafts.Count==0;}
    }
    void CloseDialog(object sender,RoutedEventArgs e)=>Close();
    void CheckClose(object? sender,CancelEventArgs e){
        if(saving){e.Cancel=true;return;}
        if(drafts.Count>0&&MessageBox.Show(this,"关闭将丢弃尚未保存的手册更改。继续关闭？","未保存的更改",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)e.Cancel=true;
    }
}
