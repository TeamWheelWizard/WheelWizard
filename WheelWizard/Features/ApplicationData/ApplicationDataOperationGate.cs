namespace WheelWizard.ApplicationData;

// Relocation and Retro Rewind updates must use the same data folder for their whole operation.
public sealed class ApplicationDataOperationGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IDisposable? TryEnter() => _gate.Wait(0) ? new Lease(_gate) : null;

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        return new Lease(_gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                gate.Release();
        }
    }
}
