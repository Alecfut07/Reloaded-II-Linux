using System.Net;

namespace Reloaded.Linux.Tests.Install;

/// <summary>Serves fixed bytes per URL; anything else is a 404. Records requested URLs.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _responses = new();

    public List<string> Requests { get; } = [];

    public FakeHttp Serve(string url, byte[] body)
    {
        _responses[url] = body;
        return this;
    }

    public FakeHttp Serve(string url, string body) => Serve(url, System.Text.Encoding.UTF8.GetBytes(body));

    public HttpClient Client() => new(this);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        Requests.Add(url);
        return Task.FromResult(_responses.TryGetValue(url, out var body)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
