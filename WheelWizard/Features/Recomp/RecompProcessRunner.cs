using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Recomp;

/// <summary>
/// Runs the recomp setup executable. Split out from <see cref="RecompInstallService"/> so the install
/// orchestration can be unit tested without spawning processes.
/// </summary>
public interface IRecompProcessRunner
{
    /// <summary>
    /// Runs a process to completion, forwarding every stdout line to <paramref name="onStandardOutputLine"/>.
    /// Stderr diagnostics stay separate from the NDJSON stream.
    /// <paramref name="arguments"/> are passed as separate values, never through a shell or a quoted string.
    /// </summary>
    Task<OperationResult<int>> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        Action<string>? onStandardOutputLine,
        CancellationToken cancellationToken = default
    );
}

/// <inheritdoc />
public sealed partial class RecompProcessRunner(ILogger<RecompProcessRunner> logger) : IRecompProcessRunner
{
    private const string CancellationEventEnvironmentVariable = "MKWCOMPILED_CANCEL_EVENT";

    // The AppImage runtime honours this by unpacking itself to a temporary directory instead of
    // mounting through FUSE. It is always set for an AppImage: FUSE is not something to rely on (it
    // is missing on many distributions and inside a Flatpak sandbox), and the unpack costs well under
    // a second.
    private const string AppImageExtractAndRunEnvironmentVariable = "APPIMAGE_EXTRACT_AND_RUN";

    // The setup passes its environment on to the game. With this set the game skips its own native crash box, because
    // Wheel Wizard shows the crash dialog (with the upload option) once the game exits.
    public const string NoFatalPopupEnvironmentVariable = "WIICOMPILED_NO_FATAL_POPUP";

    private static readonly TimeSpan CancellationGracePeriod = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ForcedExitGracePeriod = TimeSpan.FromSeconds(5);

    public async Task<OperationResult<int>> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        Action<string>? onStandardOutputLine,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var cancellationEventName = $@"Local\MKWCompiled.WheelWizard.Cancel.{Guid.NewGuid():N}";
            // Named wait handles only exist on Windows; elsewhere the constructor throws.
            using var cancellationEvent =
                OperatingSystem.IsWindows() && cancellationToken.CanBeCanceled
                    ? new EventWaitHandle(initialState: false, EventResetMode.ManualReset, cancellationEventName)
                    : null;
            // Signalled as soon as the token is cancelled, so the request still reaches the setup when Wheel Wizard is
            // exiting and will not wait for it.
            using var cancellationSignal = cancellationEvent is not null
                ? cancellationToken.Register(static state => TrySignal((EventWaitHandle)state!), cancellationEvent)
                : default;
            var startInfo = CreateStartInfo(fileName, arguments, workingDirectory);
            if (cancellationEvent is not null)
                startInfo.Environment[CancellationEventEnvironmentVariable] = cancellationEventName;
            if (fileName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
                startInfo.Environment[AppImageExtractAndRunEnvironmentVariable] = "1";
            startInfo.Environment[NoFatalPopupEnvironmentVariable] = "1";

            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

            process.OutputDataReceived += (_, eventArgs) =>
            {
                if (eventArgs.Data is not null)
                    onStandardOutputLine?.Invoke(eventArgs.Data);
            };
            MessageTranslation? setupWarning = null;
            var setupLockConflict = false;
            process.ErrorDataReceived += (_, eventArgs) =>
            {
                if (string.IsNullOrWhiteSpace(eventArgs.Data))
                    return;
                logger.LogDebug("Recomp setup stderr: {Line}", eventArgs.Data);
                setupLockConflict |= IsSetupLockConflict(arguments, eventArgs.Data);
                setupWarning ??= SetupWarning(RuntimeInformation.OSDescription, fileName, arguments, eventArgs.Data);
            };

            if (!process.Start())
                return Fail($"Failed to start '{fileName}'.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellationToken);
                // WaitForExitAsync observes the process handle. The synchronous wait additionally guarantees
                // that both asynchronous redirected-output readers have delivered their final lines.
                process.WaitForExit();
            }
            catch (OperationCanceledException)
            {
                var exited =
                    cancellationEvent is not null ? await CancelAndWaitForExitAsync(process, cancellationEvent)
                    : OperatingSystem.IsWindows() ? await KillAndWaitForExitAsync(process)
                    : await TerminateAndWaitForExitAsync(process);
                if (!exited)
                    throw;

                // Cooperative cancellation is a request, not proof that the backend abandoned its
                // transaction. Once it exits, the drained terminal output and actual exit code say
                // whether cancellation won before commit (failure) or commit won the race (success).
                return Ok(process.ExitCode);
            }

            if (process.ExitCode == 1 && setupLockConflict)
                return Fail("The WiiCompiled installation is busy.", MessageTranslation.Warning_RecompInstallationBusy);

            if (process.ExitCode != 0 && setupWarning is { } warning)
                return Fail(MessageTranslationHelper.GetTranslationText(warning).Item2 ?? "WiiCompiled setup failed.", warning);

            return Ok(process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Win32Exception exception) when (IsBlockedByApplicationControl(exception))
        {
            logger.LogWarning(exception, "Windows application control blocked '{FileName}' from starting", fileName);
            return new OperationError
            {
                Message = $"Windows Smart App Control or an App Control policy blocked WiiCompiled from starting: {exception.Message}",
                Exception = exception,
                MessageTranslation = MessageTranslation.Warning_RecompBlockedByAppControl,
            };
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to run '{FileName}'", fileName);
            return Fail(exception);
        }
    }

    // ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION (Smart App Control, App Control for Business) and
    // ERROR_ACCESS_DISABLED_BY_POLICY (AppLocker, software restriction policies).
    public static bool IsBlockedByApplicationControl(Win32Exception exception) => exception.NativeErrorCode is 4551 or 1260;

    public static bool IsBlockedByApplicationControl(OperationError error) =>
        error.MessageTranslation == MessageTranslation.Warning_RecompBlockedByAppControl;

    // Setup wraps every lock-file I/O failure in the same message. Only a sharing violation confirms contention.
    public static bool IsSetupLockConflict(IReadOnlyList<string> arguments, string diagnostic) =>
        arguments is ["--silent" or "--repair-products" or "--check-products", ..]
        && diagnostic.TrimStart().StartsWith("---> System.IO.IOException: ", StringComparison.Ordinal)
        && OperationLockConflict().IsMatch(diagnostic);

    [GeneratedRegex(@"\\\.mkwc-operation-[0-9a-f]{16}\.lock' because it is being used by another process\.$")]
    private static partial Regex OperationLockConflict();

    public static MessageTranslation? SetupWarning(string os, string file, IReadOnlyList<string> arguments, string diagnostic)
    {
        if (arguments is ["--silent" or "--repair-products" or "--check-products" or "--verify-inputs", ..])
        {
            var line = diagnostic.TrimStart();
            if (line.StartsWith("---> ", StringComparison.Ordinal))
                line = line[5..];
            if (
                line.StartsWith("System.ComponentModel.Win32Exception (4551):", StringComparison.Ordinal)
                || line.StartsWith("System.ComponentModel.Win32Exception (1260):", StringComparison.Ordinal)
                || line.StartsWith("WiiCompiled.Setup.Windows.AppControlBlockedException:", StringComparison.Ordinal)
                || line.StartsWith("WiiCompiled.Setup.Common.AppControlBlockedException:", StringComparison.Ordinal)
            )
                return MessageTranslation.Warning_RecompBlockedByAppControl;
        }

        if (arguments is not ["install", ..])
            return null;

        if (
            file.EndsWith(".run", StringComparison.OrdinalIgnoreCase)
            && (
                diagnostic.Contains("Xcode Command Line Tools are required to compile WiiCompiled.", StringComparison.Ordinal)
                || diagnostic.Contains("could not resolve the macOS SDK", StringComparison.Ordinal)
                || diagnostic.Contains("Apple clang not found", StringComparison.Ordinal)
                || diagnostic.Contains("Apple clang++ not found", StringComparison.Ordinal)
                || diagnostic.Contains("the macOS SDK cannot compile Objective-C code", StringComparison.Ordinal)
                || diagnostic.Contains("cannot compile Objective-C code. Reinstall Xcode", StringComparison.Ordinal)
                || diagnostic.Contains("fatal error: 'Foundation/NSCoder.h' file not found", StringComparison.Ordinal)
            )
        )
            return MessageTranslation.Warning_RecompMacTools;

        if (!file.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) || !IsLinkFailure(diagnostic))
            return null;
        return IsSteamOsLinkFailure(os, file, arguments, diagnostic)
            ? MessageTranslation.Warning_RecompSteamOs
            : MessageTranslation.Warning_RecompLinuxTools;
    }

    public static bool IsSteamOsLinkFailure(string osDescription, string fileName, IReadOnlyList<string> arguments, string diagnostic) =>
        arguments is ["install", ..]
        && fileName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)
        && (osDescription == "SteamOS" || osDescription.StartsWith("SteamOS ", StringComparison.Ordinal))
        && IsLinkFailure(diagnostic);

    private static bool IsLinkFailure(string diagnostic) =>
        diagnostic.StartsWith("local-build.sh: error: The C compiler cannot link a test program.", StringComparison.Ordinal)
        || diagnostic.StartsWith("local-build.sh: error: The C++ compiler cannot link a test program.", StringComparison.Ordinal);

    private static ProcessStartInfo CreateStartInfo(string fileName, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? string.Empty : workingDirectory,
            UseShellExecute = false,
            // The recomp setup is CLI-only. Wheel Wizard supplies the UI, including during launch,
            // so the helper process must never flash a console window behind the game.
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // ArgumentList hands each value over as one argv entry: verbatim on Unix, and quoted the way
        // CommandLineToArgvW expects on Windows. Neither builder has to know about quoting.
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        return startInfo;
    }

    private static void TrySignal(EventWaitHandle cancellationEvent)
    {
        try
        {
            cancellationEvent.Set();
        }
        catch (ObjectDisposedException) { }
    }

    private async Task<bool> CancelAndWaitForExitAsync(Process process, EventWaitHandle cancellationEvent)
    {
        try
        {
            cancellationEvent.Set();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to signal cooperative cancellation to the recomp setup process");
        }

        return await WaitForCooperativeExitAsync(process);
    }

    /// <summary>
    /// The Unix equivalent of the named event: the AppImage's setup handles SIGTERM by stopping the
    /// build it spawned and writing its terminal result line, so it gets the same grace period.
    /// The process Wheel Wizard started is the AppImage runtime, which runs the setup in a child and
    /// does not forward signals to it, so every descendant is signalled, not just the root. The list is
    /// taken before signalling: once the runtime dies its children are reparented and no longer found,
    /// which is also why the forced stop below cannot rely on <see cref="Process.Kill(bool)"/> alone.
    /// </summary>
    private async Task<bool> TerminateAndWaitForExitAsync(Process process)
    {
        var processIds = await ProcessTreeIdsAsync(process);
        foreach (var processId in processIds)
        {
            if (Kill(processId, Sigterm) != 0)
                logger.LogDebug("Failed to send SIGTERM to recomp process {Pid} (errno {Errno})", processId, Marshal.GetLastPInvokeError());
        }

        try
        {
            // The redirected streams only close once every descendant holding them has exited, so this
            // waits for the setup's own terminal result line, not merely for the runtime.
            await process.WaitForExitAsync().WaitAsync(CancellationGracePeriod);
            process.WaitForExit();
            return true;
        }
        catch (TimeoutException)
        {
            logger.LogWarning(
                "Recomp setup did not exit within {GracePeriodSeconds} seconds after cooperative cancellation; stopping it",
                CancellationGracePeriod.TotalSeconds
            );
        }

        // Descendants the runtime has already orphaned are out of reach of Kill(entireProcessTree),
        // so they are stopped by the ids recorded above; the root's own tree is handled the usual way.
        foreach (var processId in processIds.Skip(1))
        {
            try
            {
                using var descendant = Process.GetProcessById(processId);
                descendant.Kill();
            }
            catch (Exception)
            {
                // Already gone, or reused by an unrelated process that is not ours to stop.
            }
        }

        return await KillAndWaitForExitAsync(process);
    }

    /// <summary>
    /// The started process and all of its descendants, root first. .NET exposes no parent process id,
    /// so the tree is read through <c>ps</c>, which prints it the same way on Linux and macOS.
    /// </summary>
    private async Task<List<int>> ProcessTreeIdsAsync(Process root)
    {
        var childrenByParent = new Dictionary<int, List<int>>();
        try
        {
            var startInfo = new ProcessStartInfo("ps")
            {
                ArgumentList = { "-e", "-o", "pid=,ppid=" },
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var ps = Process.Start(startInfo) ?? throw new InvalidOperationException("ps did not start");
            var output = await ps.StandardOutput.ReadToEndAsync();
            await ps.WaitForExitAsync();

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2 || !int.TryParse(fields[0], out var processId) || !int.TryParse(fields[1], out var parentId))
                    continue;
                if (!childrenByParent.TryGetValue(parentId, out var children))
                    childrenByParent[parentId] = children = [];
                children.Add(processId);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not enumerate the recomp setup's process tree");
        }

        var result = new List<int> { root.Id };
        for (var index = 0; index < result.Count; index++)
        {
            if (childrenByParent.TryGetValue(result[index], out var children))
                result.AddRange(children);
        }

        return result;
    }

    private async Task<bool> WaitForCooperativeExitAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync().WaitAsync(CancellationGracePeriod);
            process.WaitForExit();
            return true;
        }
        catch (TimeoutException)
        {
            logger.LogWarning(
                "Recomp setup did not exit within {GracePeriodSeconds} seconds after cooperative cancellation; stopping it",
                CancellationGracePeriod.TotalSeconds
            );
        }

        return await KillAndWaitForExitAsync(process);
    }

    private async Task<bool> KillAndWaitForExitAsync(Process process)
    {
        if (!TryKill(process) && !process.HasExited)
            return false;

        try
        {
            await process.WaitForExitAsync().WaitAsync(ForcedExitGracePeriod);
            process.WaitForExit();
            return true;
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Recomp setup did not exit after its process tree was stopped");
            if (!process.HasExited)
                return false;

            process.WaitForExit();
            return true;
        }
    }

    private bool TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to stop the recomp setup process after cancellation");
            return false;
        }
    }

    private const int Sigterm = 15;

    // .NET can only SIGKILL another process; SIGTERM, the cooperative request, has to go to libc directly.
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);
}
