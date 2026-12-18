using Testably.Abstractions;
using WheelWizard.ApplicationLifecycle;

namespace WheelWizard.Test.Features.ApplicationLifecycle;

public sealed class SingleInstanceTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly RealFileSystem _fileSystem = new();
    private readonly string _folder;
    private readonly string _lockFile;

    // Short enough for a macOS socket path in its long temp folder.
    private readonly string _pipe = $"wwt-{Guid.NewGuid():N}"[..12];

    public SingleInstanceTests()
    {
        _folder = _fileSystem.Path.Combine(_fileSystem.Path.GetTempPath(), $"ww-instance-{Guid.NewGuid():N}");
        _fileSystem.Directory.CreateDirectory(_folder);
        _lockFile = _fileSystem.Path.Combine(_folder, "instance.lock");
    }

    public void Dispose()
    {
        try
        {
            _fileSystem.Directory.Delete(_folder, recursive: true);
        }
        catch (IOException) { }
    }

    private SingleInstance Acquire(IReadOnlyList<string> arguments, TimeSpan timeout) =>
        SingleInstance.Acquire(_fileSystem, arguments, timeout, _lockFile, _pipe);

    [Fact]
    public async Task SecondLaunch_HandsItsArgumentsToTheFirst()
    {
        using var first = Acquire([], Wait);
        var received = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Listen(arguments => received.TrySetResult(arguments));

        using var second = await Task.Run(() => Acquire(["wheelwizard://mod/1", "--launch", "rr"], Wait));

        Assert.Equal(SingleInstanceRole.Primary, first.Role);
        Assert.Equal(SingleInstanceRole.HandedOver, second.Role);
        Assert.Equal(["wheelwizard://mod/1", "--launch", "rr"], await received.Task.WaitAsync(Wait));
    }

    [Fact]
    public async Task LaunchesBeforeListening_AreDeliveredOnceListening()
    {
        using var first = Acquire([], Wait);

        using var second = await Task.Run(() => Acquire(["discord-1:join"], Wait));
        var received = new List<IReadOnlyList<string>>();
        first.Listen(received.Add);

        Assert.Equal(SingleInstanceRole.HandedOver, second.Role);
        Assert.Equal(["discord-1:join"], Assert.Single(received));
    }

    [Fact]
    public async Task LaunchWhileTheFirstIsExiting_WaitsAndTakesOver()
    {
        // An exiting copy still holds the lock for a moment but no longer answers.
        var exiting = _fileSystem.FileStream.New(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _ = Task.Delay(TimeSpan.FromMilliseconds(700)).ContinueWith(_ => exiting.Dispose());

        using var second = await Task.Run(() => Acquire([], Wait));

        Assert.Equal(SingleInstanceRole.Primary, second.Role);
    }

    [Fact]
    public async Task LockHeldWithoutAnyoneAnswering_GivesUpAfterTheTimeout()
    {
        using var held = _fileSystem.FileStream.New(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        using var instance = await Task.Run(() => Acquire([], TimeSpan.FromMilliseconds(500)));

        Assert.Equal(SingleInstanceRole.Unresponsive, instance.Role);
    }
}
