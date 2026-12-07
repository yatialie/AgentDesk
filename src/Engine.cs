using System.Diagnostics;
using System.IO;

namespace AgentDesk;

public sealed class Engine(RunInfo run) {
    public const string DemoGoal="根据 orders.json 按地区汇总销售额，生成可以用 Excel 打开的 sales.csv。";
    readonly string records=Disk.Records(run);
    static Entry Event(string who,string kind,string text)=>new(who,kind,text,DateTimeOffset.Now);
    public static string Label(string p)=> p switch {
        "plan"=>"制定计划","dispatch"=>"准备派单","wait"=>"等待 TRAE","answer"=>"答复提问",
        "next"=>"继续执行","review"=>"验收中","done"=>"已验收",_=>"处理中"};
    public static void StartWorker(RunInfo r) {
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        info.ArgumentList.Add("--worker");info.ArgumentList.Add(r.Id);
        Process.Start(info)?.Dispose();
    }
    public static bool IsWorking(RunInfo r) {
        try {using var f=new FileStream(Path.Combine(Disk.Dir(r),"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);return false;}
        catch(IOException){return true;}
    }
    public async Task Run() {
        FileStream own;
        try {own=new FileStream(Path.Combine(Disk.Dir(run),"worker.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){return;}
        using var guard=own;
        using var db=new Journal(run);
        var next=db.State();
        if(next.Phase=="done")return;
        var pause=Path.Combine(records,"pause");
        FileStream? active=null;
        try {
            // One dedicated TRAE host serves one project at a time.
            while(active==null && !File.Exists(pause)){
                try{active=new FileStream(Path.Combine(Disk.Root,"active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException){await Task.Delay(850);}
            }
            using var slot=active;
            if(next.Reason!=""){next=next with {Reason=""};db.Commit(next);}

            while(!File.Exists(pause) && next.Phase!="done"){
                var snapshot=db.Entries();
                var history=string.Join("\n",snapshot.Where(x=>x.Who!="系统"||x.Kind=="文件校验").Select(x=>$"{x.Who} / {x.Kind}：{x.Text}"));
                switch(next.Phase){
                    case "plan": {
                        var extra=run.Demo?"样例订单含不同状态，执行方先查看数据并询问未定义的统计口径；确认口径后，先汇报逐地区小计，再写入 UTF-8 BOM 的 sales.csv。验收表头为地区、销售额。":"允许执行方就真实歧义向你提问。";
                        var answer=await Agents.Planner(run,"你是只读计划 Agent，面向本机 TRAE 执行 Agent。任务上下文：\n"+history+"\n"+extra+" 请形成可执行的计划和可验收的派单，不要改文件。只返回中文 JSON，plan 和 dispatch 两个非空字符串。","plan");
                        var plan=Agents.Parse<Dispatch>(answer);
                        if(string.IsNullOrWhiteSpace(plan.plan)||string.IsNullOrWhiteSpace(plan.dispatch))throw new InvalidDataException("计划缺少派单或步骤");
                        next=next with {Phase="dispatch"};
                        db.Commit(next,Event("Codex","计划",plan.plan),Event("Codex","派单",plan.dispatch));
                        break;
                    }
                    case "dispatch": case "next": {
                        var id=Guid.NewGuid().ToString("N");
                        var first=next.Exchanges==0;
                        var path=$".agentdesk/{run.Id}/{id}.json";
                        Directory.CreateDirectory(Disk.Inbox(run));
                        var instructions="你是本工程的执行 Agent TRAE，直接使用项目工具工作。仅处理用户目标。下面的工作记录是本项目上下文。\n"+history+
                            "\n本轮请用编辑工具将 UTF-8 JSON 回执实际写到 "+path+
                            "。kind 可为 question（向 Codex 提问并等待下一轮）、progress（阶段汇报，下一轮继续）或 report（最终汇报）。text 为非空中文消息，progress 可写已经执行的检查。report 必须提供 files 字段（实际交付文件的项目相对路径数组）。无需在聊天里粘贴文件，写入回执后结束本轮。";
                        if(run.Demo&&first)instructions+=" 本轮先读取 orders.json，向计划方询问退款及待支付口径，写入 question 回执后等待答复。";
                        if(run.Demo && !first && snapshot.LastOrDefault(x=>x.Who=="Codex"||x.Who=="TRAE")?.Kind=="答复")
                            instructions+=" 这里有一个单独的进度检查点：本轮按答复计算各地区小计、计入和排除的笔数，写入 kind=progress 的回执。下一轮继续生成最终 CSV。";
                        var delivery=new Delivery(id,instructions,first);
                        Disk.Save(Path.Combine(records,id+".request.json"),delivery);
                        next=next with {Phase="wait",Request=id,Exchanges=next.Exchanges+1};
                        db.Commit(next);
                        break;
                    }
                    case "wait": {
                        var replyFile=Path.Combine(Disk.Inbox(run),next.Request+".json");
                        var pending=Path.Combine(records,"pending.json");
                        if(!File.Exists(replyFile)) {
                            var delivery=Disk.Read<Delivery>(Path.Combine(records,next.Request+".request.json"));
                            Disk.Save(pending,delivery);
                            await StudioRuntime.Command("legacy-route",run.Id,next.Request);
                            var timer=Stopwatch.StartNew();
                            while(!File.Exists(replyFile)){
                                var sharedReply=Path.Combine(Disk.Root,"..","trae-workbench","desk","receipts",run.Id,next.Request+".json");
                                if(File.Exists(sharedReply)){
                                    try{var response=Disk.Read<Reply>(sharedReply);Disk.Save(replyFile,response);break;}catch(System.Text.Json.JsonException){}
                                }
                                if(File.Exists(pause))return;
                                var error=Path.Combine(records,next.Request+".error");
                                if(File.Exists(error))throw new IOException("TRAE 桌面命令失败："+await File.ReadAllTextAsync(error));
                                if(timer.Elapsed>TimeSpan.FromMinutes(8))throw new TimeoutException("等待 TRAE 回执超时。请查看共享 TRAE 窗口中的登录、信任或工具提示，再点继续。");
                                await Task.Delay(750);
                            }
                        }
                        Reply? reply=null;
                        for(int i=0;i<12 && reply==null;i++){
                            try {reply=Disk.Read<Reply>(replyFile);}
                            catch(Exception ex) when(i<11 && (ex is IOException || ex is System.Text.Json.JsonException)){await Task.Delay(350);}
                        }
                        if(string.IsNullOrWhiteSpace(reply?.text)||reply.kind is not ("question" or "progress" or "report"))throw new InvalidDataException("TRAE 回执缺少 text 或有效 kind，可在任务目录修正后继续。");
                        var archive=Path.Combine(records,next.Request+".reply.json");
                        File.Copy(replyFile,archive,true);
                        var events=new List<Entry>();
                        if(!string.IsNullOrWhiteSpace(reply.progress))events.Add(Event("TRAE","进展",reply.progress));
                        events.Add(Event("TRAE",reply.kind switch{"question"=>"提问","report"=>"交付",_=>"进展"},reply.text));
                        string phase=reply.kind switch{"question"=>"answer","report"=>"review",_=>"next"};
                        if(reply.kind=="report"){
                            try {
                                var evidence=Evidence.Inspect(run,reply.files);
                                events.Add(Event("系统","文件校验",evidence));
                            }
                            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException){
                                events.Add(Event("系统","文件校验","未通过，请执行方修正："+ex.Message));phase="next";
                            }
                        }
                        next=next with{Phase=phase};db.Commit(next,events.ToArray());
                        if(next.Exchanges%12==0 && phase!="review"){File.WriteAllText(pause,"round-limit");db.Commit(null,Event("系统","暂停","已完成 12 轮交互，点击继续可再运行一组。"));}
                        break;
                    }
                    case "answer": {
                        var context=run.Demo?"本样例业务口径：仅计已支付，已退款、待支付排除。":"根据任务目标和项目证据作答。涉及用户尚未授权的范围，应保持原任务范围。";
                        var answer=await Agents.Planner(run,"你是项目计划 Agent。"+context+"\n"+history+"\n直接向 TRAE 回答最后的提问，给出可以继续工作的明确指令。用中文，最多 250 字。","answer");
                        next=next with{Phase="next"};db.Commit(next,Event("Codex","答复",answer));break;
                    }
                    case "review": {
                        var check=await Agents.Planner(run,"你负责独立验收，可只读查看当前项目中的交付文件。对照目标、验收条件、文件校验及用户最新补充。只有实际满足要求才通过。只返回 JSON：accepted 布尔值，reason 中文验收结论或具体返工要求。\n"+history,"review");
                        var verdict=Agents.Parse<Verdict>(check);
                        if(string.IsNullOrWhiteSpace(verdict.reason))throw new InvalidDataException("验收意见为空");
                        var result=next with{Phase=verdict.accepted?"done":"next"};
                        if(db.Update(result,[Event("Codex",verdict.accepted?"验收通过":"退回修改",verdict.reason)],expectedCount:snapshot.Count))next=result;
                        break;
                    }
                    default:throw new InvalidDataException("未知的任务阶段："+next.Phase);
                }
            }
        }catch(Exception ex){
            db.Commit(next with{Reason=ex.Message},Event("系统","待处理",ex.Message));
        }
    }
}

