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

using System.IO.Pipes;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.WebPortal;

internal sealed class PipeBackgroundService(
    PipeMessageQueue queue,
    ServerLocation serverLocation,
    PipeConnectionState connectionState,
    FacilityMapCache mapCache,
    ILogger<PipeBackgroundService> logger,
    IConfiguration configuration) : BackgroundService
{
    private const int DefaultReconnectDelaySeconds = 5;
    private static readonly TimeSpan TransportIoTimeout = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan reconnectDelay = GetReconnectDelay();
        string pipeName = PipeNames.Resolve(configuration["PipeName"]);

        while (true)
        {
            using NamedPipeClientStream pipe = new(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            try
            {
                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    timeout.CancelAfter(PipeGateway.RequestTimeout);
                    await pipe.ConnectAsync(timeout.Token);
                    connectionState.RestartTarget = await RequestServerLocationAsync(pipe, timeout.Token);
                    mapCache.Clear();
                    queue.MarkConnected();
                    connectionState.IsConnected = true;
                }
                await ProcessRequestsAsync(pipe, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Pipe connection failed; retrying in {ReconnectDelay}.", reconnectDelay);
            }
            finally
            {
                connectionState.IsConnected = false;
                mapCache.Clear();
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

    private async Task ProcessRequestsAsync(NamedPipeClientStream pipe, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            PipeRequest request = await queue.DequeueAsync(stoppingToken);
            if (request.CancellationToken.IsCancellationRequested)
            {
                continue;
            }

            using CancellationTokenSource ioTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            ioTimeout.CancelAfter(TransportIoTimeout);
            try
            {
                if (request.CancellationToken.IsCancellationRequested)
                {
                    continue;
                }

                await PipeProtocol.WriteAsync(pipe, request.Envelope, ioTimeout.Token);
                PipeEnvelope response = await PipeProtocol.ReadAsync(pipe, ioTimeout.Token)
                                        ?? throw new EndOfStreamException("The server closed the pipe without a response.");

                if (response.RequestId != request.Envelope.RequestId)
                {
                    throw new InvalidDataException(
                        $"Received response {response.RequestId} for request {request.Envelope.RequestId}.");
                }

                request.Completion.TrySetResult(response);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                request.Completion.TrySetException(new InvalidOperationException("Pipe service is shutting down."));
                throw;
            }
            catch (Exception exception)
            {
                request.Completion.TrySetException(exception);
                throw;
            }
        }
    }

    private async Task<ServerRestartTarget?> RequestServerLocationAsync(NamedPipeClientStream pipe,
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
        logger.LogInformation("Connected to server at {ServerPath}.", serverLocation.Path);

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