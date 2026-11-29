using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ValheimJS.Core;

/// <summary>Native HTTP transport shared by consumers. Policy is checked for every operation.</summary>
public sealed class WebClient : IDisposable
{
    public sealed class RequestOptions
    {
        public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? Body { get; set; }
        public int TimeoutMs { get; set; } = 30000;
        public long? MaxStreamedBytes { get; set; }
    }

    public sealed class Response
    {
        public int Status { get; set; }
        public bool Ok { get; set; }
        public string Body { get; set; } = "";
        public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private const int MaxBufferedBytes = 1024 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<int, (string Owner, CancellationTokenSource Cancellation)> _pending = new();
    private readonly HashSet<Task> _inflight = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<string> _allowlist;
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private int _next;
    private bool _disposed;

    public WebClient(Func<string> allowlist) => _allowlist = allowlist ?? throw new ArgumentNullException(nameof(allowlist));

    internal static bool Allowed(string host, string patterns)
    {
        var labels = host.ToLowerInvariant().Split('.');
        if (labels.Any(label => label.Length == 0 || label.Length > 63 || label.Any(c => !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-'))) return false;
        foreach (var item in (patterns ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var pattern = item.ToLowerInvariant();
            var parts = pattern.Split('.');
            if (pattern.Length > 253 || parts.Length != labels.Length || parts.Any(p => p.Length == 0 || p.Length > 63 || p.Any(c => !(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '*'))) continue;
            if (parts.Select((part, i) => MatchLabel(part, labels[i])).All(value => value)) return true;
        }
        return false;
    }

    private static bool MatchLabel(string pattern, string label)
    {
        var p = 0; var h = 0; var star = -1; var retry = 0;
        while (h < label.Length)
        {
            if (p < pattern.Length && pattern[p] == label[h]) { p++; h++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; retry = h; }
            else if (star >= 0) { p = star + 1; h = ++retry; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>Streams UTF-8 chunks when onChunk is supplied; awaiting it provides backpressure.</summary>
    /// <remarks>Callbacks must observe their cancellation token. Disposal does not wait for a callback
    /// that ignores cancellation; the transport remains allocated until that callback returns.</remarks>
    public Task<Response> SendAsync(string owner, string baseUrl, string? path, string method,
        RequestOptions options, Func<string, CancellationToken, Task>? onChunk, CancellationToken cancellation,
        Func<Response, CancellationToken, Task>? onHeaders = null)
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromException<Response>(new ObjectDisposedException("web"));
            if (_pending.Values.Count(p => p.Owner == owner) >= 8 || _pending.Count >= 64)
                return Task.FromException<Response>(new InvalidOperationException("web: too many pending requests."));
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _shutdown.Token);
            var id = ++_next;
            _pending.Add(id, (owner, linked));
            var task = Task.Run(async () =>
            {
                try { return await SendCoreAsync(baseUrl, path, method, options, onChunk, linked, onHeaders).ConfigureAwait(false); }
                finally
                {
                    lock (_gate)
                    {
                        _pending.Remove(id);
                        linked.Dispose();
                    }
                }
            });
            _inflight.Add(task);
            _ = task.ContinueWith(completed =>
            {
                lock (_gate)
                {
                    _inflight.Remove(completed);
                    if (_disposed && _inflight.Count == 0) { _http.Dispose(); _shutdown.Dispose(); }
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    private async Task<Response> SendCoreAsync(string baseUrl, string? path, string method,
        RequestOptions options, Func<string, CancellationToken, Task>? onChunk, CancellationTokenSource linked,
        Func<Response, CancellationToken, Task>? onHeaders)
    {
        if (baseUrl == null || baseUrl.Length > 8192 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var origin) ||
            (path != null && path.Length > 8192) || !TryResolve(origin, path, out var uri) ||
            uri.AbsoluteUri.Length > 8192 || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.HostNameType == UriHostNameType.IPv6)
            throw new ArgumentException("web: URL must resolve to an HTTP(S) URL without credentials (IPv6 is not supported).");
        if (!Allowed(uri.IdnHost.TrimEnd('.'), _allowlist())) throw new InvalidOperationException("web: destination is not in the host allowlist.");
        method = (method ?? "").ToUpperInvariant();
        if (!new[] { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD" }.Contains(method)) throw new ArgumentException("web: unsupported HTTP method.");
        if (options.TimeoutMs < 1 || options.TimeoutMs > 600000) throw new ArgumentException("web: timeoutMs must be between 1 and 600000.");
        if (options.MaxStreamedBytes <= 0) throw new ArgumentException("web: maxStreamedBytes must be positive.");
        if (options.Body != null && Encoding.UTF8.GetByteCount(options.Body) > 262144) throw new ArgumentException("web: request body exceeds 256 KiB.");
        if (options.Headers.Count > 32) throw new ArgumentException("web: too many headers.");
        foreach (var header in options.Headers)
            if (string.IsNullOrEmpty(header.Key) || header.Key.Length > 128 || header.Value == null || header.Value.Length > 8192 || header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) || header.Key.IndexOfAny(new[] { '\r', '\n', ':' }) >= 0 || header.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("web: invalid or forbidden header.");

        linked.CancelAfter(options.TimeoutMs);
        linked.Token.ThrowIfCancellationRequested();
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);
            if (options.Body != null) request.Content = new StringContent(options.Body, Encoding.UTF8);
            foreach (var header in options.Headers)
            {
                if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    // Reusable handles may supply a default Content-Type for POST and also
                    // issue bodyless GETs; do not manufacture a body for those requests.
                    if (request.Content == null) continue;
                    request.Content.Headers.Remove("Content-Type");
                    if (!request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value)) throw new ArgumentException("web: invalid Content-Type.");
                }
                else if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value)) throw new ArgumentException("web: invalid request header.");
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (onChunk == null && response.Content.Headers.ContentLength > MaxBufferedBytes) throw new InvalidOperationException("web: response exceeds the size limit.");
            var result = new Response { Status = (int)response.StatusCode, Ok = response.IsSuccessStatusCode };
            foreach (var header in response.Headers.Concat(response.Content.Headers)) result.Headers[header.Key] = string.Join(", ", header.Value);
            if (onHeaders != null) await onHeaders(result, linked.Token).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var bytes = new byte[4096];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            var decoder = Encoding.UTF8.GetDecoder();
            long total = 0;
            int count;
            while ((count = await stream.ReadAsync(bytes, 0, bytes.Length, linked.Token).ConfigureAwait(false)) != 0)
            {
                total += count;
                if (onChunk != null && options.MaxStreamedBytes is long limit && total > limit) throw new InvalidOperationException("web: streamed response exceeds the size limit.");
                if (onChunk == null && total > MaxBufferedBytes) throw new InvalidOperationException("web: response exceeds the size limit.");
                if (onChunk == null) buffer.Write(bytes, 0, count);
                else
                {
                    var length = decoder.GetChars(bytes, 0, count, chars, 0, false);
                    if (length > 0) await onChunk(new string(chars, 0, length), linked.Token).ConfigureAwait(false);
                }
            }
            if (onChunk != null)
            {
                var length = decoder.GetChars(Array.Empty<byte>(), 0, 0, chars, 0, true);
                if (length > 0) await onChunk(new string(chars, 0, length), linked.Token).ConfigureAwait(false);
            }
            linked.Token.ThrowIfCancellationRequested();
            result.Body = onChunk == null ? Encoding.UTF8.GetString(buffer.ToArray()) : "";
            return result;
        }
    }

    private static bool TryResolve(Uri origin, string? path, out Uri uri)
    {
        if (string.IsNullOrEmpty(path)) { uri = origin; return true; }
        // Queries apply to the endpoint itself. Ordinary route paths extend it, even when the
        // base has no trailing slash. Absolute/network-path URLs still go through policy checks.
        if (path.StartsWith("?", StringComparison.Ordinal) || path.StartsWith("#", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("\\\\", StringComparison.Ordinal) || HasScheme(path))
            return Uri.TryCreate(origin, path, out uri!);
        var directory = new UriBuilder(origin) { Path = origin.AbsolutePath.TrimEnd('/') + "/", Query = "", Fragment = "" };
        return Uri.TryCreate(directory.Uri, path.TrimStart('/'), out uri!);
    }

    private static bool HasScheme(string value)
    {
        var colon = value.IndexOf(':');
        if (colon <= 0 || !char.IsLetter(value[0])) return false;
        for (var i = 1; i < colon; i++)
            if (!char.IsLetterOrDigit(value[i]) && value[i] != '+' && value[i] != '-' && value[i] != '.') return false;
        return true;
    }

    public void Release(string owner)
    {
        lock (_gate) foreach (var entry in _pending.Values.Where(p => p.Owner == owner).ToArray()) entry.Cancellation.Cancel();
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _shutdown.Cancel();
            foreach (var entry in _pending.Values) entry.Cancellation.Cancel();
            if (_inflight.Count == 0) { _http.Dispose(); _shutdown.Dispose(); }
        }
    }
}
