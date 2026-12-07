using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;
using Microsoft.Win32;

namespace AgentDesk;

public partial class FilePreviewWindow {
    EditableTextFile? editFile;
    DelimitedText? table;
    bool gridDirty;
    bool Unsaved=>editFile!=null&&(Editor.IsModified||gridDirty);

    void InitializeEditing(){
        SearchPanel.Install(Editor.TextArea);
        var changes=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ICSharpCode.AvalonEdit.TextEditor.IsModifiedProperty,Editor.GetType());
        EventHandler onChange=(_,_)=>UpdateEditStatus();
        changes.AddValueChanged(Editor,onChange);Closed+=(_,_)=>changes.RemoveValueChanged(Editor,onChange);
        Closing+=(_,e)=>{if(!ConfirmEdits())e.Cancel=true;};
    }
    void ResetEditing(){
        editFile=null;table=null;gridDirty=false;
        Editor.Visibility=CellGrid.Visibility=EditActions.Visibility=EditToggle.Visibility=Visibility.Collapsed;
        CellGrid.ItemsSource=null;CellGrid.Columns.Clear();
        Editor.Text="";Editor.IsModified=false;
        EditToggle.Content="编辑";EditToggle.IsEnabled=true;ViewToggle.Visibility=Visibility.Visible;
    }
    async void ToggleEditing(object sender,RoutedEventArgs e){
        if(editFile!=null){await OpenFile(path);return;}
        await BeginEdit();
    }
    internal async Task BeginEdit(){
        var request=version;
        var file=path;
        EditToggle.IsEnabled=false;
        try{
            var document=await Task.Run(()=>EditableTextFile.Load(file));
            if(closed||request!=version)return;
            readVersion++;editFile=document;bytes=false;
            Browser.Visibility=BytePanel.Visibility=ViewToggle.Visibility=Visibility.Collapsed;
            if(Browser.CoreWebView2 is { } core)core.Navigate("about:blank");
            Editor.Text=document.Text;Editor.IsModified=false;Editor.Document.UndoStack.ClearAll();
            var ext=Path.GetExtension(file).ToLowerInvariant();
            Editor.SyntaxHighlighting=HighlightingManager.Instance.GetDefinitionByExtension(ext);
            Editor.Visibility=EditActions.Visibility=Visibility.Visible;EditToggle.Content="返回预览";
            TableToggle.Visibility=ext is ".csv" or ".tsv"?Visibility.Visible:Visibility.Collapsed;
            TableToggle.Content="表格视图";
            UpdateEditStatus();
            if(TableToggle.Visibility==Visibility.Visible)ShowTable();
            else Editor.Focus();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException){
            if(!closed&&request==version)StatusText.Text=e is DecoderFallbackException?"编辑支持 UTF-8 和带 BOM 的 Unicode 文件，当前编码无法识别。":e.Message;
        }finally{if(request==version)EditToggle.IsEnabled=true;}
    }
    void UpdateEditStatus(){
        if(editFile==null)return;
        string status=Unsaved?"未保存":"已载入";
        Title=(Unsaved?"* ":"")+Path.GetFileName(path)+" · 文件编辑";
        StatusText.Text=(table!=null?$"表格编辑 · {table.Table.Rows.Count} 行 × {table.Table.Columns.Count} 列":"文本编辑")+"   ·   "+editFile.EncodingLabel+"   ·   "+status;
        CommandManager.InvalidateRequerySuggested();
    }
    void ShowTable(){
        try{
            var parsed=new DelimitedText(Editor.Text,Path.GetExtension(path).Equals(".tsv",StringComparison.OrdinalIgnoreCase)?'\t':',');
            CellGrid.Columns.Clear();
            foreach(System.Data.DataColumn column in parsed.Table.Columns){
                CellGrid.Columns.Add(new DataGridTextColumn{Header="列 "+(column.Ordinal+1),MinWidth=96,MaxWidth=420,
                    Binding=new Binding("["+column.ColumnName+"]"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}});
            }
            table=parsed;gridDirty=false;
            parsed.Table.ColumnChanged+=(_,_)=>{if(table==parsed){gridDirty=true;UpdateEditStatus();}};
            CellGrid.ItemsSource=parsed.Table.DefaultView;CellGrid.Visibility=Visibility.Visible;
            Editor.Visibility=Visibility.Collapsed;TableToggle.Content="文本视图";UpdateEditStatus();CellGrid.Focus();
        }catch(InvalidDataException ex){StatusText.Text=ex.Message+"，可在文本视图编辑。";Editor.Focus();}
    }
    void CommitCells(){
        if(table==null)return;
        CellGrid.CommitEdit(DataGridEditingUnit.Cell,true);CellGrid.CommitEdit(DataGridEditingUnit.Row,true);
    }
    void ApplyGridText(){
        CommitCells();
        if(!gridDirty||table==null)return;
        var value=table.Serialize();
        if(value!=Editor.Text)Editor.Document.Replace(0,Editor.Document.TextLength,value);
        gridDirty=false;
    }
    void ToggleTable(object sender,RoutedEventArgs e){
        if(table==null){ShowTable();return;}
        ApplyGridText();table=null;CellGrid.ItemsSource=null;CellGrid.Columns.Clear();
        CellGrid.Visibility=Visibility.Collapsed;Editor.Visibility=Visibility.Visible;TableToggle.Content="表格视图";
        UpdateEditStatus();Editor.Focus();
    }
    void CanSaveEdits(object sender,CanExecuteRoutedEventArgs e){e.CanExecute=Unsaved;e.Handled=true;}
    void SaveEdits(object sender,ExecutedRoutedEventArgs e)=>SaveDraft();
    internal bool SaveDraft(string? copy=null){
        if(editFile==null)return false;
        ApplyGridText();
        try{
            editFile.Save(Editor.Text,copy);
            if(copy==null){
                Editor.IsModified=false;
                FileMeta.Text=$"{new FileInfo(path).Length:N0} 字节   ·   {Path.GetDirectoryName(path)}";
            }
            UpdateEditStatus();StatusText.Text=(copy==null?"已保存原文件":"副本已保存到 "+copy+(Unsaved?" · 原文件有未保存更改":""))+"   ·   "+editFile.EncodingLabel;
            return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or EncoderFallbackException){
            StatusText.Text="保存失败。"+e.Message;return false;
        }
    }
    void SaveCopy(object sender,RoutedEventArgs e){
        var dialog=new SaveFileDialog{Title="另存副本",FileName=Path.GetFileNameWithoutExtension(path)+" - 副本"+Path.GetExtension(path),
            InitialDirectory=Path.GetDirectoryName(path),Filter="所有文件 (*.*)|*.*",OverwritePrompt=true};
        if(dialog.ShowDialog(this)==true)SaveDraft(dialog.FileName);
    }
    bool ConfirmEdits(){
        if(editFile==null)return true;
        CommitCells();
        if(!Unsaved)return true;
        return MessageBox.Show(this,$"保存对「{Path.GetFileName(path)}」的更改吗？","未保存的编辑",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel) switch{
            MessageBoxResult.Yes=>SaveDraft(),MessageBoxResult.No=>true,_=>false
        };
    }
}
