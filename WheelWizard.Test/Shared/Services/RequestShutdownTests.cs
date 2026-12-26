using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using WheelWizard.Branding;
using WheelWizard.GitHub.Domain;
using WheelWizard.Shared;

namespace WheelWizard.Test.Shared.Services;

public sealed class RequestShutdownTests
{
    [Fact]
    public async Task DisposingServices_CancelsUnansweredRequestsInsteadOfWaitingForThem()
    {
        var limit = TimeSpan.FromSeconds(8);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBranding();
        services.AddWhWzRefitApi<IGitHubApi>($"http://{server.LocalEndpoint}");
        var provider = services.BuildServiceProvider();

        var request = provider.GetRequiredService<IGitHubApi>().GetReleasesAsync("owner", "repository");
        using var connection = await server.AcceptTcpClientAsync().WaitAsync(limit);
        Assert.False(request.IsCompleted);

        await Task.Run(provider.Dispose).WaitAsync(limit);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(limit));
    }
}
