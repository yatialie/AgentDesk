using System.Data;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AgentDesk;

internal static partial class Program {
    static async Task VerifyEditors(FilePreviewWindow window,string folder){
        var doc=Path.Combine(folder,"编辑.md");
        var utf16=new UnicodeEncoding(false,true,true);
        File.WriteAllText(doc,"标题\r\n段落\n末尾",utf16);
        await window.OpenFile(doc);
        window.EditToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(()=>window.Editor.Visibility==Visibility.Visible);
        window.Editor.Document.Insert(2,"二");
        if(!ApplicationCommands.Save.CanExecute(null,window.Editor))throw new Exception("Save command inactive");
        ApplicationCommands.Save.Execute(null,window.Editor);
        var expected=utf16.GetPreamble().Concat(utf16.GetBytes("标题二\r\n段落\n末尾")).ToArray();
        if(!File.ReadAllBytes(doc).SequenceEqual(expected))throw new Exception("Encoding, BOM, or line endings changed: "+window.StatusText.Text);
        window.Editor.Document.Insert(0,"本地草稿");
        File.WriteAllText(doc,"Agent 的新版本",utf16);
        if(window.SaveDraft()||File.ReadAllText(doc)!="Agent 的新版本")throw new Exception("Concurrent edit overwritten");
        var copy=Path.Combine(folder,"副本.md");
        if(!window.SaveDraft(copy)||!File.ReadAllText(copy).StartsWith("本地草稿"))throw new Exception("Draft copy lost");
        // Return to the saved undo marker without displaying a discard dialog.
        window.Editor.Undo();
        if(window.Editor.IsModified)throw new Exception("Undo did not clear dirty state");

        var csv=Path.Combine(folder,"项目.csv");
        var original="编号,备注,金额\r\n001,\"已有\n换行\",1.20\n002,\"保留双引号\",3.00\r\n";
        File.WriteAllText(csv,original,new UTF8Encoding(true));
        await window.OpenFile(csv);await window.BeginEdit();
        if(window.CellGrid.Visibility!=Visibility.Visible)throw new Exception("Missing CSV editing grid");
        var grid=window.CellGrid;grid.ScrollIntoView(grid.Items[1],grid.Columns[2]);grid.UpdateLayout();
        grid.CurrentCell=new DataGridCellInfo(grid.Items[1],grid.Columns[2]);
        if(!grid.BeginEdit() || grid.Columns[2].GetCellContent(grid.Items[1]) is not TextBox cell)throw new Exception("Cell did not enter edit mode");
        cell.Text="金额,\"更新\"";grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);
        if(!window.SaveDraft())throw new Exception(window.StatusText.Text);
        var changed=original.Replace("1.20","\"金额,\"\"更新\"\"\"");
        if(File.ReadAllText(csv)!=changed || File.ReadAllBytes(csv)[0]!=0xEF)throw new Exception("CSV quoting or untouched cells changed");
        window.TableToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(window.Editor.Text!=changed||window.Editor.IsModified)throw new Exception("Grid and source disagree");
        var tsv=new DelimitedText("甲\t乙\r\n短行\n",'\t');
        tsv.Table.Rows[1][1]="新\t列";
        if(tsv.Serialize()!="甲\t乙\r\n短行\t\"新\t列\"\n")throw new Exception("Ragged TSV cell extension");
        Console.WriteLine("Editor: Ctrl+S, UTF-16/BOM, mixed line endings, external conflict, copy, undo, CSV grid and TSV passed.");
    }
}
