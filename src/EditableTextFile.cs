using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AgentDesk;

internal sealed class EditableTextFile {
    internal const int Limit = 4 * 1024 * 1024;
    static readonly HashSet<string> Extensions = new((".txt .md .markdown .rst .csv .tsv .json .jsonc .jsonl .yaml .yml .toml .xml .xaml .ini .cfg .conf .properties .env .log .srt .vtt .html .htm .css .scss .less .js .mjs .cjs .jsx .ts .tsx .vue .svelte .cs .csproj .sln .props .targets .py .go .rs .java .kt .c .h .cpp .hpp .lua .gd .shader .hlsl .glsl .sql .sh .ps1 .bat .cmd .rb .php .swift .gitignore .gitattributes .editorconfig").Split(' '),StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Names = new(["README","LICENSE","Dockerfile","Makefile","CMakeLists.txt"],StringComparer.OrdinalIgnoreCase);
    static readonly Encoding[] MarkedEncodings = [new UTF32Encoding(false,true,true),new UTF32Encoding(true,true,true),new UTF8Encoding(true,true),new UnicodeEncoding(false,true,true),new UnicodeEncoding(true,true,true)];
    readonly string path;
    readonly Encoding encoding;
    byte[] fingerprint;
    public string Text {get; private set;}
    public string EncodingLabel=>encoding.WebName.ToUpperInvariant()+(encoding.GetPreamble().Length>0?" BOM":"");
    EditableTextFile(string path,Encoding encoding,byte[] bytes,string text){
        this.path=path;this.encoding=encoding;fingerprint=SHA256.HashData(bytes);Text=text;
    }
    public static bool Supported(string path)=>Extensions.Contains(Path.GetExtension(path))||Names.Contains(Path.GetFileName(path))||Path.GetFileName(path).StartsWith(".env.",StringComparison.OrdinalIgnoreCase);
    public static EditableTextFile Load(string file){
        var path=Path.GetFullPath(file);
        if(!Supported(path))throw new InvalidDataException("此格式支持内容预览。");
        if(File.ResolveLinkTarget(path,true) is { } target)path=target.FullName;
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(stream.Length>Limit)throw new InvalidDataException("文本编辑支持最大 4 MiB 的文件。");
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        var encoding=MarkedEncodings.FirstOrDefault(e=>bytes.AsSpan().StartsWith(e.GetPreamble()))??new UTF8Encoding(false,true);
        var text=encoding.GetString(bytes.AsSpan(encoding.GetPreamble().Length));
        if(text.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t' or '\f')))throw new InvalidDataException("文件含有二进制控制字符，已保留预览。");
        return new(path,encoding,bytes,text);
    }
    public void Save(string value,string? copy=null){
        var destination=copy==null?path:Path.GetFullPath(copy);
        if(copy!=null && string.Equals(destination,path,StringComparison.OrdinalIgnoreCase))throw new IOException("请为副本选择其他文件名。");
        int length=encoding.GetByteCount(value)+encoding.GetPreamble().Length;
        if(length>Limit)throw new IOException("文本编辑支持最大 4 MiB 的文件。");
        var output=new byte[length];var mark=encoding.GetPreamble();mark.CopyTo(output,0);encoding.GetBytes(value,output.AsSpan(mark.Length));
        var temporary=Path.Combine(Path.GetDirectoryName(destination)!,".agentdesk-"+Guid.NewGuid().ToString("N")+".tmp");
        var lockName="Local\\AgentDesk-Edit-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(destination.ToUpperInvariant())));
        using var gate=new Mutex(false,lockName);
        try{if(!gate.WaitOne(TimeSpan.FromSeconds(2)))throw new IOException("文件正在保存，请稍后重试。");}catch(AbandonedMutexException){}
        try{
            using(var temp=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){temp.Write(output);temp.Flush(true);}
            if(copy==null){
                using var current=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                if(current.Length>Limit || !SHA256.HashData(current).AsSpan().SequenceEqual(fingerprint))
                    throw new IOException("磁盘文件已被其他程序修改。可以另存副本，或返回预览后重新编辑。");
                File.Replace(temporary,path,null);
                fingerprint=SHA256.HashData(output);Text=value;
            }else if(File.Exists(destination))File.Replace(temporary,destination,null);
            else File.Move(temporary,destination);
        }finally{
            try{File.Delete(temporary);}finally{gate.ReleaseMutex();}
        }
    }
}
