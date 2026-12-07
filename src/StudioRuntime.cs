using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace AgentDesk;

internal static class StudioRuntime {
    public static string Root=>Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AgentDesk","runs");
    public static string Script=>Path.Combine(AppContext.BaseDirectory,"studio","studio.cjs");
    public static string Node {
        get {
            var paths=new[]{Path.Combine(AppContext.BaseDirectory,"runtime","node.exe"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"nodejs","node.exe")}
                .Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(';',StringSplitOptions.RemoveEmptyEntries).Select(d=>Path.Combine(d.Trim('"'),"node.exe")));
            return paths.FirstOrDefault(File.Exists)??throw new FileNotFoundException("此版本需要 Node.js 22.13 或更高版本。");
        }
    }
    public static Process Start(params string[] args){
        var p=new ProcessStartInfo(Node){WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        p.ArgumentList.Add(Script);foreach(var a in args)p.ArgumentList.Add(a);
        return Process.Start(p)??throw new IOException("无法启动空间服务");
    }
    public static async Task<string> Command(params string[] args){
        using var p=Start(args);p.StandardInput.Close();var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();if(p.ExitCode!=0)throw new IOException((await stderr).Split('\n').FirstOrDefault(x=>x.Contains("Error"))??"空间服务失败");
        return (await stdout).Trim();
    }
}
internal sealed class StudioClient : IDisposable {
    readonly string space;
    readonly object sync = new();
    Task<Connection>? connection;
    bool disposed;

    public StudioClient(string space) => this.space = space;

    Task<Connection> GetConnection() {
        lock (sync) {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (connection == null || connection.IsFaulted ||
                (connection.IsCompletedSuccessfully && connection.Result.Closed))
                connection = Open();
            return connection;
        }
    }

    async Task<Connection> Open() {
        var wire = new Connection(StudioRuntime.Start("mcp", space, "Desktop"));
        try {
            await wire.Call("initialize", new {protocolVersion="2025-11-25", capabilities=new {}, clientInfo=new {name="AgentDesk Desktop",version="0.5.3"}});
            await wire.Send(JsonSerializer.Serialize(new { jsonrpc="2.0", method="notifications/initialized" }));
            lock (sync) ObjectDisposedException.ThrowIf(disposed, this);
            return wire;
        } catch { wire.Dispose(); throw; }
    }

    public async Task Connect() => await GetConnection();

    public async Task<JsonNode> Tool(string name, object args) {
        var wire = await GetConnection();
        // A live editor or a large-file review can legitimately outlast an ordinary desktop request.
        TimeSpan? timeout = name switch {
            "editor_selection" or "asset_review" => TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(5),
            "inbox_read" => TimeSpan.FromSeconds(25),
            _ => null
        };
        var result = await wire.Call("tools/call", new { name, arguments=args }, timeout);
        if (result["isError"]?.GetValue<bool>() == true)
            throw new InvalidDataException(result["content"]![0]!["text"]?.ToString());
        return result["structuredContent"]!;
    }

    public void Dispose() {
        lock (sync) {
            disposed = true;
            if (connection != null)
                _ = connection.ContinueWith(t=>t.Result.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    // One reader owns stdout. A timeout removes only its request; late replies are discarded.
    internal sealed class Connection : IDisposable {
        readonly Process process;
        readonly SemaphoreSlim writer = new(1, 1);
        readonly System.Collections.Concurrent.ConcurrentDictionary<long,TaskCompletionSource<JsonNode>> pending = new();
        long sequence;
        int closed;
        public bool Closed => Volatile.Read(ref closed) != 0;

        public Connection(Process process) {
            this.process = process;
            process.BeginErrorReadLine();
            _ = Task.Run(ReadReplies);
        }

        public async Task Send(string line, CancellationToken cancel=default) {
            await writer.WaitAsync(cancel).ConfigureAwait(false);
            try {
                if (Closed) throw new IOException("空间服务连接已断开");
                await process.StandardInput.WriteLineAsync(line.AsMemory(),cancel).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancel).ConfigureAwait(false);
            } catch (OperationCanceledException e) {
                // A partial JSON line cannot be reused. Terminate this transport only.
                try { process.Kill(); } catch (InvalidOperationException) {}
                Close(e);throw;
            } catch (Exception e) { Close(e); throw; }
            finally { writer.Release(); }
        }

        public async Task<JsonNode> Call(string method, object parameters, TimeSpan? timeout=null) {
            var id = Interlocked.Increment(ref sequence);
            var reply = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = reply;
            using var deadline=new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(12));
            try {
                await Send(JsonSerializer.Serialize(new {jsonrpc="2.0",id,method,@params=parameters}),deadline.Token).ConfigureAwait(false);
                return await reply.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            } catch(OperationCanceledException) when(deadline.IsCancellationRequested) {
                throw new TimeoutException("空间服务请求超时");
            } finally { pending.TryRemove(id, out _); }
        }

        async Task ReadReplies() {
            try {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line) {
                    var obj = JsonNode.Parse(line)!.AsObject();
                    if (obj["id"] == null || !pending.TryRemove(obj["id"]!.GetValue<long>(), out var reply)) continue;
                    if (obj["error"] is JsonNode error) reply.TrySetException(new IOException(error.ToString()));
                    else reply.TrySetResult(obj["result"]!);
                }
                Close(new EndOfStreamException("空间服务已退出"));
            } catch (Exception e) { Close(e); }
        }

        void Close(Exception reason) {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            foreach (var entry in pending)
                if (pending.TryRemove(entry.Key, out var reply)) reply.TrySetException(reason);
            try { process.StandardInput.Close(); } catch {}
            process.Dispose();
        }

        public void Dispose() => Close(new ObjectDisposedException(nameof(Connection)));
    }
}
