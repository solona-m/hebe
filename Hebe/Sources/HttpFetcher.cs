using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Hebe.Core;

namespace Hebe.Sources;

/// <summary>
/// Reads over https from one site's own hosts and nowhere else: also after a redirect, of which it follows three. Bodies
/// are capped at the announced size and hashed as they arrive, so nothing unchecked is ever left on disk.
/// </summary>
public sealed class HttpFetcher : IDisposable
{
    public const int MaxRedirects = 3;

    private readonly IReadOnlyList<string> hosts;
    private readonly HttpClient http;
    private readonly TimeSpan stall;
    private EntityTagHeaderValue? etag;

    /// <param name="hosts">Fixed in the site's code, never from settings or a list.</param>
    public HttpFetcher(IReadOnlyList<string> hosts, HttpMessageHandler? handler = null, TimeSpan? stallLimit = null)
    {
        this.hosts = hosts;
        stall = stallLimit ?? TimeSpan.FromSeconds(30);
        http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(30) })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Hebe", typeof(HttpFetcher).Assembly.GetName().Version?.ToString() ?? "0"));
    }

    public static bool IsSafe(Uri uri, IReadOnlyList<string> hosts) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                                          && hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>The body, or null when it hasn't changed since the last call that succeeded.</summary>
    public async Task<byte[]?> GetIfChanged(Uri address, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        EntityTagHeaderValue? tag = null;
        bool changed = await Fetch(address, etag, async (res, token) =>
        {
            tag = res.Headers.ETag;
            await Copy(res, ms, maxBytes, null, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        if (!changed) return null;
        etag = tag;
        return ms.ToArray();
    }

    /// <summary>A small file, whole. Never touches what is remembered for <see cref="GetIfChanged"/>.</summary>
    public async Task<byte[]> Get(Uri address, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Fetch(address, null, (res, token) => Copy(res, ms, maxBytes, null, token), ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    /// <summary>Forgets the last answer, so the next one comes whole. For when that answer couldn't be read.</summary>
    public void Forget() => etag = null;

    public async Task Download(Uri address, string file, long size, string sha256, IProgress<double>? progress, CancellationToken ct)
    {
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await Fetch(address, null, async (res, token) =>
                {
                    long got = await Copy(res, fs, size, (chunk, total) => { hash.AppendData(chunk.Span); progress?.Report((double)total / size); }, token).ConfigureAwait(false);
                    if (got != size) throw new UpdateException(UpdateProblem.Mismatch, "shorter than announced");
                }, ct).ConfigureAwait(false);
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256) throw new UpdateException(UpdateProblem.Mismatch, "another SHA-256");
        }
        catch
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>False for "not modified".</summary>
    private async Task<bool> Fetch(Uri uri, EntityTagHeaderValue? known, Func<HttpResponseMessage, CancellationToken, Task> read, CancellationToken ct)
    {
        try
        {
            for (int hop = 0; ; hop++)
            {
                if (hop > MaxRedirects || !IsSafe(uri, hosts)) throw new UpdateException(UpdateProblem.UnsafeAddress);
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (known != null) req.Headers.IfNoneMatch.Add(known);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (res.StatusCode == HttpStatusCode.NotModified && known != null) return false;
                if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } to) { uri = new Uri(uri, to); continue; }
                if (res.StatusCode == HttpStatusCode.NotFound) throw new UpdateException(UpdateProblem.NotFound);
                if (res.StatusCode != HttpStatusCode.OK) throw new UpdateException(UpdateProblem.Network, $"HTTP {(int)res.StatusCode}");
                await read(res, ct).ConfigureAwait(false);
                return true;
            }
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException(UpdateProblem.Network, e.Message, e);
        }
        catch (UriFormatException e) { throw new UpdateException(UpdateProblem.UnsafeAddress, inner: e); }
    }

    /// <summary>HttpClient's timeout stops at the headers, so a body that goes quiet is cut off here.</summary>
    private async Task<long> Copy(HttpResponseMessage res, Stream into, long max, Action<ReadOnlyMemory<byte>, long>? each, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > max) throw new UpdateException(UpdateProblem.Mismatch, "larger than announced");
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(stall);
        await using var body = await res.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
        var buffer = new byte[1 << 16];
        long total = 0;
        int n;
        while ((n = await Read().ConfigureAwait(false)) > 0)
        {
            quiet.CancelAfter(stall);
            if ((total += n) > max) throw new UpdateException(UpdateProblem.Mismatch, "larger than announced");
            await into.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            each?.Invoke(buffer.AsMemory(0, n), total);
        }
        return total;

        // a broken connection is the network's, unlike a failed write into the file
        async ValueTask<int> Read()
        {
            try { return await body.ReadAsync(buffer, quiet.Token).ConfigureAwait(false); }
            catch (IOException e) { throw new UpdateException(UpdateProblem.Network, e.Message, e); }
        }
    }

    public void Dispose() => http.Dispose();
}
