using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DNF115CN.Game.Protocol109;

/// <summary>
/// Builds and parses the request bodies described by <see cref="ProtocolMatrixLayouts"/>.
/// Field order and widths come from the client RE matrix. Strings are written as
/// a u32 byte length followed by UTF-8 bytes, matching the 1.0.3 naming frames;
/// if a specific 1.0.9 command uses UTF-16, change <see cref="WriteString"/> only.
/// </summary>
public static class ProtocolPacketBuilder
{
    public static byte[] BuildZero(ProtocolMatrixLayouts.Layout layout)
    {
        return new byte[Math.Max(0, layout.ZeroBodyLength)];
    }

    public static byte[] Build(ProtocolMatrixLayouts.Layout layout, params object?[] values)
    {
        using MemoryStream stream = new MemoryStream();
        using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        int index = 0;
        foreach (ProtocolMatrixLayouts.FieldSpec field in layout.Spec)
        {
            object? value = index < values.Length ? values[index++] : null;
            switch (field.Kind)
            {
                case ProtocolMatrixLayouts.FieldKind.U8:
                    writer.Write(Convert.ToByte(value ?? 0));
                    break;
                case ProtocolMatrixLayouts.FieldKind.U16:
                    writer.Write(Convert.ToUInt16(value ?? 0));
                    break;
                case ProtocolMatrixLayouts.FieldKind.U32:
                    writer.Write(Convert.ToUInt32(value ?? 0));
                    break;
                case ProtocolMatrixLayouts.FieldKind.U64:
                    writer.Write(Convert.ToUInt64(value ?? 0));
                    break;
                case ProtocolMatrixLayouts.FieldKind.WString:
                case ProtocolMatrixLayouts.FieldKind.String:
                    WriteString(writer, value as string ?? string.Empty);
                    break;
                case ProtocolMatrixLayouts.FieldKind.Raw:
                    byte[] raw = value as byte[] ?? new byte[field.Size];
                    if (raw.Length != field.Size)
                    {
                        throw new ArgumentException($"raw field needs {field.Size} bytes, got {raw.Length}");
                    }
                    writer.Write(raw);
                    break;
                case ProtocolMatrixLayouts.FieldKind.Var:
                    writer.Write(value as byte[] ?? Array.Empty<byte>());
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        return stream.ToArray();
    }

    public static object?[] Parse(ProtocolMatrixLayouts.Layout layout, ReadOnlySpan<byte> body)
    {
        List<object?> values = new List<object?>();
        int offset = 0;
        foreach (ProtocolMatrixLayouts.FieldSpec field in layout.Spec)
        {
            switch (field.Kind)
            {
                case ProtocolMatrixLayouts.FieldKind.U8:
                    Require(body, offset, 1);
                    values.Add(body[offset]);
                    offset += 1;
                    break;
                case ProtocolMatrixLayouts.FieldKind.U16:
                    Require(body, offset, 2);
                    values.Add((ushort)(body[offset] | (body[offset + 1] << 8)));
                    offset += 2;
                    break;
                case ProtocolMatrixLayouts.FieldKind.U32:
                    Require(body, offset, 4);
                    values.Add((uint)(body[offset] | (body[offset + 1] << 8) |
                                      (body[offset + 2] << 16) | (body[offset + 3] << 24)));
                    offset += 4;
                    break;
                case ProtocolMatrixLayouts.FieldKind.U64:
                    Require(body, offset, 8);
                    ulong low = (uint)(body[offset] | (body[offset + 1] << 8) |
                                       (body[offset + 2] << 16) | (body[offset + 3] << 24));
                    ulong high = (uint)(body[offset + 4] | (body[offset + 5] << 8) |
                                        (body[offset + 6] << 16) | (body[offset + 7] << 24));
                    values.Add(low | (high << 32));
                    offset += 8;
                    break;
                case ProtocolMatrixLayouts.FieldKind.WString:
                case ProtocolMatrixLayouts.FieldKind.String:
                    Require(body, offset, 4);
                    int length = (int)(body[offset] | (body[offset + 1] << 8) |
                                       (body[offset + 2] << 16) | (body[offset + 3] << 24));
                    offset += 4;
                    Require(body, offset, length);
                    values.Add(Encoding.UTF8.GetString(body.Slice(offset, length)));
                    offset += length;
                    break;
                case ProtocolMatrixLayouts.FieldKind.Raw:
                    Require(body, offset, field.Size);
                    values.Add(body.Slice(offset, field.Size).ToArray());
                    offset += field.Size;
                    break;
                case ProtocolMatrixLayouts.FieldKind.Var:
                    values.Add(body.Slice(offset).ToArray());
                    offset = body.Length;
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
        return values.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((uint)bytes.Length);
        writer.Write(bytes);
    }

    private static void Require(ReadOnlySpan<byte> body, int offset, int size)
    {
        if (offset < 0 || size < 0 || offset + size > body.Length)
        {
            throw new InvalidDataException($"body too short at {offset} for {size} bytes (len {body.Length})");
        }
    }
}
