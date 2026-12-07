using System.Windows;
using System.Windows.Controls;
using AgentDesk;

internal static partial class Program {
    static async Task VerifySpaceLibrary(StudioWindow window,string id){
        var spaces=(ListBox)window.FindName("Spaces");
        var state=(ComboBox)window.FindName("SpaceState");var category=(ComboBox)window.FindName("SpaceCategory");
        var search=(TextBox)window.FindName("SpaceSearch");
        void ClickItem(string name){
            var row=(ListBoxItem)spaces.SelectedItem;
            row.ContextMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        async Task EditName(string menu,string title,string text){
            _=window.Dispatcher.InvokeAsync(()=>ClickItem(menu));
            await Until(()=>Application.Current.Windows.Cast<Window>().Any(w=>w.Title==title));
            var dialog=Application.Current.Windows.Cast<Window>().Single(w=>w.Title==title);
            var form=(StackPanel)dialog.Content;
            if(form.Children.OfType<ComboBox>().FirstOrDefault() is { } combo)combo.Text=text;
            else form.Children.OfType<TextBox>().Single().Text=text;
            form.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        await EditName("重命名…","重命名空间","网站前端");
        await Until(()=>((TextBlock)window.FindName("TitleText")).Text=="网站前端");
        using(var reader=System.IO.File.OpenRead(System.IO.Path.Combine(StudioRuntime.Root,id,"run.json"))){
            await EditName("设置分类…","设置分类","开发");
            await Task.Delay(350);
        }
        await Until(()=>category.Items.Cast<object>().Any(c=>c.ToString()=="开发"));
        category.SelectedItem=category.Items.Cast<object>().Single(c=>c.ToString()=="开发");
        search.Text="zzzzz";await Until(()=>spaces.Items.Count==0);
        search.Text="网站";await Until(()=>spaces.Items.Count==1);
        ClickItem("置顶");
        await Until(()=>((ListBoxItem)spaces.Items[0]).ContextMenu.Items.OfType<MenuItem>().Any(i=>Equals(i.Header,"取消置顶")));
        ClickItem("归档");await Until(()=>spaces.Items.Count==0);
        state.SelectedIndex=1;await Until(()=>spaces.Items.Count==1);
        await StudioRuntime.Command("manage",id,"delete");
        // Reload the catalog via the normal Desk/Studio switches.
        ((RadioButton)window.FindName("StudioMode")).IsChecked=true;
        ((RadioButton)window.FindName("DeskMode")).IsChecked=true;
        await Until(()=>((TextBlock)window.FindName("Status")).Text=="此筛选下没有空间");
        state.SelectedIndex=2;await Until(()=>spaces.Items.Count==1);
        var restore=(Button)window.FindName("EmptyAction");
        if(!Equals(restore.Content,"恢复空间"))throw new Exception("Missing trash restore");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>state.SelectedIndex==1 && spaces.Items.Count==1);
        ClickItem("移回使用中");await Until(()=>spaces.Items.Count==0);
        state.SelectedIndex=0;
        await Until(()=>((Button)window.FindName("PublishTask")).IsEnabled && (spaces.SelectedItem as ListBoxItem)?.Tag as string==id);
        Console.WriteLine("Workspace UI: rename, category, search, pin, archive, trash restore and unarchive passed.");
    }
}
