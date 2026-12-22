using System.Net.Sockets;
using System.Text;

namespace StjMediaViewer.Core.LocalSend;

/// <summary>LocalSend 服务端用到的极简 HTTP/1.1 请求（只支持 Content-Length 请求体）。</summary>
internal sealed class SimpleHttpRequest
{
    public string Method { get; init; } = "GET";
    public string Path { get; init; } = "/";
    public string RawTarget { get; init; } = "/";
    public Dictionary<string, string> Query { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public long ContentLength { get; init; }
    public byte[] Leftover { get; init; } = Array.Empty<byte>();
    public Stream Stream { get; init; } = Stream.Null;

    public string? QueryValue(string key) => Query.TryGetValue(key, out var v) ? v : null;
    public string? Header(string key) => Headers.TryGetValue(key, out var v) ? v : null;

    public async Task<byte[]> ReadBodyBytesAsync(int maxBytes, CancellationToken ct)
    {
        if (ContentLength < 0 || ContentLength > maxBytes) throw new InvalidDataException("请求体过大");
        var total = (int)ContentLength;
        var body = new byte[total];
        var copied = Math.Min(Leftover.Length, total);
        if (copied > 0) Buffer.BlockCopy(Leftover, 0, body, 0, copied);
        var offset = copied;
        while (offset < total)
        {
            var n = await Stream.ReadAsync(body.AsMemory(offset, total - offset), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException("请求体不完整");
            offset += n;
        }
        return body;
    }

    public async Task<long> WriteBodyToFileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var initial = Math.Min(Leftover.Length, (int)Math.Min(ContentLength, int.MaxValue));
        long written = 0;
        if (initial > 0)
        {
            await fs.WriteAsync(Leftover.AsMemory(0, initial), ct).ConfigureAwait(false);
            written += initial;
        }
        var remaining = ContentLength - written;
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            var want = (int)Math.Min(buffer.Length, remaining);
            var n = await Stream.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
            if (n <= 0) throw new EndOfStreamException("上传不完整");
            await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            written += n;
            remaining -= n;
        }
        await fs.FlushAsync(ct).ConfigureAwait(false);
        return written;
    }
}

internal static class SimpleHttp
{
    private const int MaxHeaderBytes = 65536;

    public static async Task<SimpleHttpRequest?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var header = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            if (header.Length > MaxHeaderBytes) return null;
            var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (n <= 0) return null;
            header.Write(buffer, 0, n);
            headerEnd = FindHeaderEnd(header.GetBuffer(), (int)header.Length);
        }

        var all = header.ToArray();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2) return null;

        var method = requestLine[0].ToUpperInvariant();
        var rawTarget = requestLine[1];
        var path = rawTarget;
        var queryText = "";
        var q = rawTarget.IndexOf('?');
        if (q >= 0)
        {
            path = rawTarget[..q];
            queryText = rawTarget[(q + 1)..];
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            var key = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            headers[key] = value;
        }

        long contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var cl) && long.TryParse(cl, out var parsed) && parsed > 0)
            contentLength = parsed;

        if (headers.TryGetValue("Expect", out var expect) &&
            expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            var cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            await stream.WriteAsync(cont, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        var bodyStart = headerEnd + 4;
        var leftoverLen = Math.Max(0, all.Length - bodyStart);
        var leftover = new byte[leftoverLen];
        if (leftoverLen > 0) Buffer.BlockCopy(all, bodyStart, leftover, 0, leftoverLen);

        var req = new SimpleHttpRequest
        {
            Method = method,
            Path = path,
            RawTarget = rawTarget,
            ContentLength = contentLength,
            Leftover = leftover,
            Stream = stream,
        };
        foreach (var kv in headers) req.Headers[kv.Key] = kv.Value;
        ParseQuery(queryText, req.Query);
        return req;
    }

    private static void ParseQuery(string queryText, Dictionary<string, string> target)
    {
        if (string.IsNullOrEmpty(queryText)) return;
        foreach (var pair in queryText.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var value = eq >= 0 ? pair[(eq + 1)..] : "";
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                value = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch { /* 保留原样 */ }
            if (key.Length > 0) target[key] = value;
        }
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    public static Task WriteJsonAsync(Stream stream, int status, object payload, CancellationToken ct = default)
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, LocalSendJson.Options);
        return WriteAsync(stream, status, "application/json", bytes, null, ct);
    }

    public static async Task WriteAsync(
        Stream stream, int status, string? contentType, byte[] body, string? extraHeaders, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
        if (!string.IsNullOrEmpty(contentType))
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        sb.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
        sb.Append("\r\n");
        var head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (body.Length > 0) await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task WriteEmptyAsync(Stream stream, int status, string? extraHeaders = null, CancellationToken ct = default)
        => await WriteAsync(stream, status, null, Array.Empty<byte>(), extraHeaders, ct).ConfigureAwait(false);

    public static async Task WriteTextAsync(Stream stream, int status, string contentType, string text, CancellationToken ct = default)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await WriteAsync(stream, status, contentType, bytes, null, ct).ConfigureAwait(false);
    }

    public static async Task WriteFileAsync(
        Stream stream, int status, string contentType, string filePath, string? contentDisposition, CancellationToken ct)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            await WriteEmptyAsync(stream, 404, null, ct).ConfigureAwait(false);
            return;
        }

        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
        sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(info.Length).Append("\r\n");
        if (!string.IsNullOrEmpty(contentDisposition))
            sb.Append("Content-Disposition: ").Append(contentDisposition).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        var head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        await fs.CopyToAsync(stream, 81920, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static string BuildContentDisposition(string fileName)
    {
        var ascii = new string(fileName.Select(ch => ch is >= ' ' and < (char)127 && ch != '"' && ch != '\\' ? ch : '_').ToArray());
        var encoded = Uri.EscapeDataString(fileName);
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        413 => "Payload Too Large",
        422 => "Unprocessable Entity",
        429 => "Too Many Requests",
        500 => "Internal Server Error",
        _ => "OK",
    };
}
