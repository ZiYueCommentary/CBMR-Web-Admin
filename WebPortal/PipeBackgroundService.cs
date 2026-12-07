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

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.WebPortal;

internal sealed class PipeBackgroundService(
    PipeMessageQueue queue,
    ServerLocation serverLocation,
    PipeConnectionState connectionState,
    ILogger<PipeBackgroundService> logger,
    IConfiguration configuration) : BackgroundService
{
    private const int DefaultReconnectDelaySeconds = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan reconnectDelay = GetReconnectDelay();
        string pipeName = PipeNames.Resolve(configuration["PipeName"]);
        ServerRestartTarget? lastVerifiedTarget = null;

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
                    ServerRestartTarget? target = await RequestServerLocationAsync(pipe, timeout.Token);
                    connectionState.RestartTarget = target;
                    if (target is not null) lastVerifiedTarget = target;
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
                queue.MarkDisconnected();
                pipe.Dispose();
                connectionState.RestartTarget = lastVerifiedTarget;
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

        using Process? server = WindowsPipePeer.TryOpenTrustedProcess(pipe);
        if (server is null)
        {
            logger.LogWarning("Could not verify the pipe peer for force restart. The portal and server must run under the same Windows account and elevation.");
            return null;
        }

        try
        {
            ServerRestartTarget target = ServerProcess.GetRestartTarget(server, location.Path,
                location.WorkingDirectory, location.Arguments);
            logger.LogDebug("Verified server launch information for force restart.");
            return target;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception
            or ArgumentException or IOException)
        {
            logger.LogWarning(exception, "Could not verify the executable of the server pipe peer for force restart.");
            return null;
        }
    }

    private TimeSpan GetReconnectDelay()
    {
        int seconds = configuration.GetValue("PipeReconnectDelaySeconds", DefaultReconnectDelaySeconds);
        return TimeSpan.FromSeconds(Math.Max(1, seconds));
    }
}