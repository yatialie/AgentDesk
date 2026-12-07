using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace AgentDesk;

public partial class FilePreviewWindow : Window {
    const string Host="preview.agentdesk.invalid";
    const int PageBytes=512;
    readonly string initialFile;
    Task? initialization;
    FilePreviewContent? content;
    string path="",pageUrl="";
    long version,pageIndex,pageCount,readVersion;
    bool bytes,closed;

    internal FilePreviewWindow(string file){
        InitializeComponent();
        initialFile=file;
        InitializeEditing();
        Loaded+=async(_,_)=>await OpenFile(initialFile);
        Closed+=(_,_)=>{closed=true;version++;readVersion++;Browser.Dispose();content?.Dispose();};
    }
    static string? Choose(Window owner,string? directory){
        var picker=new OpenFileDialog{Title="选择要预览的文件",Filter="所有文件 (*.*)|*.*",CheckFileExists=true,DereferenceLinks=false};
        if(Directory.Exists(directory))picker.InitialDirectory=directory;
        return picker.ShowDialog(owner)==true?picker.FileName:null;
    }
    internal static void PickAndShow(Window owner,string? directory){
        if(Choose(owner,directory) is string file)new FilePreviewWindow(file){Owner=owner}.ShowDialog();
    }
    async void ChooseFile(object sender,RoutedEventArgs e){
        if(Choose(this,Path.GetDirectoryName(path)) is string file)await OpenFile(file);
    }
    internal async Task OpenFile(string file){
        if(!ConfirmEdits())return;
        ResetEditing();
        var current=++version;
        content?.Dispose();
        content=new FilePreviewContent(file,$"https://input.agentdesk.invalid/{Guid.NewGuid():N}");
        readVersion++;pageIndex=0;path=file;
        FileTitle.Text=Path.GetFileName(file);FileTitle.ToolTip=file;
        FileMeta.Text="";Title=FileTitle.Text+" · 文件预览";
        SetBytes(false);StatusText.Text="正在打开文件…";
        pageUrl=$"https://{Host}/index.html?view={current}";
        try{
            var info=new FileInfo(file);
            FileMeta.Text=$"{info.Length:N0} 字节   ·   {info.DirectoryName}";
            EditToggle.Visibility=EditableTextFile.Supported(file)&&info.Length<=EditableTextFile.Limit?Visibility.Visible:Visibility.Collapsed;
            initialization??=InitializeBrowser();
            await initialization;
            if(closed||version!=current||bytes||editFile!=null)return;
            Browser.CoreWebView2.Navigate(pageUrl);
        }catch(Exception e){if(!closed&&version==current&&editFile==null)await ShowBytes("内容预览不可用。"+e.Message);}
    }
    async Task InitializeBrowser(){
        var assets=Path.Combine(AppContext.BaseDirectory,"viewer");
        if(!File.Exists(Path.Combine(assets,"index.html")))throw new IOException("缺少查看器资源。");
        var data=Path.Combine(Path.GetDirectoryName(StudioRuntime.Root)!,"preview-browser");
        var env=await CoreWebView2Environment.CreateAsync(null,data);
        if(closed)return;
        await Browser.EnsureCoreWebView2Async(env);
        if(closed)return;
        var core=Browser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.Settings.IsStatusBarEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false;
        core.Settings.IsGeneralAutofillEnabled=false;
        core.SetVirtualHostNameToFolderMapping(Host,assets,CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting+=(_,e)=>{if(e.Uri!=pageUrl&&!((bytes||editFile!=null)&&e.Uri=="about:blank"))e.Cancel=true;};
        core.FrameNavigationStarting+=(_,e)=>{if(e.Uri!="about:blank"&&!e.Uri.StartsWith("blob:https://"+Host+"/",StringComparison.Ordinal))e.Cancel=true;};
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.DownloadStarting+=(_,e)=>e.Cancel=true;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested+=(_,e)=>{
            if(!closed&&!bytes&&editFile==null&&content!=null&&e.Request.Uri==content.Url){
                e.Response=content.Read(env,e.Request);
                return;
            }
            if(!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri) ||
               !(uri.Scheme=="https"&&uri.IsDefaultPort&&uri.Host==Host || uri.Scheme is "data" or "blob" or "about"))
                e.Response=env.CreateWebResourceResponse(null,403,"Offline preview","");
        };
        core.WebMessageReceived+=async(_,e)=>{
            if(closed||bytes||editFile!=null||e.Source!=pageUrl)return;
            try{
                using var doc=JsonDocument.Parse(e.WebMessageAsJson);
                var msg=doc.RootElement;
                switch(msg.GetProperty("state").GetString()){
                    case "ready":
                        core.PostWebMessageAsJson(JsonSerializer.Serialize(content!.Describe()));break;
                    case "shown":StatusText.Text="内容预览";break;
                    case "bytes":await ShowBytes(msg.GetProperty("detail").GetString()??"原始字节");break;
                }
            }catch(Exception err){await ShowBytes("无法读取内容。"+err.Message);}
        };
        core.ProcessFailed+=async(_,e)=>{if(!closed&&!bytes&&editFile==null)await ShowBytes("查看器进程中断，可查看原始字节。");};
        core.NavigationCompleted+=async(_,e)=>{
            if(!closed&&!bytes&&editFile==null&&!e.IsSuccess&&e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                await ShowBytes("查看器页面加载失败。");
        };
    }
    void SetBytes(bool value){
        bytes=value;
        Browser.Visibility=value?Visibility.Collapsed:Visibility.Visible;
        BytePanel.Visibility=value?Visibility.Visible:Visibility.Collapsed;
        ViewToggle.Content=value?"重试内容预览":"原始字节";
    }
    async Task ShowBytes(string reason){
        SetBytes(true);StatusText.Text=reason;
        if(!closed && Browser.CoreWebView2 is { } core){
            try{core.Navigate("about:blank");}catch(System.Runtime.InteropServices.COMException){}catch(InvalidOperationException){}
        }
        await ReadPage(pageIndex);
    }
    async void SwitchView(object sender,RoutedEventArgs e){
        if(bytes){if(initialization?.IsFaulted==true)initialization=null;await OpenFile(path);}
        else await ShowBytes("原始字节 · 十六进制 / ASCII");
    }
    internal async Task ReadPage(long requested){
        var read=++readVersion;
        try{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096,true);
            var length=input.Length;
            pageCount=length==0?1:(length-1)/PageBytes+1;
            pageIndex=Math.Clamp(requested,0,pageCount-1);
            var start=pageIndex*PageBytes;input.Position=start;
            var buffer=new byte[PageBytes];
            int count=await input.ReadAtLeastAsync(buffer,PageBytes,throwOnEndOfStream:false);
            if(closed||read!=readVersion||!bytes)return;
            var text=new StringBuilder();
            for(int i=0;i<count;i+=16){
                text.Append((start+i).ToString("X8")).Append("   ");
                for(int j=0;j<16;j++)text.Append(i+j<count?buffer[i+j].ToString("X2")+" ":"   ");
                text.Append("  ");
                for(int j=i;j<Math.Min(i+16,count);j++)text.Append(buffer[j] is >=32 and <=126?(char)buffer[j]:'.');
                text.AppendLine();
            }
            HexText.Text=count==0?"（空文件）":text.ToString();HexText.ScrollToHome();
            PageNumber.Text=(pageIndex+1).ToString();PageTotal.Text="/ "+pageCount.ToString("N0");
            Previous.IsEnabled=pageIndex>0;Next.IsEnabled=pageIndex+1<pageCount;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            if(closed||read!=readVersion)return;
            HexText.Clear();Previous.IsEnabled=Next.IsEnabled=false;PageNumber.Clear();PageTotal.Text="";StatusText.Text="无法打开文件。"+e.Message;
        }
    }
    async void PrevPage(object sender,RoutedEventArgs e)=>await ReadPage(pageIndex-1);
    async void NextPage(object sender,RoutedEventArgs e)=>await ReadPage(pageIndex+1);
    async void PageKey(object sender,KeyEventArgs e){
        if(e.Key!=Key.Enter)return;e.Handled=true;
        if(long.TryParse(PageNumber.Text,out var page)&&page>0)await ReadPage(page-1);
        else PageNumber.Text=(pageIndex+1).ToString();
    }
}
