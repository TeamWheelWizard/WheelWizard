using System.IO.Abstractions;
using System.Text;
using WheelWizard.Recomp.Domain;

namespace WheelWizard.Recomp;

internal sealed record RecompLaunchPayload(string? Game, string? Sha256)
{
    public const string MismatchMessage =
        "The installed Retro-WFC payload no longer matches the current download. Press Play to retry the update.";

    public RecompRetroWfcPayloadMode Mode => Game is null ? RecompRetroWfcPayloadMode.Skip : RecompRetroWfcPayloadMode.Download;

    public bool Matches(RecompInstallState state, bool currentBuild = true) =>
        state.IsRetroWfcPayloadSkipped == (Mode == RecompRetroWfcPayloadMode.Skip)
        && (Sha256 is null || (currentBuild && Sha256.Equals(state.RetroWfcPayloadSha256, StringComparison.OrdinalIgnoreCase)));

    public async Task<RecompLaunchPayload> RefreshAsync(IRecompRetroWfcPayloadProbe probe, CancellationToken cancellationToken)
    {
        if (Game is null)
            return this;

        // a rollout may finish during compilation. keep the last known hash if the service goes down.
        var sha256 = await probe.GetCurrentSha256Async(Game, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return this with { Sha256 = sha256 ?? Sha256 };
    }

    public static async Task<OperationResult<RecompLaunchPayload>> CheckAsync(
        IRecompRetroWfcPayloadProbe probe,
        IFileSystem fileSystem,
        string? assets,
        RecompInstallState state,
        CancellationToken cancellationToken
    )
    {
        if (state.IsRetroWfcPayloadSkipped)
            return new RecompLaunchPayload(null, null);

        var game = ReadPayloadGame(fileSystem, assets);
        if (game is null)
            return Fail("Could not identify the installed WiiCompiled disc region. Run setup again with the game image.");

        return await new RecompLaunchPayload(game, null).RefreshAsync(probe, cancellationToken);
    }

    internal static string? ReadPayloadGame(IFileSystem fileSystem, string? assets)
    {
        if (string.IsNullOrWhiteSpace(assets))
            return null;

        try
        {
            using var stream = fileSystem.File.OpenRead(fileSystem.Path.Combine(assets, "DATA", "sys", "boot.bin"));
            Span<byte> gameId = stackalloc byte[6];
            stream.ReadExactly(gameId);
            return Encoding.ASCII.GetString(gameId) switch
            {
                "RMCP01" => "RMCPD00",
                "RMCE01" => "RMCED00",
                "RMCJ01" => "RMCJD00",
                _ => null,
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
