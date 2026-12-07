using System.IO;
using System.Net.Http.Headers;
using Microsoft.Web.WebView2.Core;

namespace AgentDesk;

// Each address represents one file chosen in this window. The project directory is never mapped.
internal sealed class FilePreviewContent(string path, string url) : IDisposable {
    readonly List<WeakReference<Stream>> active = [];
    public string Url { get; } = url;
    public string Mime { get; } = Path.GetExtension(path).ToLowerInvariant() switch {
        ".svg" => "image/svg+xml", ".mp3" => "audio/mpeg", ".wav" => "audio/wav",
        ".ogg" or ".oga" or ".opus" => "audio/ogg", ".flac" => "audio/flac",
        ".aac" => "audio/aac", ".m4a" => "audio/mp4", ".weba" => "audio/webm",
        ".mp4" or ".m4v" => "video/mp4", ".webm" => "video/webm", ".ogv" => "video/ogg",
        ".mov" => "video/quicktime", ".avi" => "video/x-msvideo", ".mkv" => "video/x-matroska",
        _ => "application/octet-stream"
    };
    public object Describe() => new { url = Url, name = Path.GetFileName(path), size = new FileInfo(path).Length, mime = Mime };

    public CoreWebView2WebResourceResponse Read(CoreWebView2Environment env, CoreWebView2WebResourceRequest request) {
        if(request.Method != "GET") return env.CreateWebResourceResponse(null,405,"Method Not Allowed","");
        try {
            var input = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
            try {
                long size = input.Length, start = 0, end = size - 1;
                bool partial = request.Headers.Contains("Range");
                if(partial) {
                    if(!RangeHeaderValue.TryParse(request.Headers.GetHeader("Range"),out var ranges) ||
                        ranges.Unit != "bytes" || ranges.Ranges.Count != 1)
                        return InvalidRange();
                    var range = ranges.Ranges.First();
                    start = range.From ?? Math.Max(0,size - range.To!.Value);
                    end = range.From.HasValue ? Math.Min(end,range.To ?? end) : end;
                    if(start > end) return InvalidRange();
                }
                string headers = $"Content-Type: {Mime}\r\nContent-Length: {end-start+1}\r\nAccept-Ranges: bytes\r\nAccess-Control-Allow-Origin: https://preview.agentdesk.invalid\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: sandbox; default-src 'none'; style-src 'unsafe-inline'";
                if(partial) headers += $"\r\nContent-Range: bytes {start}-{end}/{size}";
                var body = new FileRange(input,start,end-start+1);
                var response = env.CreateWebResourceResponse(body, partial ? 206 : 200, partial ? "Partial Content" : "OK", headers);
                active.RemoveAll(weak => !weak.TryGetTarget(out _));
                active.Add(new(body));
                return response;

                CoreWebView2WebResourceResponse InvalidRange() {
                    input.Dispose();
                    return env.CreateWebResourceResponse(null,416,"Range Not Satisfiable",$"Content-Range: bytes */{size}");
                }
            } catch { input.Dispose(); throw; }
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
            return env.CreateWebResourceResponse(null,404,"File unavailable","");
        }
    }
    public void Dispose() {
        foreach(var weak in active) if(weak.TryGetTarget(out var stream)) stream.Dispose();
        active.Clear();
    }

    sealed class FileRange(FileStream input,long start,long length) : Stream {
        long position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => Seek(value,SeekOrigin.Begin); }
        public override long Seek(long offset,SeekOrigin origin) {
            long target = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position+offset, SeekOrigin.End => length+offset, _ => throw new ArgumentOutOfRangeException(nameof(origin)) };
            if(target < 0) throw new IOException("Invalid seek");
            return position = target;
        }
        public override int Read(byte[] buffer,int offset,int count) {
            if(position >= length) return 0;
            int read = RandomAccess.Read(input.SafeFileHandle,buffer.AsSpan(offset,(int)Math.Min(count,length-position)),start+position);
            position += read;
            return read;
        }
        protected override void Dispose(bool disposing) { if(disposing) input.Dispose(); base.Dispose(disposing); }
        public override void Flush() { }
        public override void Write(byte[] data,int offset,int count) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
