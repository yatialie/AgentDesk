using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentDesk;

public partial class StudioWindow {
    readonly List<JsonObject> library=[];
    bool updatingLibrary;
    bool TrashView => SpaceState.SelectedIndex==2;
    string? SelectedId => (Spaces.SelectedItem as ListBoxItem)?.Tag as string;
    JsonObject? SelectedSpace => library.Find(info=>V(info,"Id")==SelectedId);
    static bool Flag(JsonObject info,string key)=>info[key]?.GetValue<bool>()==true;
    static int SectionOf(JsonObject info)=>Flag(info,"Deleted")?2:Flag(info,"Archived")?1:0;
    sealed record CategoryChoice(string? Value,string Label){public override string ToString()=>Label;}
    IEnumerable<string> Categories()=>library.Select(info=>V(info,"Category")).Where(s=>s.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);

    void ResetLibraryFilters(){
        updatingLibrary=true;
        try{SpaceState.SelectedIndex=0;SpaceSearch.Clear();SpaceCategory.SelectedIndex=0;}
        finally{updatingLibrary=false;}
    }

    async Task LoadSpaces(string? pick=null,bool reveal=false){
        var request=++listRequest;
        try{
            var rows=JsonNode.Parse(await StudioRuntime.Command("list"))!.AsArray();
            if(request!=listRequest)return;
            library.Clear();
            library.AddRange(rows.OfType<JsonObject>().Where(row=>(row["Mode"]?.ToString()??"studio")==mode));
            if(Studio){
                foreach(var (id,title) in new[]{("handbook-replay","停车挡  ·  提示词实测回放"),("ue-replay","地下车库  ·  UE 实测回放"),("replay","导航信标  ·  实测回放")}){
                    if(File.Exists(Path.Combine(ReplayFolder(id)!,"workspace.json")))library.Add(new JsonObject{["Id"]=id,["Title"]=title});
                }
            }
            var chosen=library.Find(row=>V(row,"Id")==pick);
            updatingLibrary=true;
            try{
                var previous=(SpaceCategory.SelectedItem as CategoryChoice)?.Value;
                var choices=new List<CategoryChoice>{new(null,"全部分类"),new("","未分类")};
                choices.AddRange(Categories().Select(name=>new CategoryChoice(name,name)));
                SpaceCategory.ItemsSource=choices;
                SpaceCategory.SelectedItem=choices.FirstOrDefault(c=>c.Value==previous)??choices[0];
                if(reveal && chosen!=null){
                    SpaceState.SelectedIndex=SectionOf(chosen);
                    SpaceSearch.Clear();SpaceCategory.SelectedIndex=0;
                }
            }finally{updatingLibrary=false;}
            ShowLibrary(pick??SelectedId);
        }catch(Exception e){if(request==listRequest)Status.Text=e.Message;}
    }

    void LibraryFilterChanged(object sender,RoutedEventArgs e){
        if(!IsLoaded||updatingLibrary)return;
        ShowLibrary(SelectedId);
    }

    void ShowLibrary(string? pick){
        var query=SpaceSearch.Text.Trim();
        var category=(SpaceCategory.SelectedItem as CategoryChoice)?.Value;
        updatingLibrary=true;
        try{
            Spaces.Items.Clear();
            foreach(var info in library.Where(i=>SectionOf(i)==SpaceState.SelectedIndex).OrderByDescending(i=>Flag(i,"Pinned"))){
                var id=V(info,"Id");var title=V(info,"Title");var group=V(info,"Category");var project=V(info,"Project");
                bool replay=ReplayFolder(id)!=null;
                if(category!=null && (replay||!category.Equals(group,StringComparison.OrdinalIgnoreCase)))continue;
                if(!title.Contains(query,StringComparison.OrdinalIgnoreCase)&&!project.Contains(query,StringComparison.OrdinalIgnoreCase))continue;
                var panel=new StackPanel();
                panel.Children.Add(Txt((Flag(info,"Pinned")?"★  ":"")+title,14,replay?"#B6DABF":"#DBE5E1"));
                if(!replay){
                    string created=DateTimeOffset.TryParse(V(info,"Created"),out var when)?when.ToLocalTime().ToString("MM/dd"):"";
                    panel.Children.Add(Txt((group.Length>0?group:"未分类")+"  ·  "+created,11,"#A9B6BD"));
                }
                var row=new ListBoxItem{Content=panel,Tag=id,ToolTip=replay?title:project};
                if(!replay){
                    row.PreviewMouseRightButtonDown+=(_,_)=>row.IsSelected=true;
                    row.ContextMenu=SpaceMenu(info);
                }
                Spaces.Items.Add(row);
            }
            Spaces.SelectedItem=Spaces.Items.Cast<ListBoxItem>().FirstOrDefault(i=>(string)i.Tag==pick)??Spaces.Items.Cast<ListBoxItem>().FirstOrDefault();
        }finally{updatingLibrary=false;}
        SelectLibraryRow();
        if(Spaces.Items.Count==0)Status.Text=library.Count==0?"暂无本机空间":"此筛选下没有空间";
    }

