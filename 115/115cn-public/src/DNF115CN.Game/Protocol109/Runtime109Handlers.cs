using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol109;

/// <summary>
/// Opt-in runtime request parsing and reply encoding for the 1.0.9 handler set.
/// Not referenced by ServerComposition; business answers come from
/// <see cref="IRuntime109Backend"/>. The field order is the extracted client
/// layout; wstring is u32 character count + UTF-16LE, string is u32 byte
/// length + UTF-8.
/// </summary>
public interface IRuntime109Backend
{
    ValueTask<object?[]?> HandleAsync(ushort op, IReadOnlyList<object?> fields, CancellationToken ct);
}

public sealed class NullRuntime109Backend : IRuntime109Backend
{
    public ValueTask<object?[]?> HandleAsync(ushort op, IReadOnlyList<object?> fields, CancellationToken ct)
        => ValueTask.FromResult<object?[]?>(null);
}

public static class Runtime109Codec
{
    public static object?[] Parse(Runtime109.Request request, ReadOnlySpan<byte> body)
    {
        object?[] values = new object?[request.Fields.Length];
        for (int i = 0; i < request.Fields.Length; i++)
        {
            Runtime109.FieldSpec field = request.Fields[i];
            int at = field.Offset;
            switch (field.Kind)
            {
                case Runtime109.FieldKind.U8:
                    Require(body, at, 1);
                    values[i] = body[at];
                    break;
                case Runtime109.FieldKind.U16:
                    Require(body, at, 2);
                    values[i] = (ushort)(body[at] | (body[at + 1] << 8));
                    break;
                case Runtime109.FieldKind.U32:
                    Require(body, at, 4);
                    values[i] = ReadU32(body, at);
                    break;
                case Runtime109.FieldKind.U64:
                    Require(body, at, 8);
                    values[i] = ReadU32(body, at) | ((ulong)ReadU32(body, at + 4) << 32);
                    break;
                case Runtime109.FieldKind.WString:
                {
                    uint chars = ReadU32(body, at);
                    int bytes = checked((int)chars * 2);
                    Require(body, at + 4, bytes);
                    values[i] = Encoding.Unicode.GetString(body.Slice(at + 4, bytes));
                    break;
                }
                case Runtime109.FieldKind.String:
                {
                    uint bytes = ReadU32(body, at);
                    Require(body, at + 4, (int)bytes);
                    values[i] = Encoding.UTF8.GetString(body.Slice(at + 4, (int)bytes));
                    break;
                }
                case Runtime109.FieldKind.Raw:
                case Runtime109.FieldKind.Var:
                    values[i] = at >= body.Length ? Array.Empty<byte>() : body[at..].ToArray();
                    break;
                default:
                    throw new InvalidDataException($"unknown field {field.Kind}");
            }
        }
        return values;
    }

    public static byte[] Build(Runtime109.Reply reply, IReadOnlyList<object?> values)
    {
        using MemoryStream stream = new MemoryStream();
        for (int i = 0; i < reply.Fields.Length; i++)
        {
            Runtime109.FieldSpec field = reply.Fields[i];
            while (stream.Length < field.Offset)
            {
                stream.WriteByte(0);
            }
            object? value = i < values.Count ? values[i] : null;
            switch (field.Kind)
            {
                case Runtime109.FieldKind.U8:
                    stream.WriteByte(Convert.ToByte(value ?? (byte)0));
                    break;
                case Runtime109.FieldKind.U16:
                    WriteU16(stream, Convert.ToUInt16(value ?? (ushort)0));
                    break;
                case Runtime109.FieldKind.U32:
                    WriteU32(stream, Convert.ToUInt32(value ?? 0u));
                    break;
                case Runtime109.FieldKind.U64:
                    WriteU32(stream, (uint)Convert.ToUInt64(value ?? 0ul));
                    WriteU32(stream, (uint)(Convert.ToUInt64(value ?? 0ul) >> 32));
                    break;
                case Runtime109.FieldKind.WString:
                {
                    string text = value as string ?? string.Empty;
                    WriteU32(stream, (uint)text.Length);
                    byte[] bytes = Encoding.Unicode.GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                    break;
                }
                case Runtime109.FieldKind.String:
                {
                    string text = value as string ?? string.Empty;
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    WriteU32(stream, (uint)bytes.Length);
                    stream.Write(bytes, 0, bytes.Length);
                    break;
                }
                case Runtime109.FieldKind.Raw:
                case Runtime109.FieldKind.Var:
                    stream.Write(value as byte[] ?? Array.Empty<byte>(), 0, (value as byte[])?.Length ?? 0);
                    break;
                default:
                    throw new InvalidDataException($"unknown field {field.Kind}");
            }
        }
        while (reply.Length >= 0 && stream.Length < reply.Length)
        {
            stream.WriteByte(0);
        }
        return stream.ToArray();
    }

    private static uint ReadU32(ReadOnlySpan<byte> body, int at)
    {
        Require(body, at, 4);
        return (uint)(body[at] | (body[at + 1] << 8) | (body[at + 2] << 16) | (body[at + 3] << 24));
    }

    private static void WriteU32(Stream stream, uint value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 24));
    }

    private static void WriteU16(Stream stream, ushort value)
    {
        stream.WriteByte((byte)value);
        stream.WriteByte((byte)(value >> 8));
    }

    private static void Require(ReadOnlySpan<byte> body, int at, int size)
    {
        if (at < 0 || size < 0 || at + size > body.Length)
        {
            throw new InvalidDataException($"runtime body too short at {at} for {size} (len {body.Length})");
        }
    }
}

public sealed class Runtime109Handler(ushort op, IRuntime109Backend backend) : IGameMessageHandler
{
    public byte Category => 1;

    public ushort OpCode => op;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (!Runtime109.Requests.TryGetValue(op, out Runtime109.Request? request) ||
            !Runtime109.Replies.TryGetValue(op, out Runtime109.Reply? reply))
        {
            return;
        }
        byte[] keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        object?[] fields;
        try
        {
            fields = Runtime109Codec.Parse(request, frame.Span.Slice(13));
        }
        catch (InvalidDataException)
        {
            return;
        }
        object?[]? answer = await backend.HandleAsync(op, fields, ct).ConfigureAwait(false);
        if (answer == null)
        {
            return;
        }
        byte[] body = Runtime109Codec.Build(reply, answer);
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)),
            "CN115 runtime 1.0.9 reply", ct).ConfigureAwait(false);
    }
}

public static class Runtime109Handlers
{
    public static IReadOnlyList<IGameMessageHandler> Create(IRuntime109Backend? backend = null)
    {
        backend ??= new NullRuntime109Backend();
        List<IGameMessageHandler> handlers = new List<IGameMessageHandler>();
        foreach (ushort op in Runtime109.Requests.Keys)
        {
            handlers.Add(new Runtime109Handler(op, backend));
        }
        return handlers;
    }
}
