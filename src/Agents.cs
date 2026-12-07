using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AgentDesk;

public static class Agents {
    public static string Codex() {
        string[] candidates=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries)
            .Select(d=>Path.Combine(d.Trim('"'),"codex.exe")).ToArray();
        var executable=candidates.FirstOrDefault(File.Exists);
        if(executable!=null)return executable;
        var ps=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        var query=new ProcessStartInfo(ps){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-Command","(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation"})query.ArgumentList.Add(arg);
        using var lookup=Process.Start(query);
        var install=lookup?.StandardOutput.ReadToEnd().Trim();
        if(!string.IsNullOrEmpty(install)){
            var packaged=Path.Combine(install,"app","resources","codex.exe");
            if(File.Exists(packaged))return packaged;
        }
        throw new FileNotFoundException("未找到 Codex CLI，请安装 Codex 或将 codex.exe 加入 PATH。");
    }
    public static async Task<string> Planner(RunInfo r,string prompt,string stage) {
        var log=Path.Combine(Disk.Records(r),DateTime.Now.ToString("HHmmssfff")+"-"+stage);
        var info=new ProcessStartInfo(Codex()) { WorkingDirectory=r.Project, UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8 };
        foreach(var arg in new[]{"-a","never","exec","--skip-git-repo-check","-s","read-only","--json","-C",r.Project,"-o",log+".txt","-"}) info.ArgumentList.Add(arg);
        using var proc=Process.Start(info)??throw new IOException("Codex 未启动");
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var output=proc.StandardOutput.ReadToEndAsync();
        var error=proc.StandardError.ReadToEndAsync();
        try {
            await proc.StandardInput.WriteAsync(prompt);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(limit.Token);
        } catch(OperationCanceledException) {
            if(!proc.HasExited)proc.Kill(true);
            throw new TimeoutException("Codex 超过 8 分钟未完成。可从本阶段继续。");
        }
        var events=await output;
        await File.WriteAllTextAsync(log+".jsonl",events);
        var diagnostics=await error;
        if(proc.ExitCode!=0 || !File.Exists(log+".txt") || string.IsNullOrWhiteSpace(await File.ReadAllTextAsync(log+".txt"))) {
            var tail=string.Join("\n",diagnostics.Split('\n').Where(x=>x.Length>0).TakeLast(2));
            throw new IOException("Codex 调用失败，退出码 "+proc.ExitCode+"。"+tail[..Math.Min(650,tail.Length)]);
        }
        return (await File.ReadAllTextAsync(log+".txt")).Trim();
    }
    public static T Parse<T>(string value) {
        var start=value.IndexOf('{');var end=value.LastIndexOf('}');
        if(start<0||end<start)throw new InvalidDataException("Agent 回复缺少 JSON 对象");
        return JsonSerializer.Deserialize<T>(value[start..(end+1)],Disk.Json)??throw new InvalidDataException("Agent 回复为空");
    }
}

