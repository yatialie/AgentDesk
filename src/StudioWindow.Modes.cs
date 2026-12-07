using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AgentDesk;

public partial class StudioWindow {
    string mode = "desk";
    bool Studio => mode == "studio";
    long listRequest;
    readonly Dictionary<string,string> lastSpaces = new();
    static string PreferenceFile => Path.Combine(Path.GetDirectoryName(StudioRuntime.Root)!, "workbench-mode.json");

    static string LastMode(){
        try{return Disk.Read<string>(PreferenceFile)=="studio"?"studio":"desk";}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){return "desk";}
    }
    void SaveMode(){
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)!);
            Disk.Save(PreferenceFile,mode);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text=ex.Message;}
    }
    async void ModeChanged(object sender,RoutedEventArgs e){
        if(sender is RadioButton {Tag:string next} && mode!=next)await ChangeMode(next);
    }
    async Task ChangeMode(string next,string? pick=null,bool reveal=false){
        if(space!=null)lastSpaces[mode]=space;
        mode=next;
        ResetLibraryFilters();
        Spaces.Items.Clear();
        ApplyMode();
        SaveMode();
        await LoadSpaces(pick??lastSpaces.GetValueOrDefault(next),reveal);
    }
    void ApplyMode(){
        (Studio?StudioMode:DeskMode).IsChecked=true;
        Title=Studio?"AgentDesk Studio · 游戏制作":"AgentDesk · 通用协作";
        var game=Studio?Visibility.Visible:Visibility.Collapsed;
        GameSamples.Visibility=AssetPreviewPanel.Visibility=PreviewSplitter.Visibility=EditorJobsTab.Visibility=GameInspector.Visibility=game;
        PreviewRow.MinHeight=Studio?205:0;
        PreviewRow.Height=Studio?new GridLength(1.13,GridUnitType.Star):new GridLength(0);
        SplitterRow.Height=new GridLength(Studio?5:0);
        CollaborationTabs.SelectedIndex=0;
        EmptyTitle.Text=Studio?"创建游戏工作空间":"创建 Desk 工作空间";
        EmptyHint.Text=Studio?"选择游戏项目目录，与 Agent 一起制作和验收资产。":"选择文档目录或代码仓库，然后向空间成员发布任务。";
        SetWorkspaceView(false);
    }
    void SetWorkspaceView(bool details){
        bool selected=space!=null;
        ViewSwitch.IsEnabled=OpenProject.IsEnabled=selected;
        McpButton.IsEnabled=selected && ReplayFolder(space)==null;
        EmptySpace.Visibility=selected?Visibility.Collapsed:Visibility.Visible;
        Home.Visibility=selected&&!details?Visibility.Visible:Visibility.Collapsed;
        WorkspaceTools.Visibility=selected&&details?Visibility.Visible:Visibility.Collapsed;
        ViewSwitch.Content=details?"返回任务中心":Studio?"资产与协作  ↗":"协作记录  ↗";
    }
}
