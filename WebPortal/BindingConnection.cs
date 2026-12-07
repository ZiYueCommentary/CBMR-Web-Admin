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

namespace CbmrWebAdmin.WebPortal;

internal sealed class BindingConnection(IConfiguration configuration)
{
    private readonly string _pipeName = PipeNames.Resolve(configuration["PipeName"]);
    private readonly BindingTcpEndpoint? _tcp =
        (configuration.GetSection("BindingTcp").Get<BindingTcpSettings>() ?? new BindingTcpSettings())
        .Resolve(configuration["BindingTransport"]);

    public bool IsLocal => _tcp is null || IPAddress.IsLoopback(_tcp.Address);

    public async Task<Stream> ConnectAsync(bool events, CancellationToken cancellationToken)
    {
        if (_tcp is null)
        {
            NamedPipeClientStream pipe = new(".",
                events ? _pipeName + PipeEnvelope.EventsPipeSuffix : _pipeName,
                events ? PipeDirection.In : PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(cancellationToken);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync();
                throw;
            }
        }

        IPEndPoint endpoint = events ? _tcp.Events : _tcp.Commands;
        if (!_tcp.Allows(endpoint.Address) || endpoint.Address.Equals(IPAddress.Any) ||
            endpoint.Address.Equals(IPAddress.IPv6Any))
            throw new InvalidOperationException($"Binding endpoint {endpoint} is not allowed by the portal.");

        TcpClient client = new(endpoint.AddressFamily);
        try
        {
            client.NoDelay = true;
            await client.ConnectAsync(endpoint, cancellationToken);
            return client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
