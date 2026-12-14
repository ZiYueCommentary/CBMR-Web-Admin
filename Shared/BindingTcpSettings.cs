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

using System.Net;
using System.Net.Sockets;

namespace CbmrWebAdmin.Shared;

public sealed class BindingTcpSettings
{
    public string Address { get; init; } = "127.0.0.1";
    public int CommandPort { get; init; } = 47100;
    public int EventsPort { get; init; } = 47101;
    public string[] AllowedAddresses { get; init; } = ["127.0.0.0/8", "::1"];

    public BindingTcpEndpoint? Resolve(string? transport) => transport?.Trim().ToUpperInvariant() switch
    {
        null or "" or "NAMEDPIPE" => null,
        "TCP" => new BindingTcpEndpoint(this),
        _ => throw new ArgumentException("BindingTransport must be NamedPipe or Tcp.")
    };
}

public sealed class BindingTcpEndpoint
{
    private readonly IPNetwork[] _allowedNetworks;

    public IPAddress Address { get; }
    public IPEndPoint Commands { get; }
    public IPEndPoint Events { get; }

    internal BindingTcpEndpoint(BindingTcpSettings settings)
    {
        if (!IPAddress.TryParse(settings.Address, out IPAddress? address))
            throw new ArgumentException("BindingTcp.Address must be a literal IP address.");

        if (settings.CommandPort is < 1 or > 65535 || settings.EventsPort is < 1 or > 65535 ||
            settings.CommandPort == settings.EventsPort)
            throw new ArgumentException("BindingTcp requires two distinct ports in the range 1–65535.");

        Address = Normalize(address);
        Commands = new IPEndPoint(Address, settings.CommandPort);
        Events = new IPEndPoint(Address, settings.EventsPort);
        _allowedNetworks = (settings.AllowedAddresses ?? []).Select(ParseNetwork).ToArray();
    }

    public bool Allows(IPAddress address)
    {
        IPAddress normalized = Normalize(address);
        return _allowedNetworks.Any(network => network.Contains(normalized));
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static IPNetwork ParseNetwork(string value)
    {
        if (IPAddress.TryParse(value, out IPAddress? address))
        {
            address = Normalize(address);
            return new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
        }

        if (IPNetwork.TryParse(value, out IPNetwork network) && !network.BaseAddress.IsIPv4MappedToIPv6)
            return network;

        throw new ArgumentException($"Invalid IP address or CIDR in BindingTcp.AllowedAddresses: '{value}'.");
    }
}
