using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using AgentDesk;

internal static partial class Program {
    static async Task VerifyModes(StudioWindow window,string root){
        var desk=(RadioButton)window.FindName("DeskMode");
        var studio=(RadioButton)window.FindName("StudioMode");
        var status=(TextBlock)window.FindName("Status");
        var spaces=(ListBox)window.FindName("Spaces");
        await Until(()=>desk.IsChecked==true && status.Text=="暂无本机空间");
        if(!((FrameworkElement)window.FindName("EmptySpace")).IsVisible)throw new Exception("Missing first-run Desk entry");

        var folder=Directory.CreateDirectory(Path.Combine(root,"website")).FullName;
        var created=JsonNode.Parse(await StudioRuntime.Command("new","Website",folder,"desk"))!;
        var id=created["Id"]!.ToString();
        studio.IsChecked=true;desk.IsChecked=true;
        await Until(()=>((Button)window.FindName("PublishTask")).IsEnabled);
        if(spaces.Items.Count!=1 || (spaces.SelectedItem as ListBoxItem)?.Tag as string!=id)throw new Exception("Desk listed other spaces");
        await VerifySpaceLibrary(window,id);
        ((Button)window.FindName("ViewSwitch")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        foreach(var name in new[]{"GameSamples","AssetPreviewPanel","GameInspector","EditorJobsTab"}){
            if(((FrameworkElement)window.FindName(name)).IsVisible)throw new Exception("Desk displays "+name);
        }
        foreach(var name in new[]{"Events","Recipients","Members"}){
            if(!((FrameworkElement)window.FindName(name)).IsVisible)throw new Exception("Missing Desk collaboration UI "+name);
        }
        var settings=(Button)window.FindName("HandbookSettings");
        _=window.Dispatcher.InvokeAsync(()=>settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        await Until(()=>Application.Current.Windows.OfType<HandbookWindow>().Any(w=>((TextBox)w.FindName("FullPrompt")).Text.Contains("task_assign")));
        var handbook=Application.Current.Windows.OfType<HandbookWindow>().Single();
        if(((TextBox)handbook.FindName("FullPrompt")).Text.Contains("blender_build") || ((Panel)handbook.FindName("Software")).Children.Count!=0)
            throw new Exception("Game tools leaked into Desk settings");
        handbook.Close();
        using var writer=new StudioClient.Connection(StudioRuntime.Start("mcp",id,"WebWorker"));
        await writer.Call("initialize",new{protocolVersion="2025-11-25"});
        var recipients=(ComboBox)window.FindName("Recipients");
        await Until(()=>recipients.Items.Contains("WebWorker"));

        // Publish through the same form a Desk user sees.
        _=window.Dispatcher.InvokeAsync(()=>((Button)window.FindName("PublishTask")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        await Until(()=>Application.Current.Windows.Cast<Window>().Any(w=>w.Title=="发布任务"));
        var dialog=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="发布任务");
        var form=(StackPanel)((ScrollViewer)dialog.Content).Content;
        if(form.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("专业软件")))throw new Exception("Desk offered DCC handbooks");
        form.Children.OfType<ComboBox>().First().SelectedItem="WebWorker";
        var fields=form.Children.OfType<TextBox>().ToList();
        fields[0].Text="更新首页";fields[1].Text="检查标题及构建结果";
        form.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using var desktop=new StudioClient(id);
        await Until(()=>((ListBox)window.FindName("Tasks")).Items.Count==1);
        var task=(await desktop.Tool("workspace_inspect",new{}))["tasks"]![0]!["id"]!.ToString();
        studio.IsChecked=true;
        var response=await writer.Call("tools/call",new{name="task_update",arguments=new{id=task,status="active",progress=43}});
        if(response["isError"]?.GetValue<bool>()==true)throw new Exception(response.ToJsonString());
        await Until(()=>((ListBox)window.FindName("Tasks")).Items.Count==1000);
        desk.IsChecked=true;
        var home=(TaskCenter)window.FindName("Home");
        await Until(()=>((TextBlock)home.FindName("Percent")).Text=="43%");
        if(status.Text.Contains("编辑器")||!home.IsVisible)throw new Exception("Desk monitor shows game state");
        await writer.Call("tools/call",new{name="task_update",arguments=new{id=task,status="active",
            work=new{completed=3,total=7,unit="个页面"},note="已核对首页、导航和登录页，正在检查表单校验。"}});
        await Until(()=>((TextBlock)home.FindName("MeasureText")).Text.Contains("剩余 4"));
        if(((ListBox)home.FindName("ActivityFeed")).Items.Cast<TaskCenter.Activity>().All(a=>!a.Body.Contains("3 / 7")))throw new Exception("Desk activity missing measured update");
        if(Environment.GetEnvironmentVariable("AGENTDESK_MONITOR_PREVIEW") is string output){
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            var content=(FrameworkElement)window.Content;
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(content);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var file=File.Create(output);encoder.Save(file);
        }
        studio.IsChecked=true;
        await Until(()=>((ListBox)window.FindName("Tasks")).Items.Count==1000);
        var reopened=new StudioWindow{ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        if(((RadioButton)reopened.FindName("StudioMode")).IsChecked!=true)throw new Exception("Mode preference lost");
        reopened.Close();
        File.WriteAllText(Path.Combine(StudioRuntime.Root,id,"pause"),"test finished");
        Console.WriteLine("Desk/Studio WPF switch, empty state, mode-specific spaces and settings, Desk publish, background progress and remembered mode passed.");
    }
}
