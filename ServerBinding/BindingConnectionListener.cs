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
using System.Net;
using System.Net.Sockets;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class BindingConnectionListener : IDisposable
{
    private readonly string _pipeName;
    private readonly BindingTcpEndpoint? _tcp;
    private readonly TcpListener? _commands;
    private readonly TcpListener? _events;

    public BindingConnectionListener(Config config)
    {
        _pipeName = PipeNames.Resolve(config.PipeName);
        _tcp = (config.BindingTcp ?? new BindingTcpSettings()).Resolve(config.BindingTransport);
        if (_tcp is null) return;

        _commands = new TcpListener(_tcp.Commands);
        _events = new TcpListener(_tcp.Events);
        try
        {
            _commands.Start();
            _events.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public async Task<Stream> AcceptAsync(bool events, CancellationToken cancellationToken)
    {
        if (_tcp is null)
        {
            NamedPipeServerStream pipe = DeploymentAccountPipe.Create(
                events ? _pipeName + PipeEnvelope.EventsPipeSuffix : _pipeName);
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }
        }

        TcpListener listener = (events ? _events : _commands)!;
        while (true)
        {
            TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
            try
            {
                if (client.Client.RemoteEndPoint is IPEndPoint peer && _tcp.Allows(peer.Address))
                {
                    client.NoDelay = true;
                    return client.GetStream();
                }
            }
            catch
            {
                client.Dispose();
                throw;
            }

            client.Dispose();
        }
    }

    public void Dispose()
    {
        _commands?.Stop();
        _events?.Stop();
    }
}
