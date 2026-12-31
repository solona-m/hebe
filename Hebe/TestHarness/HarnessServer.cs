using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hebe.TestHarness;

internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers, byte[] Body);

internal sealed record Response(int Status, string ContentType, byte[] Body)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Response Json(object value, int status = 200) => new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, Options));
    public static Response Error(int status, string code, string message) => Json(new { error = new { code, message } }, status);
}

/// <summary>Ends a request with an error answer.</summary>
internal sealed class Refused(int status, string code, string message) : Exception(message)
{
    public Response Response { get; } = Response.Error(status, code, message);
}

/// <summary>
/// A small HTTP server for the test harness (docs/adr/0006): this computer only, one request per connection, with the session's
/// token. A bad client never stops it.
/// </summary>
internal sealed class HarnessServer(Func<Request, Task<Response>> handle, string token, TimeSpan? readLimit = null) : IDisposable
{
    public const int MaxHead = 16 * 1024, MaxBody = 64 * 1024, MaxConnections = 4;
    private static readonly byte[] HeadEnd = "\r\n\r\n"u8.ToArray();

    private readonly TimeSpan readLimit = readLimit ?? TimeSpan.FromSeconds(5);
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly SemaphoreSlim free = new(MaxConnections, MaxConnections);
    private readonly CancellationTokenSource closing = new();

    public int Port { get; private set; }
    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public void Start()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(Accept);
    }

    private async Task Accept()
    {
        while (!closing.IsCancellationRequested)
        {
            try
            {
                await free.WaitAsync(closing.Token).ConfigureAwait(false);
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(closing.Token).ConfigureAwait(false); }
                catch { free.Release(); throw; }
                _ = Task.Run(async () =>
                {
                    try { using (client) await Serve(client).ConfigureAwait(false); }
                    catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                    finally { free.Release(); }
                });
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { }
        }
    }

    private async Task Serve(TcpClient client)
    {
        var stream = client.GetStream();
        Response response;
        try
        {
            Request? request;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(closing.Token))
            {
                limit.CancelAfter(readLimit);
                request = await Read(stream, limit.Token).ConfigureAwait(false);
            }
            if (request == null) return;
            Check(request, client.Client.RemoteEndPoint as IPEndPoint);
            response = await handle(request).ConfigureAwait(false);
        }
        catch (Refused r) { response = r.Response; }
        catch (Exception e) when (e is not (OperationCanceledException or IOException or SocketException)) { response = Response.Error(500, "failed", e.Message); }

        string head = $"HTTP/1.1 {response.Status} {(HttpStatusCode)response.Status}\r\nContent-Type: {response.ContentType}\r\nContent-Length: {response.Body.Length}\r\n"
                      + "Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), closing.Token).ConfigureAwait(false);
        await stream.WriteAsync(response.Body, closing.Token).ConfigureAwait(false);
        // closing with unread bytes would reset the connection, and the client could lose the answer
        client.Client.Shutdown(SocketShutdown.Send);
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        drain.CancelAfter(500);
        var rest = new byte[8192];
        for (int total = 0; total < 1 << 20;)
        {
            int n = await stream.ReadAsync(rest, drain.Token).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
    }

    /// <summary>In this order, so a browser is refused for being one before its token is looked at.</summary>
    private void Check(Request request, IPEndPoint? remote)
    {
        if (remote == null || !IPAddress.IsLoopback(remote.Address)) throw new Refused(403, "forbidden-remote", "only this computer is served");
        if (request.Headers.ContainsKey("Origin")) throw new Refused(403, "forbidden-origin", "browsers are refused");
        // a page whose name was pointed at 127.0.0.1 still sends its own host
        if (request.Headers.GetValueOrDefault("Host") is not { } host || (host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}"))
            throw new Refused(403, "forbidden-host", $"Host must be 127.0.0.1:{Port}");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Headers.GetValueOrDefault("Authorization") ?? ""), Encoding.UTF8.GetBytes("Bearer " + token)))
            throw new Refused(401, "unauthorized", "missing or wrong token");
    }

    private static Refused Bad(string why) => new(400, "bad-request", why);

    /// <summary>Null when the client sent nothing.</summary>
    private static async Task<Request?> Read(Stream stream, CancellationToken ct)
    {
        var data = new byte[MaxHead + HeadEnd.Length + MaxBody];
        int have = 0, end;
        while ((end = data.AsSpan(0, have).IndexOf(HeadEnd)) < 0)
        {
            if (have > MaxHead) throw new Refused(431, "headers-too-large", "headers over 16 KB");
            int n = await stream.ReadAsync(data.AsMemory(have, MaxHead + HeadEnd.Length - have), ct).ConfigureAwait(false);
            if (n == 0) return have == 0 ? null : throw Bad("ended inside the headers");
            have += n;
        }
        var lines = Encoding.UTF8.GetString(data, 0, end).Split("\r\n");
        if (lines[0].Split(' ') is not [var method, ['/', ..] target, "HTTP/1.1" or "HTTP/1.0"]) throw Bad("bad request line");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
            if (line.IndexOf(':') is not (> 0 and var colon) || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim())) throw Bad("bad or repeated header");
        if (headers.ContainsKey("Transfer-Encoding")) throw Bad("send a Content-Length");
        int length = 0;
        if (headers.TryGetValue("Content-Length", out var text) && !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out length)) throw Bad("bad Content-Length");
        if (length > MaxBody) throw new Refused(413, "body-too-large", "body over 64 KB");
        int start = end + HeadEnd.Length;
        while (have < start + length)
        {
            int n = await stream.ReadAsync(data.AsMemory(have, start + length - have), ct).ConfigureAwait(false);
            if (n == 0) throw Bad("the body ended early");
            have += n;
        }
        var split = target.Split('?', 2);
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in (split.Length > 1 ? split[1] : "").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (!query.TryAdd(kv[0], kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "")) throw Bad("repeated parameter");
        }
        return new Request(method, split[0], query, headers, data[start..(start + length)]);
    }

    public void Dispose()
    {
        closing.Cancel();
        listener.Stop();
    }
}

/// <summary>Runs work on the game thread. Work that hasn't begun within the limit never runs, so a refused request changes nothing later.</summary>
internal sealed class GameThread(TimeSpan? limit = null)
{
    private readonly TimeSpan limit = limit ?? TimeSpan.FromSeconds(5);
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> queue = new();

    public async Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        int claimed = 0;
        queue.Enqueue(() =>
        {
            if (Interlocked.Exchange(ref claimed, 1) != 0) return;
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        });
        await Task.WhenAny(done.Task, Task.Delay(limit)).ConfigureAwait(false);
        if (!done.Task.IsCompleted && Interlocked.Exchange(ref claimed, 1) == 0) throw new Refused(503, "game-busy", "the game thread didn't answer");
        return await done.Task.ConfigureAwait(false);
    }

    /// <summary>Every frame.</summary>
    public void Tick() { while (queue.TryDequeue(out var work)) work(); }
}
