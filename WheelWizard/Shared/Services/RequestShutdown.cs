namespace WheelWizard.Shared.Services;

/// <summary>Cancels the api requests that are still running once the application's services are disposed.</summary>
public sealed class RequestShutdown : IDisposable
{
    private readonly CancellationTokenSource _source = new();

    public RequestShutdown() => Token = _source.Token;

    public CancellationToken Token { get; }

    public void Dispose()
    {
        _source.Cancel();
        _source.Dispose();
    }
}

public sealed class RequestShutdownHandler(RequestShutdown shutdown) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
        return await base.SendAsync(request, linked.Token).ConfigureAwait(false);
    }
}
