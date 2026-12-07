using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Row = System.Collections.Generic.Dictionary<string,string?>;

namespace AgentDesk;

internal sealed class StudioScheduler {
    readonly string space,dir,records;
    readonly bool gameTools;
    readonly StudioSql db;
    readonly SemaphoreSlim wake=new(0,1);
    readonly HashSet<string> mine=new();
    int rounds;
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static string Iso => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    bool Paused => File.Exists(Path.Combine(dir,"pause"));
    StudioScheduler(string space,string dir,StudioSql db,bool gameTools){
        this.space=space;this.dir=dir;this.db=db;this.gameTools=gameTools;records=Path.Combine(dir,"records");
    }
    internal static async Task Run(string space,bool linger){
        if(!Regex.IsMatch(space,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z"))throw new ArgumentException("无效空间");
        var dir=Path.Combine(StudioRuntime.Root,space);
        var meta=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"run.json")))!;
        var mode=meta["Mode"]?.ToString()??(meta["Studio"]?.GetValue<bool>()==true?"studio":null);
        if(mode is not ("desk" or "studio")||meta["Id"]?.ToString()!=space)throw new InvalidDataException("无效空间");
        // The same named pipe excludes an already-running 0.2 Node scheduler during upgrade.
        NamedPipeServerStream pipe;
        try{pipe=new("agentdesk-driver-"+space,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return;}
        using var store=new StudioSql(Path.Combine(dir,"studio.sqlite"));
        using var cancel=new CancellationTokenSource();
        var host=new StudioScheduler(space,dir,store,mode=="studio");
        var listen=host.Listen(pipe,cancel.Token);
        try{
            if(int.Parse(store.Query("PRAGMA user_version")[0]["user_version"]!,CultureInfo.InvariantCulture)<4)await StudioRuntime.Command("ensure",space);
            await host.Loop(linger);
        }finally{
            cancel.Cancel();pipe.Dispose();await listen;
        }
        // A sender may have connected just before disposal. Recheck after releasing ownership.
        if(!host.Paused && host.HasQueued()){
            using var next=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"AgentDesk.exe")){
                UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--studio-scheduler",space,"once"}});
        }
    }
    async Task Listen(NamedPipeServerStream pipe,CancellationToken token){
        try{
            while(!token.IsCancellationRequested){
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                pipe.Disconnect();
                try{wake.Release();}catch(SemaphoreFullException){}
            }
        }catch(Exception e) when(token.IsCancellationRequested && e is OperationCanceledException or IOException or ObjectDisposedException){}
    }
    bool HasQueued()=>db.Query(gameTools?"SELECT 1 FROM jobs WHERE status='queued' UNION ALL SELECT 1 FROM wake WHERE state='queued' LIMIT 1":"SELECT 1 FROM wake WHERE state='queued' LIMIT 1").Count>0;
    void Signal(){
        try{File.WriteAllText(Path.Combine(dir,"space.signal"),Guid.NewGuid().ToString("N"));}catch(IOException){}
    }
    void Log(string message)=>File.AppendAllText(Path.Combine(records,"scheduler.log"),Iso+" "+message+Environment.NewLine);
    void Event(string actor,string kind,string title,string body,string target="",string? turn=null)=>
        db.Query("INSERT INTO events(at,actor,kind,title,body,target,turn_id) VALUES(?,?,?,?,?,?,?)",Iso,actor,kind,title,body,target,turn);
    void Notify(string agent,string detail){
        if(agent is "Codex" or "TRAE")db.Query("INSERT INTO wake(agent,detail,state) VALUES(?,?,'queued')",agent,detail);
    }
    async Task Loop(bool linger){
        var lastBusy=Stopwatch.StartNew();
        while(true){
            if(gameTools)ReconcileLegacy();
            foreach(var row in db.Query("SELECT * FROM attempts ORDER BY started"))Reconcile(row);
            if(!Paused)Dispatch();
            bool active=db.Query(gameTools?"SELECT 1 FROM attempts UNION ALL SELECT 1 FROM jobs WHERE status='running' LIMIT 1":"SELECT 1 FROM attempts LIMIT 1").Count!=0;
            if(active)lastBusy.Restart();
            else if(Paused||lastBusy.ElapsedMilliseconds>(linger?90000:1200))return;
            // The pipe wakes immediately on submissions and receipts. The timeout detects silent worker death.
            await wake.WaitAsync(TimeSpan.FromSeconds(active?1:linger?5:0.65)).ConfigureAwait(false);
        }
    }
    void Dispatch(){
        while(gameTools&&!Paused){
            var job=db.Query(@"SELECT j.id,j.created,j.kind,j.asset FROM jobs j WHERE j.status='queued' AND NOT EXISTS
                (SELECT 1 FROM jobs r WHERE r.status='running' AND
                 (r.asset=j.asset OR substr(r.kind,1,instr(r.kind,'_'))=substr(j.kind,1,instr(j.kind,'_'))))
                ORDER BY j.rowid LIMIT 1").FirstOrDefault();
            if(job==null)break;
            var id=Guid.NewGuid().ToString("N");var started=Now;
            var created=DateTimeOffset.Parse(job["created"]!,CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
            db.Transaction(()=>{
                db.Query("UPDATE jobs SET status='running',pid=? WHERE id=? AND status='queued'",Environment.ProcessId,job["id"]);
                db.Query("INSERT OR REPLACE INTO job_times(id,started,queue_ms) VALUES(?,?,?)",job["id"],started,Math.Max(0,started-created));
                AddAttempt(id,"job",job["id"]!,"{}",started);return true;
            });
            Launch(id);Signal();
        }
        if(Paused)return;
        var actors=db.Query(@"SELECT DISTINCT agent FROM wake w WHERE state='queued'
           AND NOT EXISTS(SELECT 1 FROM attempts p WHERE p.id=w.origin_turn)
           AND NOT EXISTS(SELECT 1 FROM attempts a WHERE a.kind='turn' AND a.subject=w.agent) ORDER BY agent");
        foreach(var actor in actors){
            if(rounds>=36){
                File.WriteAllText(Path.Combine(dir,"pause"),"round limit");
                Event(gameTools?"Studio":"Desk","pause","已暂停","已调度 36 轮，可恢复调度。");Signal();break;
            }
            var name=actor["agent"]!;var id=Guid.NewGuid().ToString("N");
            var claimed=db.Transaction(()=>{
                var rows=db.Query("SELECT w.id,w.detail FROM wake w WHERE w.state='queued' AND w.agent=? AND NOT EXISTS(SELECT 1 FROM attempts p WHERE p.id=w.origin_turn) ORDER BY w.id LIMIT 16",name);
                if(rows.Count==0)return false;
                foreach(var row in rows)db.Query("UPDATE wake SET state='running' WHERE id=?",row["id"]);
                AddAttempt(id,"turn",name,JsonSerializer.Serialize(rows),Now);return true;
            });
            if(claimed){rounds++;Launch(id);Signal();}
        }
    }
    void AddAttempt(string id,string kind,string subject,string payload,long started)=>
        db.Query("INSERT INTO attempts(id,kind,subject,payload,started) VALUES(?,?,?,?,?)",id,kind,subject,payload,started);

    void Launch(string id){
        mine.Add(id);
        try{
            var start=new ProcessStartInfo(StudioRuntime.Node){
                WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false)};
            foreach(var arg in new[]{StudioRuntime.Script,"adapter",space,id})start.ArgumentList.Add(arg);
            using var process=Process.Start(start)??throw new IOException("无法启动适配器");
            // No side effects before this PID + creation time are durable and the grant is received.
            db.Query("UPDATE attempts SET worker_pid=?,worker_start=? WHERE id=?",process.Id,process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),id);
            process.StandardInput.WriteLine(id);process.StandardInput.Close();
        }catch(Exception e){Log("启动握手失败 "+id+" "+e.Message);}
    }
    static bool Alive(string? pid,string? ticks=null){
        if(!int.TryParse(pid,out var num)||num<=0)return false;
        try{using var p=Process.GetProcessById(num);
            return !p.HasExited&&(ticks==null||p.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)==ticks);}
        catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return true;}
    }
    bool BatchEditorStillRunning(string id){
        var path=Path.Combine(records,id+".process.json");
        if(!File.Exists(path))return false;
        try{
            var child=JsonNode.Parse(File.ReadAllText(path))!;
            using var proc=Process.GetProcessById(child["pid"]!.GetValue<int>());
            var launched=new DateTimeOffset(proc.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds();
            return !proc.HasExited && Math.Abs(launched-child["started"]!.GetValue<long>())<3000 &&
                string.Equals(proc.MainModule?.FileName,child["executable"]?.ToString(),StringComparison.OrdinalIgnoreCase);
        }catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return true;}
    }
    void ReconcileLegacy(){
        // Old versions recorded only the driver PID. Never submit the editor operation again.
        foreach(var j in db.Query("SELECT id,pid FROM jobs WHERE status='running' AND NOT EXISTS(SELECT 1 FROM attempts WHERE kind='job' AND subject=jobs.id)")){
            if(Alive(j["pid"]))continue;
            var id=Guid.NewGuid().ToString("N");
            db.Transaction(()=>{
                AddAttempt(id,"job",j["id"]!,"{\"reconciling\":true}",Now);
                db.Query("UPDATE attempts SET recovery_started=? WHERE id=?",Now,id);
                db.Query("INSERT OR IGNORE INTO job_times(id) VALUES(?)",j["id"]);return true;
            });
            Launch(id);
        }
        var legacy=db.Query("SELECT DISTINCT agent FROM wake WHERE state='running' AND NOT EXISTS(SELECT 1 FROM attempts a WHERE a.kind='turn' AND a.subject=wake.agent)");
        foreach(var row in legacy)db.Transaction(()=>{
            db.Query("UPDATE wake SET state='failed' WHERE state='running' AND agent=?",row["agent"]);
            Event("Studio","error","旧回合待核对","未找到可恢复的回合回执",row["agent"]!);return true;
        });
        if(legacy.Count>0)Signal();
    }
    void Reconcile(Row attempt){
        var id=attempt["id"]!;var subject=attempt["subject"]!;
        bool job=attempt["kind"]=="job";
        if(!mine.Contains(id)&&attempt["recovery_started"]==null){
            var now=Now;db.Query("UPDATE attempts SET recovery_started=? WHERE id=?",now,id);
            attempt["recovery_started"]=now.ToString(CultureInfo.InvariantCulture);
        }
        var filename=Path.Combine(records,"attempt-"+id+".json");
        JsonObject? receipt=null;
        if(File.Exists(filename)){
            try{
                receipt=JsonNode.Parse(File.ReadAllText(filename))!.AsObject();
                if(receipt["id"]?.ToString()!=id||receipt["ok"]==null)throw new InvalidDataException("作业回执不匹配");
            }catch(Exception e) when(e is IOException or JsonException or InvalidDataException){
                if(Alive(attempt["worker_pid"],attempt["worker_start"]))return;
                receipt=new JsonObject{["ok"]=false,["error"]="待核对："+e.Message};
            }
        }else if(Alive(attempt["worker_pid"],attempt["worker_start"]) || (job && BatchEditorStillRunning(subject)))return;
        else if(attempt["worker_pid"]==null && !mine.Contains(id)){
            // The adapter cannot execute before its identity has been persisted and the grant sent.
            Launch(id);return;
        }
        else if(job && JsonNode.Parse(attempt["payload"]!)?["reconciling"]==null && File.Exists(Path.Combine(records,subject+".out.json"))){
            db.Query("UPDATE attempts SET payload=?,recovery_started=coalesce(recovery_started,?),worker_pid=NULL,worker_start=NULL WHERE id=?","{\"reconciling\":true}",Now,id);
            Launch(id);return;
        }else receipt=new JsonObject{["ok"]=false,["error"]="待核对：执行进程已退出且没有完整回执；请核对原始记录和产物。"};
        if(attempt["recovery_started"]==null && !File.Exists(filename))attempt["recovery_started"]=Now.ToString(CultureInfo.InvariantCulture);
        db.Transaction(()=>{
            if(job)FinishJob(attempt,receipt);
            else{
                bool ok=receipt["ok"]!.GetValue<bool>();
                var delivery=db.Query("SELECT payload,seen_seq,refresh_needed FROM attempts WHERE id=?",id).Single();
                foreach(var msg in JsonNode.Parse(delivery["payload"]!)!.AsArray())
                    db.Query("UPDATE wake SET state=? WHERE id=?",ok?"done":"failed",msg!["id"]!.ToString());
                if(ok && long.TryParse(delivery["seen_seq"],out var seen)){
                    db.Query("INSERT INTO inbox_checkpoints(agent,seq) VALUES(?,?) ON CONFLICT(agent) DO UPDATE SET seq=max(seq,excluded.seq)",subject,seen);
                    if((delivery["refresh_needed"]=="1" || receipt["data"]?["refreshRequired"]?.GetValue<bool>()==true)
                        && db.Query("SELECT 1 FROM wake WHERE agent=? AND state='queued' LIMIT 1",subject).Count==0)
                        Notify(subject,"请读取刚到的答复并继续处理。");
                }
                Event(subject,ok?"report":"error",ok?"工作汇报":"回合待处理",ok?receipt["data"]!["summary"]!.ToString():receipt["error"]!.ToString(),turn:id);
            }
            db.Query("DELETE FROM attempts WHERE id=?",id);return true;
        });
        mine.Remove(id);Signal();
    }
    void FinishJob(Row attempt,JsonObject receipt){
        var id=attempt["subject"]!;
        var job=db.Query("SELECT * FROM jobs WHERE id=?",id).Single();
        var kind=job["kind"]!;var asset=job["asset"]!;var agent=job["agent"]!;
        var now=Now;var end=receipt["finished"]?.GetValue<long>();
        var recovering=long.TryParse(attempt["recovery_started"],out var recoveryStart);
        var recoveredRaw=JsonNode.Parse(attempt["payload"]!)?["reconciling"]?.GetValue<bool>()==true;
        // If only the old raw receipt survived, the editor finish time is unknown.
        db.Query(@"UPDATE job_times SET finished=?,execution_ms=CASE WHEN started IS NULL OR ? IS NULL THEN NULL ELSE max(0,?-started) END,
                 recovery_ms=? WHERE id=?",end??now,recoveredRaw?null:end,end,recovering?Math.Max(0,now-recoveryStart):null,id);
        if(receipt["ok"]!.GetValue<bool>()){
            var data=receipt["data"]!.AsObject();var produced=kind is "blender_build" or "blender_export_scene";
            var prior=db.Query("SELECT data FROM assets WHERE id=?",asset).FirstOrDefault();
            var evidence=produced||prior==null?new JsonObject():JsonNode.Parse(prior["data"]!)!.AsObject();
            if(kind=="unreal_import")evidence.Remove("unreal_inspect");
            if(kind is "unreal_import" or "unreal_inspect")evidence.Remove("unreal_review");
            if(kind=="unity_import"){evidence.Remove("unity_inspect");evidence.Remove("review");}
            var entry=data.DeepClone().AsObject();entry["job"]=id;entry["operation"]=kind;
            evidence[produced?"blender_build":kind]=entry;
            db.Query("INSERT OR REPLACE INTO assets(id,data) VALUES(?,?)",asset,evidence.ToJsonString());
            db.Query("UPDATE jobs SET status='done',pid=0,result=? WHERE id=?",data.ToJsonString(),id);
            Event(kind.StartsWith("unreal")?"Unreal Engine":kind.StartsWith("unity")?"Unity":"Blender","editor",kind+" 完成",data.ToJsonString(),agent);
            Notify(agent,"作业完成 "+id+" "+kind+"，请查看结果并推进任务。");
        }else{
            var error=receipt["error"]?.ToString()??"待核对：缺少回执";
            db.Query("UPDATE jobs SET status='failed',pid=0,error=? WHERE id=?",error,id);
            Event("Studio","error",kind+" 失败",error,agent);Notify(agent,"作业失败 "+id+" "+error);
        }
    }
}
