using System.IO.Abstractions;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Testably.Abstractions;

namespace WheelWizard.ApplicationLifecycle;

/// <summary>Launches of Wheel Wizard that were handed to the instance that is already running.</summary>
public interface IInstanceActivations
{
    /// <summary>
    /// Calls <paramref name="handler"/> with the arguments of every later launch, on a background thread. Launches
    /// that arrived before this was called are delivered right away.
    /// </summary>
    void Listen(Action<IReadOnlyList<string>> handler);
}

public enum SingleInstanceRole
{
    /// <summary>This is the only Wheel Wizard; it keeps the lock until it exits.</summary>
    Primary,

    /// <summary>Another Wheel Wizard is running and took over this launch's arguments.</summary>
    HandedOver,

    /// <summary>Another Wheel Wizard holds the lock but did not answer.</summary>
    Unresponsive,
}

/// <summary>
/// Keeps Wheel Wizard to one running copy per user, since two would install into the same folders at once. The
/// first copy holds a lock file and listens on a pipe; a later launch passes its arguments (a protocol link, a
/// Discord invite, <c>--launch</c>) to it and exits. A copy that is still exiting, such as the one an update
/// restarts from, is waited for.
/// </summary>
public sealed class SingleInstance : IInstanceActivations, IDisposable
{
    private const byte Acknowledged = 1;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly string _pipeName;
    private readonly FileSystemStream? _lock;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _handlerLock = new();
    private readonly List<IReadOnlyList<string>> _pending = [];
    private Action<IReadOnlyList<string>>? _handler;

    private SingleInstance(SingleInstanceRole role, string pipeName, FileSystemStream? lockFile)
    {
        Role = role;
        _pipeName = pipeName;
        _lock = lockFile;
        if (role == SingleInstanceRole.Primary)
            _ = Task.Run(ServeAsync);
    }

    public SingleInstanceRole Role { get; }

    public static SingleInstance Acquire(IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        var fileSystem = new RealFileSystem();
        var directory = InstanceDirectory();
        fileSystem.Directory.CreateDirectory(directory);
        var name = $"WheelWizard-{UserTag()}";
        var lockFilePath = fileSystem.Path.Combine(directory, name + ".lock");
        // Pipe names on Windows are machine wide; elsewhere a rooted name is the socket's path.
        var pipeName = OperatingSystem.IsWindows() ? name : fileSystem.Path.Combine(directory, name + ".sock");
        return Acquire(fileSystem, arguments, timeout, lockFilePath, pipeName);
    }

    /// <summary>
    /// A folder every copy of this user's Wheel Wizard sees. Each Flatpak instance gets a private /tmp, but shares
    /// its app folder under XDG_RUNTIME_DIR; the temp folder is per user on Windows and macOS.
    /// </summary>
    private static string InstanceDirectory()
    {
        var runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (OperatingSystem.IsWindows() || string.IsNullOrEmpty(runtimeDirectory))
            return Path.GetTempPath();
        var flatpakId = Environment.GetEnvironmentVariable("FLATPAK_ID");
        return string.IsNullOrEmpty(flatpakId) ? runtimeDirectory : Path.Combine(runtimeDirectory, "app", flatpakId);
    }

    public static SingleInstance Acquire(
        IFileSystem fileSystem,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        string lockFilePath,
        string pipeName
    )
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (TryLock(fileSystem, lockFilePath) is { } lockFile)
                return new(SingleInstanceRole.Primary, pipeName, lockFile);
            if (TryHandOver(pipeName, arguments))
                return new(SingleInstanceRole.HandedOver, pipeName, null);
            if (DateTime.UtcNow >= deadline)
                return new(SingleInstanceRole.Unresponsive, pipeName, null);
            Thread.Sleep(RetryDelay);
        }
    }

    public void Listen(Action<IReadOnlyList<string>> handler)
    {
        IReadOnlyList<string>[] pending;
        lock (_handlerLock)
        {
            _handler = handler;
            pending = [.. _pending];
            _pending.Clear();
        }

        foreach (var arguments in pending)
            handler(arguments);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _lock?.Dispose();
    }

    // The hash keeps names that differ only in replaced characters apart in a shared /tmp.
    private static string UserTag()
    {
        var user = Environment.UserName;
        var name = new string(user.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').Take(32).ToArray());
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user)))[..8];
        return $"{(string.IsNullOrEmpty(name) ? "user" : name)}-{hash}";
    }

    private static FileSystemStream? TryLock(IFileSystem fileSystem, string path)
    {
        try
        {
            // The handle is the lock: Windows refuses a second FileShare.None open, and .NET takes an exclusive flock
            // elsewhere. Either way it goes away with the process, however that ends.
            return fileSystem.FileStream.New(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryHandOver(string pipeName, IReadOnlyList<string> arguments)
    {
        try
        {
            // Lets the running copy bring its window to the front, which Windows only allows the app the user just started.
            if (OperatingSystem.IsWindows())
                AllowSetForegroundWindow(AnyProcess);
            using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
            );
            client.Connect(ConnectTimeout);
            using (var writer = new BinaryWriter(client, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(arguments.Count);
                foreach (var argument in arguments)
                    writer.Write(argument);
            }
            client.Flush();

            // Pipe streams have no read timeout of their own.
            using var timeout = new CancellationTokenSource(ConnectTimeout);
            var answer = new byte[1];
            var read = client.ReadAsync(answer, timeout.Token).AsTask().GetAwaiter().GetResult();
            return read == 1 && answer[0] == Acknowledged;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ServeAsync()
    {
        // An exiting copy stops answering, so a copy started in its place waits for the lock instead of handing over.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _stop.Cancel();
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                );
                await server.WaitForConnectionAsync(token);
                var arguments = await Task.Run(() => ReadArguments(server), token).WaitAsync(ConnectTimeout, token);
                if (token.IsCancellationRequested)
                    return;
                Deliver(arguments);
                server.WriteByte(Acknowledged);
                await server.FlushAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // A client that hung up halfway or sent garbage; keep listening for the next one.
                Serilog.Log.Debug(e, "Could not read a handed over launch");
                try
                {
                    await Task.Delay(RetryDelay, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static IReadOnlyList<string> ReadArguments(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var count = reader.ReadInt32();
        if (count is < 0 or > 64)
            throw new InvalidDataException($"Unexpected argument count {count}.");
        var arguments = new string[count];
        for (var index = 0; index < count; index++)
            arguments[index] = reader.ReadString();
        return arguments;
    }

    private void Deliver(IReadOnlyList<string> arguments)
    {
        Action<IReadOnlyList<string>>? handler;
        lock (_handlerLock)
        {
            handler = _handler;
            if (handler is null)
                _pending.Add(arguments);
        }

        handler?.Invoke(arguments);
    }

    private const int AnyProcess = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>For a process that is not the single instance, such as the designer or tests.</summary>
    public sealed class None : IInstanceActivations
    {
        public void Listen(Action<IReadOnlyList<string>> handler) { }
    }
}
