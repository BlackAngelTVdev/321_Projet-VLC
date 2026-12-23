using Google.Protobuf;
using Nethermind.Libp2p.Core;
using Nethermind.Libp2p.Core.Exceptions;
using ProjetVlc.Protos;

namespace ProjetVlc.Services;

// Request-response protocol described by the class: one protobuf request is
// written raw on the substream, the write side is closed, and the peer answers
// with one raw protobuf response until EOF. No length prefix.
public sealed class MusicProtocol : ISessionProtocol<Request, Response>
{
    public const int MaxRequestBytes = 1024 * 1024;
    public const int MaxResponseBytes = 10 * 1024 * 1024;
    private const int ReadBufferBytes = 16 * 1024;

    private readonly Func<Request, CancellationToken, Task<Response>> _handler;

    public MusicProtocol(string protocolId, Func<Request, CancellationToken, Task<Response>> handler)
    {
        Id = protocolId;
        _handler = handler;
    }

    public string Id { get; }

    public async Task<Response> DialAsync(IChannel channel, ISessionContext context, Request request)
    {
        await WriteMessageAsync(channel, request.ToByteArray(), MaxRequestBytes, channel.CancellationToken);
        byte[] payload = await ReadMessageAsync(channel, MaxResponseBytes, channel.CancellationToken);
        try
        {
            return Response.Parser.ParseFrom(payload);
        }
        finally
        {
            await channel.CloseAsync();
        }
    }

    public async Task ListenAsync(IChannel channel, ISessionContext context)
    {
        byte[] payload = await ReadMessageAsync(channel, MaxRequestBytes, channel.CancellationToken);
        Request request = Request.Parser.ParseFrom(payload);
        Response response = await _handler(request, channel.CancellationToken);
        await WriteMessageAsync(channel, response.ToByteArray(), MaxResponseBytes, channel.CancellationToken);
        await channel.CloseAsync();
    }

    private static async Task WriteMessageAsync(IChannel channel, byte[] payload, int limit, CancellationToken token)
    {
        if (payload.Length > limit)
            throw new InvalidDataException($"Message de {payload.Length} octets au-delà de la limite de {limit}.");

        await channel.WriteAsync(payload, token).OrThrow();
        IOResult result = await channel.WriteEofAsync(token);
        if (result is not (IOResult.Ok or IOResult.Ended))
            throw new ChannelClosedException(result);
    }

    private static async Task<byte[]> ReadMessageAsync(IChannel channel, int limit, CancellationToken token)
    {
        using MemoryStream message = new();
        while (true)
        {
            using ReadResult result = await channel.ReadAsync(ReadBufferBytes, ReadBlockingMode.WaitAny, token);
            if (result.Result == IOResult.Ended) break;
            if (result.Result == IOResult.Cancelled) throw new OperationCanceledException(token);
            if (result.Result != IOResult.Ok) throw new ChannelClosedException(result.Result);

            if (message.Length + result.Length > limit)
                throw new InvalidDataException($"Message entrant au-delà de la limite de {limit} octets.");

            message.Write(result.Span);
        }

        return message.ToArray();
    }
}
