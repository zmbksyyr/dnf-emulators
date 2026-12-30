#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Current CN115 C943 notice provider, not a silent gap observer.</summary>
public sealed class Cn115Notice943Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 943;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public const int MaximumCatalogBytes = 131072;
    public const int MaximumRows = 32;
    private static readonly Encoding WireText = CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public sealed record Notice(uint Revision, string Text, string Link);
    public sealed record Catalog(ushort Category, Notice[] Entries);

    // [SERVER_POLICY] The operator-maintained catalog is authoritative local
    // notice content. The exact-client wire proves TWO bounded byte strings,
    // not their factory business names; this server designates text then link.
    // No remote content, private peer data, or fake zero-list success is used.
    public static Catalog Load(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length is <= 0 or > MaximumCatalogBytes)
            throw new InvalidDataException("Notice catalog size out of bounds");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        Catalog catalog = JsonSerializer.Deserialize<Catalog>(bytes,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, MaxDepth = 8 })
            ?? throw new InvalidDataException("Notice catalog missing");
        if (catalog.Entries is null || catalog.Entries.Length > MaximumRows)
            throw new InvalidDataException("Notice row count out of bounds");
        HashSet<uint> seen = new();
        foreach (Notice row in catalog.Entries)
        {
            if (row is null || row.Revision == 0 || !seen.Add(row.Revision))
                throw new InvalidDataException("Notice revisions must be unique and nonzero");
            ValidateText(row.Text, 512);
            ValidateText(row.Link, 1024);
            if (!Uri.TryCreate(row.Link, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidDataException("Notice link must be an absolute HTTP(S) URI");
        }
        return catalog;
    }

    private static byte[] ValidateText(string text, int exclusiveBound)
    {
        if (string.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0)
            throw new InvalidDataException("Notice strings must be nonempty and NUL-free");
        byte[] value = WireText.GetBytes(text);
        if (value.Length >= exclusiveBound)
            throw new InvalidDataException("Notice string exceeds the current-client bound");
        return value;
    }

    public static bool IsRequest(ReadOnlySpan<byte> body)
    {
        // 14532CE48 writes EXACTLY 3 bytes. The first byte is opaque;
        // 14532CDE6/14532CE26 set the following u16 to zero. Cipher slot5
        // pads it to 8 bytes, with no extra aligned block permitted.
        return (body.Length == 3 || body.Length == 8)
            && body[1] == 0 && body[2] == 0
            && body[3..].IndexOfAnyExcept((byte)0) < 0;
    }

    public static byte[] Build(Catalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.Entries is null || catalog.Entries.Length > MaximumRows)
            throw new InvalidDataException("Notice row count out of bounds");
        using MemoryStream output = new();
        using BinaryWriter writer = new(output, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)1); // dispatcher success envelope
        writer.Write(0u); // current 144F6E940 first u32: zero selects list branch
        writer.Write(catalog.Category);
        writer.Write((uint)catalog.Entries.Length);
        foreach (Notice row in catalog.Entries.OrderBy(n => n.Revision))
        {
            writer.Write(row.Revision);
            byte[] first = ValidateText(row.Text, 512), second = ValidateText(row.Link, 1024);
            writer.Write((uint)first.Length); writer.Write(first);
            writer.Write((uint)second.Length); writer.Write(second);
        }
        return output.ToArray();
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not > 0 || connection.Session.SelectedCharacterId is not > 0)
            return;
        byte[] reply = new byte[] { 0 }; // false envelope: client callback performs no payload reads
        string outcome;
        try
        {
            byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            if (!IsRequest(body)) throw new InvalidDataException("C943 requires 3B opaque-tag/zero-u16 with zero block padding");
            string path = Environment.GetEnvironmentVariable("DFO_CN115_NOTICE_CATALOG")
                ?? Path.Combine(AppContext.BaseDirectory, "config", "cn115-notices.json");
            Catalog catalog = Load(path);
            reply = Build(catalog);
            outcome = $"C943 notices rows={catalog.Entries.Length} category={catalog.Category} opaqueRequestTag={body[0]}";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or OverflowException)
        {
            outcome = $"C943 rejected {ex.GetType().Name}: {ex.Message}";
        }
        log.Write(reply[0] == 1 ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn,
            "NOTICE943", outcome, connection.ConnectionId);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
            Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, OpCode, reply, encrypt: true)),
            "CN115 C943 authoritative notice catalog", ct).ConfigureAwait(false);
    }
}
