using Microsoft.Extensions.Logging;

namespace Reeve.Plugins.Matter;

internal sealed partial class MatterCameraStreamAllocator(
    Func<ulong, ushort, CancellationToken, Task<string?>> readCluster,
    Func<ulong, ushort, uint, string, CancellationToken, Task<string?>> invokeCommand,
    Func<ulong, ushort, uint, string, CancellationToken, Task> writeAttribute,
    ILogger logger,
    TimeSpan? soundWait = null)
{
    private static readonly TimeSpan SoundWait = TimeSpan.FromSeconds(1);

    private const uint CommandVideoStreamAllocate = 0x03;

    private static readonly string[] NarrowableRefusals = ["DYNAMIC_CONSTRAINT_ERROR", "RESOURCE_EXHAUSTED"];

    public async Task<MatterCameraStreams?> EnsureStreamsAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
    {
        try
        {
            return await AskCameraAsync(nodeId, endpointId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            logger.LogWarning(failure,
                "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} could not be given a video stream.",
                nodeId, endpointId);
            return null;
        }
    }

    private async Task<MatterCameraStreams?> AskCameraAsync(ulong nodeId, ushort endpointId, CancellationToken ct)
    {
        var snapshot = await readCluster(nodeId, endpointId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        if (!MatterCameraStreamAllocation.ListsStreams(
                snapshot, MatterCameraStreamAllocation.AttrAllocatedVideoStreams))
        {
            logger.LogWarning(
                "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} did not report its allocated "
                + "video streams, so none is asked for.", nodeId, endpointId);
            return null;
        }

        if (MatterCameraStreamAllocation.FirstAllocatedStream(
                snapshot, MatterCameraStreamAllocation.AttrAllocatedVideoStreams) is { } held)
        {
            return new MatterCameraStreams(held, MatterCameraStreamAllocation.FirstAllocatedStream(
                snapshot, MatterCameraStreamAllocation.AttrAllocatedAudioStreams));
        }

        var candidates = Ordered(MatterCameraStreamAllocation.AllocatableOptions(snapshot));
        if (candidates.Count == 0)
        {
            logger.LogWarning(
                "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} holds no video stream and "
                + "publishes no allocatable combination, so none can be asked for.", nodeId, endpointId);
            return null;
        }

        if (await RestoreEmptyViewportAsync(nodeId, endpointId, snapshot, ct).ConfigureAwait(false))
        {
            return null;
        }

        foreach (var point in candidates)
        {
            var payload = MatterCameraStreamAllocation.AllocateJson(
                point, MatterCameraStreamAllocation.SmallestListed(candidates, point), snapshot);
            try
            {
                var response = await invokeCommand(
                        nodeId, endpointId, CommandVideoStreamAllocate, payload, ct)
                    .ConfigureAwait(false);
                if (MatterCameraStreamAllocation.AllocatedStreamIdOf(response) is { } streamId)
                {
                    LogVideoStreamAllocated(logger, streamId, nodeId, endpointId, point.Width, point.Height);
                    return new MatterCameraStreams(
                        streamId, await GiveSoundAsync(nodeId, endpointId, snapshot, ct).ConfigureAwait(false));
                }

                logger.LogWarning(
                    "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} accepted an allocation "
                    + "without naming the stream it created.", nodeId, endpointId);
                return null;
            }
            catch (MatterCommandFailedException failure)
            {
                if (!Narrowable(failure.Message) || ReferenceEquals(point, candidates[^1]))
                {
                    logger.LogWarning(
                        "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} would not allocate a "
                        + "video stream. It was sent {Payload} and answered: {Failure}",
                        nodeId, endpointId, payload, failure.Message);
                    return null;
                }

                LogCombinationRefused(logger, nodeId, endpointId, point.Width, point.Height);
            }
        }

        return null;
    }

    private async Task<int?> GiveSoundAsync(ulong nodeId, ushort endpointId, string snapshot, CancellationToken ct)
    {
        if (!MatterCameraStreamAllocation.ListsStreams(
                snapshot, MatterCameraStreamAllocation.AttrAllocatedAudioStreams))
        {
            return null;
        }

        if (MatterCameraStreamAllocation.FirstAllocatedStream(
                snapshot, MatterCameraStreamAllocation.AttrAllocatedAudioStreams) is { } held)
        {
            return held;
        }

        if (MatterCameraStreamAllocation.AudioOptionsOf(snapshot)
                .FirstOrDefault(option => option.Codec == MatterCameraStreamAllocation.AudioCodecOpus)
            is not { } opus)
        {
            return null;
        }

        var payload = MatterCameraStreamAllocation.AudioAllocateJson(opus);
        try
        {
            var pending = invokeCommand(
                nodeId, endpointId, MatterCameraStreamAllocation.CommandAudioStreamAllocate, payload, ct);
            string? response;
            try
            {
                response = await pending.WaitAsync(soundWait ?? SoundWait, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _ = pending.ContinueWith(
                    abandoned => _ = abandoned.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
                LogSoundNotAnswered(logger, nodeId, endpointId);
                return null;
            }

            if (MatterCameraStreamAllocation.AllocatedStreamIdOf(response) is { } streamId)
            {
                LogAudioStreamAllocated(logger, streamId, nodeId, endpointId, opus.SampleRate);
                return streamId;
            }

            logger.LogWarning(
                "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} accepted sound without naming "
                + "the stream it created; the picture opens without it.", nodeId, endpointId);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            logger.LogWarning(failure,
                "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} would not allocate sound. It was "
                + "sent {Payload}; the picture opens without it.", nodeId, endpointId, payload);
            return null;
        }
    }

    private static IReadOnlyList<MatterCameraRatePoint> Ordered(
        IReadOnlyList<MatterCameraRatePoint> options) =>
        [.. options.OrderByDescending(point => (long)point.Width * point.Height)];

    private static bool Narrowable(string message) =>
        NarrowableRefusals.Any(status => message.Contains(status, StringComparison.OrdinalIgnoreCase));

    private async Task<bool> RestoreEmptyViewportAsync(
        ulong nodeId, ushort endpointId, string snapshot, CancellationToken ct)
    {
        if (MatterCameraStreamAllocation.Root(snapshot) is not { } root) return false;
        if (!MatterCameraStreamAllocation.IsEmptyViewport(root)) return false;
        if (MatterCameraStreamAllocation.SensorSize(root) is not { } sensor) return false;

        var viewport = $"{{\"0\":0,\"1\":0,\"2\":{sensor.Width},\"3\":{sensor.Height}}}";
        LogEmptyViewportRestored(logger, nodeId, endpointId, viewport);

        await writeAttribute(
                nodeId, endpointId, MatterCameraStreamAllocation.AttrViewport, viewport, ct)
            .ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCameraStreamAllocator] Allocated video stream {StreamId} on node {NodeId} ep {EndpointId} ({Width}x{Height}) for an arriving viewer.")]
    private static partial void LogVideoStreamAllocated(ILogger logger, int streamId, ulong nodeId, ushort endpointId, int width, int height);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} refused {Width}x{Height}; trying the next combination it published.")]
    private static partial void LogCombinationRefused(ILogger logger, ulong nodeId, ushort endpointId, int width, int height);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} has not answered for sound yet; the picture opens without it and the next opening names it.")]
    private static partial void LogSoundNotAnswered(ILogger logger, ulong nodeId, ushort endpointId);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCameraStreamAllocator] Allocated audio stream {StreamId} on node {NodeId} ep {EndpointId} ({SampleRate} Hz) beside the picture.")]
    private static partial void LogAudioStreamAllocated(ILogger logger, int streamId, ulong nodeId, ushort endpointId, int sampleRate);

    [LoggerMessage(Level = LogLevel.Information, Message = "[MatterCameraStreamAllocator] Node {NodeId} ep {EndpointId} reports an empty viewport; restoring it to the sensor as {Viewport}.")]
    private static partial void LogEmptyViewportRestored(ILogger logger, ulong nodeId, ushort endpointId, string viewport);
}
