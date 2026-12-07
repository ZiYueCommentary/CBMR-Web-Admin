// Copyright 2026 ZiYueCommentary
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.WebPortal;

internal sealed class PipeBackgroundService(
    PipeMessageQueue queue,
    ServerLocation serverLocation,
    PipeConnectionState connectionState,
    BindingConnection binding,
    ILogger<PipeBackgroundService> logger,
    IConfiguration configuration) : BackgroundService
{
    private const int DefaultReconnectDelaySeconds = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan reconnectDelay = GetReconnectDelay();
        while (true)
        {
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(PipeGateway.RequestTimeout);
                await using Stream pipe = await binding.ConnectAsync(events: false, timeout.Token);
                connectionState.RestartTarget = await RequestServerLocationAsync(pipe, timeout.Token);
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                queue.MarkConnected();
                connectionState.IsConnected = true;
                await ProcessRequestsAsync(pipe, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Binding command connection failed; retrying in {ReconnectDelay}.", reconnectDelay);
            }
            finally
            {
                connectionState.IsConnected = false;
                queue.MarkDisconnected();
            }

            try
            {
                await Task.Delay(reconnectDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ProcessRequestsAsync(Stream pipe, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            PipeRequest request = await queue.DequeueAsync(stoppingToken);
            if (request.CancellationToken.IsCancellationRequested)
            {
                continue;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken, request.CancellationToken);
            try
            {
                await PipeProtocol.WriteAsync(pipe, request.Envelope, timeout.Token);
                PipeEnvelope response = await PipeProtocol.ReadAsync(pipe, timeout.Token)
                                        ?? throw new EndOfStreamException("The server closed the pipe without a response.");

                if (response.RequestId != request.Envelope.RequestId)
                {
                    throw new InvalidDataException(
                        $"Received response {response.RequestId} for request {request.Envelope.RequestId}.");
                }

                request.Completion.TrySetResult(response);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                request.Completion.TrySetException(exception);
                throw;
            }
        }
    }

    private async Task<ServerRestartTarget?> RequestServerLocationAsync(Stream pipe,
        CancellationToken cancellationToken)
    {
        PipeEnvelope request = PipeEnvelope.CreateRequest(PipeMessageType.WhereAreYou);
        await PipeProtocol.WriteAsync(pipe, request, cancellationToken);

        PipeEnvelope response = await PipeProtocol.ReadAsync(pipe, cancellationToken)
                                ?? throw new EndOfStreamException("The server closed the pipe without responding to WhereAreYou.");

        if (response.RequestId != request.RequestId)
        {
            throw new InvalidDataException(
                $"Received response {response.RequestId} for request {request.RequestId}.");
        }

        if (response.Kind == PipeEnvelopeKind.Error)
        {
            throw new InvalidOperationException(response.Error ?? "The server could not provide its location.");
        }

        if (response.Kind != PipeEnvelopeKind.Response || response.MessageType != PipeMessageType.WhereAreYou)
        {
            throw new InvalidDataException("Expected a WhereAreYou response envelope.");
        }

        ServerLocation location = response.DeserializePayload<ServerLocation>();
        serverLocation.Path = location.Path;
        serverLocation.Version = location.Version;
        serverLocation.WineVersion = location.WineVersion;
        serverLocation.WinePrefix = location.WinePrefix;
        serverLocation.UnixPath = location.UnixPath;
        logger.LogInformation("Connected to server at {ServerPath}.", serverLocation.Path);

        if (!binding.IsLocal) return null;

        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(location.WineVersion))
        {
            if (location.UnixPath is { } unixPath && Path.IsPathFullyQualified(unixPath) &&
                location.WinePrefix is { } prefix && Path.IsPathFullyQualified(prefix))
                return new ServerRestartTarget(location.ProcessId, location.ProcessStartedAtUtc, unixPath, prefix);

            logger.LogWarning("The binding did not report an absolute Wine prefix and Unix executable path.");
            return null;
        }

        if (!OperatingSystem.IsWindows()) return null;

        if (string.IsNullOrWhiteSpace(location.Path) || !Path.IsPathFullyQualified(location.Path) ||
            location.ProcessId <= 0 || location.ProcessStartedAtUtc == default)
        {
            logger.LogWarning("The binding did not report the executable path or process details needed for force restart.");
            return null;
        }

        return new ServerRestartTarget(location.ProcessId, location.ProcessStartedAtUtc, location.Path);
    }

    private TimeSpan GetReconnectDelay()
    {
        int seconds = configuration.GetValue("PipeReconnectDelaySeconds", DefaultReconnectDelaySeconds);
        return TimeSpan.FromSeconds(Math.Max(1, seconds));
    }
}