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

using System.Buffers;
using System.Buffers.Binary;
using MessagePack;

namespace CbmrWebAdmin.Shared;

public static class PipeProtocol
{
    public const int MaxFrameLength = 16 * 1024 * 1024;
    internal static readonly MessagePackSerializerOptions SerializerOptions =
        MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);

    public static async ValueTask WriteAsync(
        Stream stream,
        PipeEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        ArrayBufferWriter<byte> writer = new(256);
        MessagePackSerializer.Serialize(writer, envelope, SerializerOptions, cancellationToken);
        int bodyLength = writer.WrittenCount;
        if (bodyLength > MaxFrameLength)
        {
            throw new InvalidDataException($"Pipe frame length {bodyLength} exceeds the limit {MaxFrameLength}.");
        }

        int frameLength = sizeof(int) + bodyLength;
        byte[] frame = ArrayPool<byte>.Shared.Rent(frameLength);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, sizeof(int)), bodyLength);
            writer.WrittenSpan.CopyTo(frame.AsSpan(sizeof(int)));

            await stream.WriteAsync(frame.AsMemory(0, frameLength), cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    public static async ValueTask<PipeEnvelope?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        byte[] header = ArrayPool<byte>.Shared.Rent(sizeof(int));
        int bodyLength;
        try
        {
            int headerLength = await ReadFramePartAsync(
                stream, header.AsMemory(0, sizeof(int)), allowEndOfStream: true, cancellationToken);
            if (headerLength == 0)
            {
                return null;
            }

            bodyLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, sizeof(int)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }

        if (bodyLength is <= 0 or > MaxFrameLength)
        {
            throw new InvalidDataException($"Invalid pipe frame length: {bodyLength}.");
        }

        byte[] body = ArrayPool<byte>.Shared.Rent(bodyLength);
        try
        {
            await ReadFramePartAsync(stream, body.AsMemory(0, bodyLength), allowEndOfStream: false, cancellationToken);

            PipeEnvelope? envelope = MessagePackSerializer.Deserialize<PipeEnvelope>(
                body.AsMemory(0, bodyLength), SerializerOptions, cancellationToken);
            if (envelope is null)
            {
                throw new InvalidDataException("Pipe frame decoded to a null envelope.");
            }

            if (envelope.Version != PipeEnvelope.CurrentVersion)
            {
                throw new InvalidDataException(
                    $"Unsupported pipe protocol version {envelope.Version}; expected {PipeEnvelope.CurrentVersion}.");
            }

            return envelope;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(body);
        }
    }

    private static async ValueTask<int> ReadFramePartAsync(
        Stream stream,
        Memory<byte> buffer,
        bool allowEndOfStream,
        CancellationToken cancellationToken)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int bytesRead = await stream.ReadAsync(buffer[totalRead..], cancellationToken);
            if (bytesRead == 0)
            {
                if (allowEndOfStream && totalRead == 0)
                {
                    return 0;
                }

                throw new EndOfStreamException("The pipe closed while a frame was being read.");
            }

            totalRead += bytesRead;
        }

        return totalRead;
    }
}