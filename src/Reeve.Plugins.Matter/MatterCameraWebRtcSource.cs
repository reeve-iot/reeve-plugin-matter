using System.Collections.Concurrent;
using Reeve.PluginAbstractions.Cameras;

namespace Reeve.Plugins.Matter;

public sealed class MatterCameraWebRtcSource(
    Func<string, CancellationToken, Task<bool>> negotiates,
    Func<string, CancellationToken, Task<MatterCameraTarget?>> resolve,
    Func<CancellationToken, ValueTask<bool>> ownsWorkload,
    IMatterCameraSignalling signalling,
    MatterCameraSessionRegistry registry,
    Func<CancellationToken, ValueTask<bool>>? holdsSession = null,
    Func<string, CancellationToken, Task<MatterCameraStreams?>>? allocate = null,
    TimeSpan? allocationWait = null) : ICameraWebRtcSource, ICameraPlaneIngestSource
{
    private static readonly TimeSpan AllocationWait = TimeSpan.FromSeconds(4);

    private readonly ConcurrentDictionary<string, Lazy<Task<MatterCameraStreams?>>> _allocating =
        new(StringComparer.Ordinal);

    public async ValueTask<CameraPlaneIngest?> GetPlaneIngestAsync(
        string deviceSourceId, CancellationToken cancellationToken = default)
    {
        var holds = holdsSession ?? ownsWorkload;
        if (!await holds(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return await CanNegotiateAsync(deviceSourceId, cancellationToken).ConfigureAwait(false)
            ? CameraPlaneIngest.HostNegotiated
            : null;
    }

    public async ValueTask<CameraWebRtcOpening> OpenWebRtcSessionAsync(
        string deviceSourceId,
        CameraWebRtcSessionOptions options,
        ICameraSignalSink sink,
        CancellationToken cancellationToken = default)
    {
        if (!await ownsWorkload(cancellationToken).ConfigureAwait(false))
        {
            return CameraWebRtcOpening.Refused(
                CameraEndReason.Unknown, "This server is not the one holding the camera's fabric.");
        }

        MatterCameraTarget? target;
        try
        {
            target = await resolve(deviceSourceId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return CameraWebRtcOpening.Refused(CameraEndReason.Unknown, exception.Message);
        }

        if (target is null)
        {
            return CameraWebRtcOpening.NotSupported;
        }

        if (target.VideoStreamId is null)
        {
            MatterCameraStreams? allocated;
            try
            {
                allocated = await AllocateAsync(deviceSourceId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                return CameraWebRtcOpening.Refused(CameraEndReason.OutOfResources, exception.Message);
            }

            if (allocated is not { } streams)
            {
                return CameraWebRtcOpening.Refused(
                    CameraEndReason.OutOfResources,
                    $"The camera at {deviceSourceId} has no allocated video stream to send.");
            }

            target = target with
            {
                VideoStreamId = streams.VideoStreamId,
                AudioStreamId = target.AudioStreamId ?? streams.AudioStreamId,
            };
        }

        return CameraWebRtcOpening.Open(
            new MatterCameraWebRtcSession(target, sink, signalling, registry));
    }

    private async Task<MatterCameraStreams?> AllocateAsync(string deviceSourceId, CancellationToken cancellationToken)
    {
        if (allocate is null)
        {
            return null;
        }

        var inFlight = _allocating.GetOrAdd(
            deviceSourceId,
            id => new Lazy<Task<MatterCameraStreams?>>(() => Start(id), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return await inFlight.Value
                .WaitAsync(allocationWait ?? AllocationWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private Task<MatterCameraStreams?> Start(string deviceSourceId)
    {
        var running = allocate!(deviceSourceId, CancellationToken.None);
        _ = running.ContinueWith(
            finished =>
            {
                _allocating.TryRemove(deviceSourceId, out _);
                _ = finished.Exception;
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return running;
    }

    public async ValueTask<bool> CanNegotiateAsync(
        string deviceSourceId, CancellationToken cancellationToken = default)
    {
        if (!await ownsWorkload(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            return await negotiates(deviceSourceId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
