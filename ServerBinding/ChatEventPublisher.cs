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
using System.Threading.Channels;
using CbmrWebAdmin.Shared;
using Microsoft.Extensions.Logging;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class ChatEventPublisher
{
    private const int ChannelCapacity = 256;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private sealed class EventSession
    {
        public Channel<PipeEnvelope> Notifications { get; } = Channel.CreateBounded<PipeEnvelope>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest
            });

        private int _chatPending;
        private int _reportsPending;

        public void PublishChat()
        {
            if (Interlocked.Exchange(ref _chatPending, 1) != 0) return;
            if (!Notifications.Writer.TryWrite(PipeEnvelope.CreateEvent(PipeMessageType.ChatUpdated)))
                Interlocked.Exchange(ref _chatPending, 0);
        }

        public void PublishEvent(PipeEnvelope envelope)
        {
            if (envelope.MessageType == PipeMessageType.ReportsUpdated)
            {
                if (Interlocked.Exchange(ref _reportsPending, 1) != 0) return;
                if (!Notifications.Writer.TryWrite(envelope))
                    Interlocked.Exchange(ref _reportsPending, 0);
                return;
            }

            Notifications.Writer.TryWrite(envelope);
        }

        public void OnDequeued(PipeEnvelope envelope)
        {
            if (envelope.MessageType == PipeMessageType.ChatUpdated)
                Interlocked.Exchange(ref _chatPending, 0);
            else if (envelope.MessageType == PipeMessageType.ReportsUpdated)
                Interlocked.Exchange(ref _reportsPending, 0);
        }
    }

    private EventSession? _session;

    public void Publish() => Volatile.Read(ref _session)?.PublishChat();

    public void PublishEvent(PipeEnvelope envelope) =>
        Volatile.Read(ref _session)?.PublishEvent(envelope);

    public void PublishMapInvalidated() =>
        Volatile.Read(ref _session)?.PublishEvent(PipeEnvelope.CreateEvent(PipeMessageType.MapLayoutInvalidated));

    public async Task RunAsync(string pipeName, ILogger logger, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using NamedPipeServerStream pipe =
                    DeploymentAccountPipe.Create(pipeName + PipeEnvelope.EventsPipeSuffix);
                await pipe.WaitForConnectionAsync(cancellationToken);
                EventSession session = new();
                using CancellationTokenSource connectionCancellation =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task disconnectWatcher = WaitForDisconnectAsync(pipe, connectionCancellation);
                Volatile.Write(ref _session, session);
                session.PublishChat();
                session.PublishEvent(PipeEnvelope.CreateEvent(PipeMessageType.ReportsUpdated));
                try
                {
                    await foreach (PipeEnvelope notification in session.Notifications.Reader.ReadAllAsync(connectionCancellation.Token))
                    {
                        session.OnDequeued(notification);
                        using CancellationTokenSource writeTimeout =
                            CancellationTokenSource.CreateLinkedTokenSource(connectionCancellation.Token);
                        writeTimeout.CancelAfter(WriteTimeout);
                        await PipeProtocol.WriteAsync(pipe, notification, writeTimeout.Token);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug("Events pipe client disconnected or timed out; waiting for a new connection.");
                }
                finally
                {
                    Interlocked.Exchange(ref _session, null)?.Notifications.Writer.TryComplete();
                    await connectionCancellation.CancelAsync();
                    try
                    {
                        await disconnectWatcher;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _session, null)?.Notifications.Writer.TryComplete();
                logger.LogDebug(exception, "Events pipe disconnected; waiting for a new connection.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private static async Task WaitForDisconnectAsync(
        NamedPipeServerStream pipe,
        CancellationTokenSource connectionCancellation)
    {
        byte[] buffer = new byte[1];
        try
        {
            while (await pipe.ReadAsync(buffer, connectionCancellation.Token) > 0)
            {
            }
        }
        catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested)
        {
            return;
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        await connectionCancellation.CancelAsync();
    }
}