    void UpdateLibraryActions(){
        ManageSpaces.IsEnabled=SelectedSpace is { } row && ReplayFolder(V(row,"Id"))==null;
        bool filtered=SpaceState.SelectedIndex!=0 || SpaceSearch.Text.Length>0 || SpaceCategory.SelectedIndex>0;
        EmptyTitle.Text=TrashView && SelectedId!=null?"空间已移入回收站":filtered?"此筛选下没有空间":Studio?"创建游戏工作空间":"创建 Desk 工作空间";
        EmptyHint.Text=TrashView && SelectedId!=null?"恢复后可以继续查看任务、交付和协作记录。":filtered?"可以更改状态、分类或搜索词。":Studio?"选择游戏项目目录，与 Agent 一起制作和验收资产。":"选择文档目录或代码仓库，然后向空间成员发布任务。";
        EmptyAction.Content=TrashView && SelectedId!=null?"恢复空间":filtered?"清除筛选":"选择工作目录";
    }

    async void EmptySpaceAction(object sender,RoutedEventArgs e){
        if(TrashView&&SelectedId is string id){await Manage(id,"restore",reveal:true);return;}
        if(SpaceState.SelectedIndex!=0||SpaceCategory.SelectedIndex>0||SpaceSearch.Text.Length>0){ResetLibraryFilters();ShowLibrary(space);return;}
        NewSpace(sender,e);
    }

    void ManageSelectedSpace(object sender,RoutedEventArgs e){
        if(SelectedSpace is not { } info)return;
        var menu=SpaceMenu(info);menu.PlacementTarget=ManageSpaces;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;
    }
    ContextMenu SpaceMenu(JsonObject info){
        string id=V(info,"Id");
        var menu=new ContextMenu();
        void Item(string title,Action click){var item=new MenuItem{Header=title};item.Click+=(_,_)=>click();menu.Items.Add(item);}
        if(Flag(info,"Deleted")){
            Item("恢复空间",()=>_=Manage(id,"restore",reveal:true));
            return menu;
        }
        Item("重命名…",()=>EditLibraryName(info,false));
        Item("设置分类…",()=>EditLibraryName(info,true));
        bool pinned=Flag(info,"Pinned"),archived=Flag(info,"Archived");
        Item(pinned?"取消置顶":"置顶",()=>_=Manage(id,pinned?"unpin":"pin"));
        Item(archived?"移回使用中":"归档",()=>_=Manage(id,archived?"unarchive":"archive"));
        menu.Items.Add(new Separator());
        Item("删除到回收站…",()=>{
            if(MessageBox.Show(this,$"将「{V(info,"Title")}」移入回收站？项目文件和任务记录会保留，正在执行的任务会继续。","删除空间",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK)
                _=Manage(id,"delete");
        });
        return menu;
    }

    async Task Manage(string id,string action,string value="",bool reveal=false){
        var original=mode;
        try{
            await StudioRuntime.Command("manage",id,action,value);
            if(original!=mode)return;
            await LoadSpaces(id,reveal);
        }catch(Exception e){Alert(e.Message);}
    }
    void EditLibraryName(JsonObject info,bool category){
        var dialog=TaskDialog(category?"设置分类":"重命名空间",400,200);
        dialog.MinHeight=170;dialog.ResizeMode=ResizeMode.NoResize;dialog.SizeToContent=SizeToContent.Height;
        var form=new StackPanel{Margin=new Thickness(18)};dialog.Content=form;
        var label=Txt(category?"选择已有分类，或输入新分类。留空可移除分类。":"空间名称",13,"#51485D");form.Children.Add(label);
        var group=new ComboBox{IsEditable=true,ItemsSource=Categories().ToArray(),Text=V(info,"Category")};
        var name=new TextBox{Text=V(info,"Title"),MaxLength=120};
        Control input=category?group:name;
        input.Margin=new Thickness(0,8,0,14);form.Children.Add(input);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="取消",IsCancel=true};var save=new Button{Content="保存",IsDefault=true,Margin=new Thickness(6,0,0,0)};
        actions.Children.Add(cancel);actions.Children.Add(save);form.Children.Add(actions);
        string value="";
        save.Click+=(_,_)=>{
            value=(category?group.Text:name.Text).Trim();
            if((!category&&value.Length==0)||value.Length>(category?40:120)){label.Text=category?"分类最多 40 个字符":"请输入 1 至 120 个字符";return;}
            dialog.DialogResult=true;
        };
        dialog.Loaded+=(_,_)=>{input.Focus();if(!category)name.SelectAll();};
        if(dialog.ShowDialog()==true)_=Manage(V(info,"Id"),category?"category":"rename",value);
    }
}
