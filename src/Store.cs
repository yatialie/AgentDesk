using System.IO;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Diagnostics;

namespace AgentDesk;

public record RunInfo(string Id, string Title, string Goal, string Project, bool Demo, DateTimeOffset Created);
public record Entry(string Who, string Kind, string Text, DateTimeOffset At);
public record Step(string Phase="plan", string Request="", int Exchanges=0, string Reason="");
public record Delivery(string id, string prompt, bool first);
public record Reply(string kind, string text, string? progress=null, string[]? files=null);
public record Dispatch(string plan, string dispatch);
public record Verdict(bool accepted, string reason);

public static class Disk {
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AgentDesk","runs");
    public static readonly JsonSerializerOptions Json = new() { WriteIndented=true, PropertyNameCaseInsensitive=true, Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("记录为空");
    public static void Save<T>(string path, T data) {
        var tmp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data,Json));
        File.Move(tmp,path,true);
    }
    public static string Dir(RunInfo r) => Path.Combine(Root,r.Id);
    public static string Records(RunInfo r) => Path.Combine(Dir(r),"records");
    public static string Inbox(RunInfo r) => Path.Combine(r.Project,".agentdesk",r.Id);
    public static RunInfo Create(string title,string goal,string? project) {
        var id=DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8];
        var dir=Path.Combine(Root,id);
        Directory.CreateDirectory(Path.Combine(dir,"records"));
        var demo=project==null;
        project=demo?Path.Combine(dir,"project"):Path.GetFullPath(project!);
        if(demo) {Directory.CreateDirectory(project);File.Copy(Path.Combine(AppContext.BaseDirectory,"examples","orders.json"),Path.Combine(project,"orders.json"));}
        if(!Directory.Exists(project)) throw new DirectoryNotFoundException(project);
        var r=new RunInfo(id,title,goal,project,demo,DateTimeOffset.Now);
        Directory.CreateDirectory(Inbox(r)); 
        Save(Path.Combine(dir,"AgentDesk.code-workspace"),new {folders=new[]{new {path=project}}});
        Save(Path.Combine(dir,"run.json"),r);
        using var db=new Journal(r);
        db.Commit(new Step(),new Entry("用户","目标",goal,DateTimeOffset.Now));
        return r;
    }
    public static void Open(string path) => Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
}
// Windows 10/11 ship winsqlite3. Each commit saves the step and its messages together.
public sealed class Journal : IDisposable {
    IntPtr db;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Callback(IntPtr ctx,int n,IntPtr vals,IntPtr cols);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)]string file,out IntPtr handle);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_exec(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,Callback? cb,IntPtr data,out IntPtr error);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)] static extern void sqlite3_free(IntPtr p);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr p);
    [DllImport("winsqlite3",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr p,int ms);
    public Journal(RunInfo r) {
        if(sqlite3_open(Path.Combine(Disk.Dir(r),"timeline.sqlite"),out db)!=0) {Dispose();throw new IOException("无法打开任务数据库");}
        sqlite3_busy_timeout(db,5000);
        Exec("CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY, body TEXT NOT NULL); CREATE TABLE IF NOT EXISTS checkpoint(id INTEGER PRIMARY KEY, body TEXT NOT NULL);");
    }
    void Exec(string sql,Callback? cb=null) {
        if(sqlite3_exec(db,sql,cb,IntPtr.Zero,out var e)==0)return;
        var msg=Marshal.PtrToStringUTF8(e);sqlite3_free(e);throw new IOException(msg);
    }
    List<T> Read<T>(string sql) {
        var rows=new List<string>();
        Exec(sql,(_,n,v,c)=>{rows.Add(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(v))??"");return 0;});
        return rows.Select(x=>JsonSerializer.Deserialize<T>(x,Disk.Json)!).ToList();
    }
    public Step State()=>Read<Step>("SELECT body FROM checkpoint WHERE id=1").FirstOrDefault()??new Step();
    public List<Entry> Entries()=>Read<Entry>("SELECT body FROM events ORDER BY id");
    static string Lit<T>(T v)=>"'"+JsonSerializer.Serialize(v,Disk.Json).Replace("'","''")+"'";
    public void Commit(Step? next,params Entry[] entries) => Update(next,entries);
    public bool Update(Step? next,Entry[] entries,int? expectedCount=null,bool onlyOpen=false) {
        Exec("BEGIN IMMEDIATE");
        try {
            if(expectedCount.HasValue && Read<int>("SELECT count(*) FROM events")[0]!=expectedCount || onlyOpen && State().Phase=="done"){
                Exec("ROLLBACK");return false;
            }
            foreach(var entry in entries) Exec("INSERT INTO events(body) VALUES("+Lit(entry)+")");
            if(next!=null) Exec("INSERT OR REPLACE INTO checkpoint(id,body) VALUES(1,"+Lit(next)+")");
            Exec("COMMIT");return true;
        } catch {Exec("ROLLBACK");throw;}
    }
    public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}}
}

