using System.Net;
using System.Text;

namespace JobSearchTracker.Api.Tests;

/// <summary>Deterministic HTTP for adapter tests: a scripted handler and a factory around it. No network is ever used.</summary>
public sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private int _calls;

    public int Calls => _calls;

    public List<Uri> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        lock (Requests)
        {
            Requests.Add(request.RequestUri!);
        }

        return await respond(request, cancellationToken);
    }

    public static StubHandler Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    public static StubHandler Status(HttpStatusCode status) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)));

    public static StubHandler Throws(Exception exception) => new((_, _) => throw exception);

    /// <summary>Waits for the caller's token, like a server that never answers.</summary>
    public static StubHandler Hangs() => new(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return new HttpResponseMessage(HttpStatusCode.OK);
    });

    /// <summary>Streams <paramref name="size"/> bytes from a stream that cannot report its length, so only the running byte count can stop it.</summary>
    public static StubHandler Oversized(int size) => new((_, _) =>
    {
        var content = new StreamContent(new ForwardOnlyStream(size));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    });
}

/// <summary>A read-only stream of zero bytes with no length and no seeking.</summary>
public sealed class ForwardOnlyStream(long size) : Stream
{
    private long _remaining = size;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Min(count, _remaining);
        Array.Clear(buffer, offset, n);
        _remaining -= n;
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
