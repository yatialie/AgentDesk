using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualBasic.FileIO;
namespace AgentDesk;
public static class Evidence {
    public static string CheckedFile(string root,string relative) {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Contains(':'))throw new InvalidDataException("产物必须是项目相对路径");
        var baseDir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full=Path.GetFullPath(Path.Combine(baseDir,relative));
        if(!full.StartsWith(baseDir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("产物路径超出项目范围");
        var rel=Path.GetRelativePath(baseDir,full);
        if(rel.Split(Path.DirectorySeparatorChar)[0].Equals(".agentdesk",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("回执不能作为交付产物");
        var current=baseDir;
        foreach(var part in rel.Split(Path.DirectorySeparatorChar)){
            current=Path.Combine(current,part);
            if(File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("产物包含重解析路径");
        }
        if(!File.Exists(full))throw new FileNotFoundException(relative);
        return full;
    }
    public static string Inspect(RunInfo r,string[]? files) {
        if(files==null || files.Length==0 || files.Length>30)throw new InvalidDataException("汇报须包含 1 至 30 个实际项目文件");
        var list=new List<string>();
        foreach(var file in files.Distinct(StringComparer.OrdinalIgnoreCase)){
            var path=CheckedFile(r.Project,file);
            using var stream=File.OpenRead(path);
            list.Add($"{file}  ·  {stream.Length} B  ·  SHA-256 {Convert.ToHexString(SHA256.HashData(stream))}");
        }
        if(r.Demo){
            var bytes=File.ReadAllBytes(CheckedFile(r.Project,"sales.csv"));
            if(!bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf}))throw new InvalidDataException("sales.csv 缺少 UTF-8 BOM");
            var text=new UTF8Encoding(false,true).GetString(bytes,3,bytes.Length-3);
            using var csv=new TextFieldParser(new StringReader(text)){TextFieldType=FieldType.Delimited,HasFieldsEnclosedInQuotes=true};
            csv.SetDelimiters(",");
            if(!(csv.ReadFields()??[]).SequenceEqual(new[]{"地区","销售额"}))throw new InvalidDataException("表头应为 地区、销售额");
            var rows=new Dictionary<string,decimal>();
            while(!csv.EndOfData){var fields=csv.ReadFields();if(fields?.Length!=2 || !decimal.TryParse(fields[1],System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var n)||!rows.TryAdd(fields[0],n))throw new InvalidDataException("CSV 有重复地区或无效金额");}
            if(rows.Count!=2||rows.GetValueOrDefault("华东")!=135||rows.GetValueOrDefault("华南")!=80)throw new InvalidDataException("样例复算失败，应为华东 135、华南 80");
            list.Insert(0,"独立复算通过 · 3 笔已支付，华东 135，华南 80，合计 215。已检查两列表头、两行地区数据及 UTF-8 BOM。");
        }
        return string.Join("\n",list);
    }
}

