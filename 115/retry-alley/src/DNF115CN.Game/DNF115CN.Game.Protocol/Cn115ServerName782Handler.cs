#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current-client C2S 782 name negotiation. The sender proves tag:u8, marker:u8=90,
/// count:u8, then repeated u32-LE-length-prefixed byte strings. The S2C consumer
/// reads the same three-byte header and bounded strings only on callback status 0.
/// [SERVER_POLICY] Return only submitted names present in the active local channel
/// catalog; no legacy captured one-byte shortcut or arbitrary client-name echo.
/// </summary>
public sealed class Cn115ServerName782Handler(ChannelCatalog catalog, IProtocolLog log) : IGameMessageHandler
{
	public const ushort RequestOpCode = 782;
	private const byte Marker = 90;
	private const int MaximumRequestBody = 4096;
	private const int MaximumRequestNameBytes = 1024;
	private const int MaximumResponseNameBytesExclusive = 30;
	private const int MaximumZeroPadding = 31;
	private static readonly Encoding NativeText = CreateNativeText();

	public byte Category => 1;
	public ushort OpCode => RequestOpCode;

	private static Encoding CreateNativeText()
	{
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
	}

	public static bool TryBuildReplyPayload(ReadOnlySpan<byte> request, ChannelCatalog catalog,
		out byte[] response, out int acceptedCount, out string error)
	{
		ArgumentNullException.ThrowIfNull(catalog);
		List<string> names = new();
		foreach (ChannelServer server in catalog.Servers)
		{
			names.Add(server.WireName);
			names.Add(server.DisplayName);
			foreach (ChannelEndpoint channel in server.Channels)
				names.Add(channel.WireName);
		}
		return TryBuildReplyPayload(request, names, out response, out acceptedCount, out error);
	}

	/// <summary>Build a structurally valid current-client reply for tests and deterministic replay.</summary>
	public static bool TryBuildReplyPayload(ReadOnlySpan<byte> request, IReadOnlyCollection<string> configuredNames,
		out byte[] response, out int acceptedCount, out string error)
	{
		ArgumentNullException.ThrowIfNull(configuredNames);
		response = Array.Empty<byte>();
		acceptedCount = 0;
		error = string.Empty;
		if (request.Length is < 3 or > MaximumRequestBody)
			return Fail("body length outside 3..4096", out error);
		if (request[1] != Marker)
			return Fail("marker byte is not 90", out error);

		HashSet<string> allowed = new(StringComparer.Ordinal);
		foreach (string? name in configuredNames)
		{
			if (string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0)
				continue;
			try
			{
				byte[] bytes = NativeText.GetBytes(name);
				if (bytes.Length is > 0 and < MaximumResponseNameBytesExclusive)
					allowed.Add(Convert.ToHexString(bytes));
			}
			catch (EncoderFallbackException)
			{
				// Skip local aliases that cannot be represented in the current ANSI code page.
			}
		}

		int count = request[2];
		int offset = 3;
		List<byte[]> accepted = new(Math.Min(count, 32));
		HashSet<string> seen = new(StringComparer.Ordinal);
		for (int i = 0; i < count; i++)
		{
			if (request.Length - offset < sizeof(uint))
				return Fail($"row {i} missing u32 length", out error);
			uint length = BinaryPrimitives.ReadUInt32LittleEndian(request.Slice(offset, sizeof(uint)));
			offset += sizeof(uint);
			if (length > MaximumRequestNameBytes)
				return Fail($"row {i} length exceeds {MaximumRequestNameBytes}", out error);
			if (length > (uint)(request.Length - offset))
				return Fail($"row {i} length exceeds remaining body", out error);
			ReadOnlySpan<byte> bytes = request.Slice(offset, checked((int)length));
			offset += checked((int)length);
			if (bytes.IndexOf((byte)0) >= 0)
				return Fail($"row {i} contains embedded NUL", out error);
			string hex = Convert.ToHexString(bytes);
			if (bytes.Length is > 0 and < MaximumResponseNameBytesExclusive
				&& allowed.Contains(hex) && seen.Add(hex))
			{
				accepted.Add(bytes.ToArray());
			}
		}

		int padding = request.Length - offset;
		if (padding > MaximumZeroPadding)
			return Fail($"trailing padding {padding} exceeds {MaximumZeroPadding}", out error);
		foreach (byte value in request[offset..])
		{
			if (value != 0)
				return Fail("nonzero trailing bytes after request rows", out error);
		}

		using MemoryStream stream = new();
		using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
		{
			writer.Write(request[0]);
			writer.Write(Marker);
			writer.Write(checked((byte)accepted.Count));
			foreach (byte[] name in accepted)
			{
				writer.Write(checked((uint)name.Length));
				writer.Write(name);
			}
		}
		response = stream.ToArray();
		acceptedCount = accepted.Count;
		return true;

		static bool Fail(string message, out string result)
		{
			result = message;
			return false;
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < 13)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP26", "C782 rejected frame shorter than the 13-byte header", connection.ConnectionId);
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP26", "C782 reply withheld: current CN115 key material unavailable", connection.ConnectionId);
			return;
		}

		byte[] request;
		try
		{
			request = Cn115PacketCipher.Transform(keys, RequestOpCode, frame.Span[13..], encrypt: false);
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP26", $"C782 request decrypt failed: {ex.GetType().Name}", connection.ConnectionId);
			return;
		}

		if (!TryBuildReplyPayload(request, catalog, out byte[] response, out int accepted, out string error))
		{
			log.Write(ProtocolLogLevel.Warn, "GAP26", $"C782 malformed request withheld: {error}", connection.ConnectionId);
			return;
		}

		try
		{
			await Cn115AvatarFamilyWire.SendAsync(connection, RequestOpCode, response,
				$"C782 local ChannelCatalog negotiation matched={accepted}", ct).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "GAP26", $"C782 reply tag={request[0]} marker={Marker} accepted={accepted} plaintext={response.Length}B; no persistent state mutation", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP26", $"C782 reply send failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}
}
