namespace QaaS.Runner.Sessions.Actions;

/// <summary>Coordinates the first dispatch of one session's packet actions.</summary>
internal sealed class PacketStartup(TimeSpan timeout) : IDisposable
{
    private readonly ManualResetEventSlim _staged = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly CancellationTokenSource _stop = new();
    private Func<bool>? _active;
    private bool _empty;
    internal CancellationToken Token => _stop.Token;

    internal void WaitForCapture()
    {
        _staged.Set();
        if (!_ready.Wait(timeout, Token))
            throw new TimeoutException("Timed out waiting for packet capture readiness.");
        Token.ThrowIfCancellationRequested();
        if (_active?.Invoke() != true)
            throw new IOException("Packet capture exited before the first replay.");
    }

    internal void NoFrames()
    {
        _empty = true;
        _staged.Set();
    }

    internal bool WaitForUpload()
    {
        if (!_staged.Wait(timeout, Token))
            throw new TimeoutException("Timed out waiting for packet staging.");
        Token.ThrowIfCancellationRequested();
        return !_empty;
    }

    internal void Ready(Func<bool> active)
    {
        _active = active;
        _ready.Set();
    }

    internal void Abort() => _stop.Cancel();

    public void Dispose()
    {
        _stop.Dispose();
        _ready.Dispose();
        _staged.Dispose();
    }
}
