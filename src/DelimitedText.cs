using System.Data;
using System.IO;
using System.Text;

namespace AgentDesk;

internal sealed class DelimitedText {
    record Cell(int Start,int Length,string Value);
    record Row(List<Cell> Cells,string Ending);
    readonly List<Row> rows=[];
    readonly string source;
    readonly char delimiter;
    public DataTable Table {get;}=new();

    public DelimitedText(string text,char delimiter){
        source=text;this.delimiter=delimiter;
        int i=0,width=0,total=0;
        do{
            var cells=new List<Cell>();
            while(true){
                int start=i;string value;
                if(i<text.Length&&text[i]=='"'){
                    i++;
                    var buffer=new StringBuilder();
                    while(true){
                        int quote=text.IndexOf('"',i);
                        if(quote<0)throw new InvalidDataException("单元格的引号未闭合");
                        buffer.Append(text,i,quote-i);i=quote+1;
                        if(i>=text.Length||text[i]!='"')break;
                        buffer.Append('"');i++;
                    }
                    value=buffer.ToString();
                }else{
                    while(i<text.Length && text[i]!=delimiter && text[i] is not ('\r' or '\n'))i++;
                    value=text[start..i];
                }
                cells.Add(new(start,i-start,value));
                if(cells.Count>128||++total>50000)throw new InvalidDataException("表格视图支持最多 128 列、5 万个单元格");
                if(i==text.Length||text[i] is '\r' or '\n')break;
                if(text[i++]!=delimiter)throw new InvalidDataException("引号后的分隔符无效");
            }
            int end=i;
            if(i<text.Length && text[i++]=='\r' && i<text.Length && text[i]=='\n')i++;
            rows.Add(new(cells,text[end..i]));
            width=Math.Max(width,cells.Count);
            if((long)width*rows.Count>50000)throw new InvalidDataException("表格视图支持最多 5 万个单元格");
        }while(i<text.Length);
        for(int col=0;col<width;col++)Table.Columns.Add("C"+(col+1),typeof(string));
        foreach(var row in rows)Table.Rows.Add(row.Cells.Select(c=>c.Value).Cast<object>().ToArray());
    }

    public string Serialize(){
        var output=new StringBuilder(source.Length);
        for(int index=0;index<rows.Count;index++){
            var row=rows[index];var data=Table.Rows[index];
            int width=Table.Columns.Count;
            while(width>row.Cells.Count && string.IsNullOrEmpty(data[width-1].ToString()))width--;
            for(int col=0;col<width;col++){
                if(col>0)output.Append(delimiter);
                var cell=col<row.Cells.Count?row.Cells[col]:null;
                string value=data[col].ToString()??"";
                if(cell!=null&&value==cell.Value)output.Append(source,cell.Start,cell.Length);
                else if(value.IndexOfAny([delimiter,'"','\r','\n'])>=0 || cell is {Length:>0}&&source[cell.Start]=='"')
                    output.Append('"').Append(value.Replace("\"","\"\"")).Append('"');
                else output.Append(value);
            }
            output.Append(row.Ending);
        }
        return output.ToString();
    }
}
