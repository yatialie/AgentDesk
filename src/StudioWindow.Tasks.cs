using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AgentDesk;
public partial class StudioWindow {
    void SwitchView(object sender,RoutedEventArgs args){
        SetWorkspaceView(WorkspaceTools.Visibility!=Visibility.Visible);
    }

    Window TaskDialog(string title,double width,double height){
        var window=new Window{Owner=this,Title=title,Width=width,Height=height,MinWidth=380,MinHeight=300,
            FontFamily=FontFamily,Foreground=B("#222434"),Background=B("#F6F4FA"),WindowStartupLocation=WindowStartupLocation.CenterOwner};
        window.Loaded+=(_,_)=>{
            if(!SystemParameters.ClientAreaAnimation || window.Content is not FrameworkElement content)return;
            var offset=new TranslateTransform();content.RenderTransform=offset;
            offset.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(9,0,TimeSpan.FromMilliseconds(220)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        };
        return window;
    }
    void InspectTask(TaskCenter.Entry entry){
        var connection=client;
        var window=TaskDialog(entry.Status=="review"?"任务验收":"任务详情",610,520);
        var content=new StackPanel{Margin=new Thickness(22)};
        window.Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        content.Children.Add(Txt(entry.Id+"    /    "+entry.Owner+"    /    "+entry.StatusLabel,12,"#625778"));
        content.Children.Add(Txt(entry.Title,23,"#252236"));
        void Section(string heading,string text){
            if(string.IsNullOrWhiteSpace(text))return;
            var label=Txt(heading,12,"#625778");label.Margin=new Thickness(0,14,0,3);content.Children.Add(label);
            var body=new TextBox{Text=text,IsReadOnly=true,BorderThickness=new Thickness(0),TextWrapping=TextWrapping.Wrap,Background=Brushes.Transparent,Foreground=B("#27253B"),Padding=new Thickness(0)};
            content.Children.Add(body);
        }
        Section("交付与验收要求",entry.Field("detail"));
        Section("前置任务",string.Join("、",A(entry.Data,"depends").Select(n=>n?.ToString())));
        Section("执行进度",string.Join("\n",new[]{entry.Units,entry.Field("progress_note")}.Where(s=>s.Length>0)));
        Section("交付说明",entry.Field("delivery"));
        if(entry.Field("delivery").Length>0){
            var dir=ReplayFolder(space)??V(snapshot?["space"],"Project");
            var preview=new Button{Content="预览交付文件…",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,0)};
            preview.Click+=(_,_)=>FilePreviewWindow.PickAndShow(window,dir);content.Children.Add(preview);
            var folder=new Button{Content="打开交付目录  ↗",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,0)};
            folder.Click+=OpenFolder;content.Children.Add(folder);
        }
        Section("验收意见",entry.Field("feedback"));
        if(connection!=null && entry.Status=="review" && entry.Data["submission"] is JsonNode submission){
            var label=Txt("验收意见（退回时必填）",12,"#625778");label.Margin=new Thickness(0,16,0,4);content.Children.Add(label);
            var comment=new TextBox{AcceptsReturn=true,MinHeight=54,MaxLength=6000,TextWrapping=TextWrapping.Wrap};content.Children.Add(comment);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};content.Children.Add(actions);
            async Task Decide(string decision){
                var feedback=comment.Text.Trim();
                if(decision=="return"&&feedback.Length==0){comment.Focus();label.Text="请填写退回原因";return;}
                var request=new Dictionary<string,object>{{"id",entry.Id},{"submission",submission.GetValue<long>()},{"decision",decision}};
                if(feedback.Length>0)request["note"]=feedback;
                actions.IsEnabled=false;
                try{await connection.Tool("task_review",request);window.Close();await Refresh();}
                catch(Exception e){label.Text=e.Message;actions.IsEnabled=true;}
            }
            var reject=new Button{Content="退回修改",Margin=new Thickness(0,0,7,0)};
            reject.Click+=async(_,_)=>await Decide("return");actions.Children.Add(reject);
            var accept=new Button{Content="通过验收",Background=B("#6551B9"),Foreground=Brushes.White};
            accept.Click+=async(_,_)=>await Decide("accept");actions.Children.Add(accept);
        }
        window.ShowDialog();
    }
}
