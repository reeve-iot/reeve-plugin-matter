using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Reeve.Plugins.Matter.Tests.VendorPacks;

internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _routes =
        new(StringComparer.Ordinal);

    public List<HttpRequestMessage> Requests { get; } = [];

    public Exception? Throw { get; set; }

    public Action<HttpRequestMessage>? OnRequest { get; set; }

    public StubHttpHandler Route(string url, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> route)
    {
        _routes[url] = route;
        return this;
    }

    public StubHttpHandler Route(string url, Func<HttpRequestMessage, HttpResponseMessage> route) =>
        Route(url, (request, _) => Task.FromResult(route(request)));

    public StubHttpHandler Serve(string url, string body, string? etag = null) =>
        Serve(url, Encoding.UTF8.GetBytes(body), etag);

    public StubHttpHandler Serve(string url, byte[] body, string? etag = null) => Route(url, request =>
    {
        if (etag is not null && request.Headers.IfNoneMatch.Any(t => t.Tag == etag))
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    });

    public StubHttpHandler Hang(string url) => Route(url, async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    });

    public StubHttpHandler ServeAcme(
        string baseUrl = "http://packs.test/acme/", string? etag = "\"v1\"", string? manifest = null) =>
        Serve(baseUrl + "pack.json", manifest ?? AcmePack.Manifest, etag)
            .Serve(baseUrl + "acme-info.xml", AcmePack.InfoXml)
            .Serve(baseUrl + "acme-effects.xml", AcmePack.EffectsXml);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        OnRequest?.Invoke(request);
        if (Throw is not null) throw Throw;
        return _routes.TryGetValue(request.RequestUri!.ToString(), out var route)
            ? route(request, ct)
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal sealed class FaultingStream(Func<Exception> fault) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw fault();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => throw fault();

    public override int Read(byte[] buffer, int offset, int count) => throw fault();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class EndlessStream(bool stall = false) : Stream
{
    public long BytesRead { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (stall) await Task.Delay(Timeout.Infinite, ct);
        buffer.Span.Fill((byte)' ');
        BytesRead += buffer.Length;
        return buffer.Length;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
