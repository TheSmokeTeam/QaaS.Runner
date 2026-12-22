using QaaS.Framework.SDK.ContextObjects;
using QaaS.Framework.SDK.Session.CommunicationDataObjects;
using QaaS.Runner.Sessions.Extensions;

namespace QaaS.Runner.Sessions.Actions;

/// <summary>Reports the readiness of a running Packet capture.</summary>
internal sealed record PacketCaptureData(Func<bool> isCapturing) : RunningCommunicationData<object>
{
    private readonly TaskCompletionSource<bool> _started = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private volatile bool _stopped;

    internal void MarkReady() => _started.TrySetResult(true);

    internal void MarkStopped()
    {
        _stopped = true;
        _started.TrySetResult(false);
    }

    private void WaitUntilReady(TimeSpan timeout)
    {
        bool started;
        try
        {
            started = _started.Task.WaitAsync(timeout).GetAwaiter().GetResult();
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                $"Timed out waiting for Packet capture '{Name}' to become ready.",
                exception
            );
        }

        if (!started || _stopped || !isCapturing())
            throw new IOException($"Packet capture '{Name}' stopped before replay.");
    }

    internal static Action<InternalContext, string>? ReadinessCheck(string? name, TimeSpan timeout)
    {
        if (name == null)
            return null;

        return (context, sessionName) =>
        {
            var capture = context
                .GetRunningSession(sessionName)
                .Outputs!.OfType<PacketCaptureData>()
                .SingleOrDefault(action => action.Name == name);
            if (capture == null)
                throw new InvalidOperationException(
                    $"Packet capture '{name}' was not started in session '{sessionName}'."
                );

            capture.WaitUntilReady(timeout);
        };
    }
}
