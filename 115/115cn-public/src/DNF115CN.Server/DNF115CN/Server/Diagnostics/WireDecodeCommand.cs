#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Server.Diagnostics;

public static class WireDecodeCommand
{
	private const int MaxSampleFrames = 50;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		WriteIndented = true,
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase
	};

	private sealed record IndexChunk(
		long Sequence,
		long ConnectionId,
		string Protocol,
		string Direction,
		long StreamOffset,
		int Length,
		string File);

	private sealed class OpcodeAccumulator
	{
		public required string Protocol { get; init; }
		public required string Direction { get; init; }
		public required string HeaderKind { get; init; }
		public required int Category { get; init; }
		public required int OpCode { get; init; }
		public required string Label { get; init; }
		public long Count { get; set; }
		public long TotalBytes { get; set; }
		public int MinBytes { get; set; } = int.MaxValue;
		public int MaxBytes { get; set; }
		public long CompressedCount { get; set; }
	}

	public sealed record StreamSummary(
		long ConnectionId,
		string Protocol,
		string Direction,
		int ChunkCount,
		long TotalBytes,
		int FrameCount,
		int PendingBytes,
		string? FramingError);

	public sealed record OpcodeStat(
		string Protocol,
		string Direction,
		string HeaderKind,
		int Category,
		int OpCode,
		string Label,
		long Count,
		long TotalBytes,
		int MinBytes,
		int MaxBytes,
		long CompressedCount);

	public sealed record FrameHeaderSample(
		long ConnectionId,
		string Protocol,
		string Direction,
		string HeaderKind,
		int Category,
		int OpCode,
		int Length,
		ushort? Sequence,
		bool? Compressed);

	public sealed record DecodeReport(
		string CaptureDirectory,
		string? RunId,
		string? ClientProfile,
		string? StartedAt,
		int ChunkCount,
		long TotalBytes,
		int TotalFrames,
		int MalformedIndexLines,
		int MissingChunkFiles,
		int FramingErrors,
		StreamSummary[] Streams,
		OpcodeStat[] OpcodeStats,
		FrameHeaderSample[] SampleFrames);

	public static int Run(string captureDir, TextWriter? output = null, TextWriter? error = null)
	{
		TextWriter stdout = output ?? Console.Out;
		TextWriter stderr = error ?? Console.Error;
		if (string.IsNullOrWhiteSpace(captureDir) || !Directory.Exists(captureDir))
		{
			stderr.WriteLine("抓包目录不存在: " + captureDir);
			return 2;
		}
		string indexPath = Path.Combine(captureDir, "index.jsonl");
		if (!File.Exists(indexPath))
		{
			stderr.WriteLine("抓包目录缺少 index.jsonl: " + indexPath);
			return 2;
		}
		try
		{
			DecodeReport report = Decode(captureDir);
			stdout.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
			return 0;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
		{
			stderr.WriteLine("抓包解析失败: " + ex.Message);
			return 2;
		}
	}

	public static DecodeReport Decode(string captureDir)
	{
		string fullDir = Path.GetFullPath(captureDir);
		string dirPrefix = fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
		string indexPath = Path.Combine(fullDir, "index.jsonl");
		if (!File.Exists(indexPath))
		{
			throw new FileNotFoundException("Missing wire capture index.jsonl", indexPath);
		}

		string? runId = null;
		string? clientProfile = null;
		string? startedAt = null;
		string sessionPath = Path.Combine(fullDir, "session.json");
		if (File.Exists(sessionPath))
		{
			try
			{
				using JsonDocument sessionDoc = JsonDocument.Parse(File.ReadAllText(sessionPath));
				JsonElement root = sessionDoc.RootElement;
				if (root.TryGetProperty("runId", out JsonElement r) && r.ValueKind == JsonValueKind.String) runId = r.GetString();
				if (root.TryGetProperty("clientProfile", out JsonElement p) && p.ValueKind == JsonValueKind.String) clientProfile = p.GetString();
				if (root.TryGetProperty("startedAt", out JsonElement s)) startedAt = s.ToString();
			}
			catch (JsonException)
			{
			}
		}

		List<IndexChunk> chunks = new List<IndexChunk>();
		int malformedIndexLines = 0;
		foreach (string rawLine in File.ReadLines(indexPath))
		{
			if (string.IsNullOrWhiteSpace(rawLine))
			{
				continue;
			}
			try
			{
				using JsonDocument doc = JsonDocument.Parse(rawLine);
				JsonElement root = doc.RootElement;
				long seq = root.TryGetProperty("sequence", out JsonElement seqEl) && seqEl.TryGetInt64(out long sVal) ? sVal : 0L;
				long connId = root.TryGetProperty("connectionId", out JsonElement cidEl) && cidEl.TryGetInt64(out long cVal) ? cVal : 0L;
				string proto = root.TryGetProperty("protocol", out JsonElement protoEl) && protoEl.ValueKind == JsonValueKind.String
					? (protoEl.GetString() ?? "unknown").ToLowerInvariant()
					: "unknown";
				string dir = root.TryGetProperty("direction", out JsonElement dirEl) && dirEl.ValueKind == JsonValueKind.String
					? (dirEl.GetString() ?? "UNKNOWN").ToUpperInvariant()
					: "UNKNOWN";
				long streamOffset = root.TryGetProperty("streamOffset", out JsonElement offEl) && offEl.TryGetInt64(out long oVal) ? oVal : 0L;
				int length = root.TryGetProperty("length", out JsonElement lenEl) && lenEl.TryGetInt32(out int lVal) ? lVal : 0;
				string? file = root.TryGetProperty("file", out JsonElement fileEl) && fileEl.ValueKind == JsonValueKind.String ? fileEl.GetString() : null;
				if (string.IsNullOrWhiteSpace(file))
				{
					malformedIndexLines++;
					continue;
				}
				if (runId == null && root.TryGetProperty("runId", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.String)
				{
					runId = rEl.GetString();
				}
				if (clientProfile == null && root.TryGetProperty("clientProfile", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.String)
				{
					clientProfile = pEl.GetString();
				}
				chunks.Add(new IndexChunk(seq, connId, proto, dir, streamOffset, length, file));
			}
			catch (JsonException)
			{
				malformedIndexLines++;
			}
		}

		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats = new();
		List<StreamSummary> streams = new List<StreamSummary>();
		List<FrameHeaderSample> samples = new List<FrameHeaderSample>();
		long totalBytes = 0L;
		int totalFrames = 0;
		int missingChunkFiles = 0;
		int framingErrors = 0;

		foreach (IGrouping<(long ConnectionId, string Protocol, string Direction), IndexChunk> group in chunks
			.GroupBy(c => (c.ConnectionId, c.Protocol, c.Direction))
			.OrderBy(g => g.Key.ConnectionId)
			.ThenBy(g => g.Key.Protocol, StringComparer.Ordinal)
			.ThenBy(g => g.Key.Direction, StringComparer.Ordinal))
		{
			using MemoryStream streamBuffer = new MemoryStream();
			int presentChunks = 0;
			foreach (IndexChunk chunk in group.OrderBy(c => c.StreamOffset).ThenBy(c => c.Sequence))
			{
				string candidatePath = Path.GetFullPath(Path.Combine(fullDir, chunk.File));
				if (!candidatePath.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidatePath))
				{
					missingChunkFiles++;
					continue;
				}
				byte[] payload = File.ReadAllBytes(candidatePath);
				streamBuffer.Write(payload, 0, payload.Length);
				totalBytes += payload.Length;
				presentChunks++;
			}

			byte[] data = streamBuffer.ToArray();
			(int frames, int pending, string? framingError) = DecodeStream(
				group.Key.ConnectionId,
				group.Key.Protocol,
				group.Key.Direction,
				data,
				stats,
				samples);
			totalFrames += frames;
			if (framingError != null)
			{
				framingErrors++;
			}
			streams.Add(new StreamSummary(
				group.Key.ConnectionId,
				group.Key.Protocol,
				group.Key.Direction,
				presentChunks,
				data.Length,
				frames,
				pending,
				framingError));
		}

		OpcodeStat[] orderedStats = stats.Values
			.OrderByDescending(s => s.Count)
			.ThenBy(s => s.Protocol, StringComparer.Ordinal)
			.ThenBy(s => s.Direction, StringComparer.Ordinal)
			.ThenBy(s => s.OpCode)
			.Select(s => new OpcodeStat(
				s.Protocol,
				s.Direction,
				s.HeaderKind,
				s.Category,
				s.OpCode,
				s.Label,
				s.Count,
				s.TotalBytes,
				s.MinBytes == int.MaxValue ? 0 : s.MinBytes,
				s.MaxBytes,
				s.CompressedCount))
			.ToArray();

		return new DecodeReport(
			fullDir,
			runId,
			clientProfile,
			startedAt,
			chunks.Count,
			totalBytes,
			totalFrames,
			malformedIndexLines,
			missingChunkFiles,
			framingErrors,
			streams.ToArray(),
			orderedStats,
			samples.ToArray());
	}

	private static (int Frames, int Pending, string? Error) DecodeStream(
		long connectionId,
		string protocol,
		string direction,
		byte[] data,
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		List<FrameHeaderSample> samples)
	{
		if (data.Length == 0)
		{
			return (0, 0, null);
		}
		if (protocol == "channel")
		{
			return direction == "S2C"
				? DecodeChannelS2C(connectionId, data, stats, samples)
				: DecodeChannelC2S(connectionId, data, stats, samples);
		}
		if (protocol == "game")
		{
			return direction == "S2C"
				? DecodeGameS2C(connectionId, data, stats, samples)
				: DecodeGameC2S(connectionId, data, stats, samples);
		}
		return (0, data.Length, $"Unsupported protocol '{protocol}'");
	}

	private static (int Frames, int Pending, string? Error) DecodeChannelC2S(
		long connectionId,
		byte[] data,
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		List<FrameHeaderSample> samples)
	{
		ChannelFrameSplitter splitter = new ChannelFrameSplitter();
		IReadOnlyList<ChannelFrame> frames = splitter.Feed(data);
		int decoded = 0;
		string? error = null;
		foreach (ChannelFrame frame in frames)
		{
			if (frame.Dialect == ChannelDialect.Unknown)
			{
				error ??= $"Encountered unknown channel frame ({frame.Raw.Length}B)";
				continue;
			}
			decoded++;
			int category = frame.Raw.Length > 0 ? frame.Raw[0] : -1;
			string kind = frame.Dialect.ToString();
			string label = ChannelMsg.Describe(frame.MsgNo);
			RecordStat(stats, "channel", "C2S", kind, category, frame.MsgNo, label, frame.Raw.Length, compressed: false);
			AddSample(samples, connectionId, "channel", "C2S", kind, category, frame.MsgNo, frame.Raw.Length, sequence: null, compressed: null);
		}
		return (decoded, splitter.PendingBytes, error);
	}

	private static (int Frames, int Pending, string? Error) DecodeChannelS2C(
		long connectionId,
		byte[] data,
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		List<FrameHeaderSample> samples)
	{
		int offset = 0;
		int decoded = 0;
		while (data.Length - offset >= 4)
		{
			ReadOnlySpan<byte> span = data.AsSpan(offset);
			if (span.Length >= 6 && (span[0] == ChannelHeader11.ServerCategory || span[0] == ChannelHeader11.ClientCategory) &&
				ChannelHeader11.TryReadLength(span, out int len11) && len11 >= ChannelHeader11.Size && len11 <= ChannelFrameSplitter.MaxFrameSize)
			{
				if (span.Length < len11)
				{
					break;
				}
				int msgNo = span[1];
				RecordStat(stats, "channel", "S2C", nameof(ChannelDialect.Legacy11), span[0], msgNo, ChannelMsg.Describe(msgNo), len11, compressed: false);
				AddSample(samples, connectionId, "channel", "S2C", nameof(ChannelDialect.Legacy11), span[0], msgNo, len11, sequence: null, compressed: null);
				offset += len11;
				decoded++;
				continue;
			}
			if (span.Length >= 7 && span[0] == ChannelHeader13.DefaultClassification &&
				ChannelHeader13.TryReadLength(span, out int len13) && len13 >= ChannelHeader13.Size && len13 <= ChannelFrameSplitter.MaxFrameSize)
			{
				if (span.Length < len13)
				{
					break;
				}
				int msgId = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(1, 2));
				ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(11, 2));
				RecordStat(stats, "channel", "S2C", nameof(ChannelDialect.Upper13), span[0], msgId, ChannelMsg.Describe(msgId), len13, compressed: false);
				AddSample(samples, connectionId, "channel", "S2C", nameof(ChannelDialect.Upper13), span[0], msgId, len13, sequence: seq, compressed: null);
				offset += len13;
				decoded++;
				continue;
			}
			ChannelDialect detected = ChannelFrameSplitter.Detect(span, out int total, out int detectedMsg);
			if (detected != ChannelDialect.Unknown && total <= ChannelFrameSplitter.MaxFrameSize)
			{
				if (span.Length < total)
				{
					break;
				}
				RecordStat(stats, "channel", "S2C", detected.ToString(), span[0], detectedMsg, ChannelMsg.Describe(detectedMsg), total, compressed: false);
				AddSample(samples, connectionId, "channel", "S2C", detected.ToString(), span[0], detectedMsg, total, sequence: null, compressed: null);
				offset += total;
				decoded++;
				continue;
			}
			return (decoded, data.Length - offset, $"Unrecognized channel S2C header at offset {offset} (first byte 0x{span[0]:X2})");
		}
		return (decoded, data.Length - offset, null);
	}

	private static (int Frames, int Pending, string? Error) DecodeGameC2S(
		long connectionId,
		byte[] data,
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		List<FrameHeaderSample> samples)
	{
		int offset = 0;
		int decoded = 0;
		while (data.Length - offset >= GameHeaderC2S.Size)
		{
			ReadOnlySpan<byte> span = data.AsSpan(offset);
			uint rawLen = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(3, 4));
			if (rawLen < GameHeaderC2S.Size || rawLen > GameFrameSplitter.MaxFrameSize)
			{
				return (decoded, data.Length - offset, $"Invalid game C2S frame length {rawLen} at offset {offset}");
			}
			int length = (int)rawLen;
			if (span.Length < length)
			{
				break;
			}
			GameHeaderC2S header = GameHeaderC2S.Parse(span.Slice(0, length));
			string label = $"C2S({header.Category},{header.OpCode})";
			RecordStat(stats, "game", "C2S", "GameHeaderC2S", header.Category, header.OpCode, label, length, compressed: false);
			AddSample(samples, connectionId, "game", "C2S", "GameHeaderC2S", header.Category, header.OpCode, length, header.Sequence, compressed: null);
			offset += length;
			decoded++;
		}
		return (decoded, data.Length - offset, null);
	}

	private static (int Frames, int Pending, string? Error) DecodeGameS2C(
		long connectionId,
		byte[] data,
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		List<FrameHeaderSample> samples)
	{
		const int s2cHeaderSize = 16;
		int offset = 0;
		int decoded = 0;
		while (data.Length - offset >= s2cHeaderSize)
		{
			ReadOnlySpan<byte> span = data.AsSpan(offset);
			uint rawLen = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(3, 4));
			if (rawLen < s2cHeaderSize || rawLen > GameFrameSplitter.MaxFrameSize)
			{
				return (decoded, data.Length - offset, $"Invalid game S2C frame length {rawLen} at offset {offset}");
			}
			int length = (int)rawLen;
			if (span.Length < length)
			{
				break;
			}
			byte category = span[0];
			ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(1, 2));
			bool compressed = span[15] != 0;
			string label = $"S2C({category},{opcode})";
			RecordStat(stats, "game", "S2C", "GameHeaderS2C", category, opcode, label, length, compressed);
			AddSample(samples, connectionId, "game", "S2C", "GameHeaderS2C", category, opcode, length, sequence: null, compressed);
			offset += length;
			decoded++;
		}
		return (decoded, data.Length - offset, null);
	}

	private static void RecordStat(
		Dictionary<(string Protocol, string Direction, string HeaderKind, int Category, int OpCode), OpcodeAccumulator> stats,
		string protocol,
		string direction,
		string headerKind,
		int category,
		int opcode,
		string label,
		int length,
		bool compressed)
	{
		var key = (protocol, direction, headerKind, category, opcode);
		if (!stats.TryGetValue(key, out OpcodeAccumulator? acc))
		{
			acc = new OpcodeAccumulator
			{
				Protocol = protocol,
				Direction = direction,
				HeaderKind = headerKind,
				Category = category,
				OpCode = opcode,
				Label = label
			};
			stats[key] = acc;
		}
		acc.Count++;
		acc.TotalBytes += length;
		if (length < acc.MinBytes) acc.MinBytes = length;
		if (length > acc.MaxBytes) acc.MaxBytes = length;
		if (compressed) acc.CompressedCount++;
	}

	private static void AddSample(
		List<FrameHeaderSample> samples,
		long connectionId,
		string protocol,
		string direction,
		string headerKind,
		int category,
		int opcode,
		int length,
		ushort? sequence,
		bool? compressed)
	{
		if (samples.Count < MaxSampleFrames)
		{
			samples.Add(new FrameHeaderSample(connectionId, protocol, direction, headerKind, category, opcode, length, sequence, compressed));
		}
	}
}
