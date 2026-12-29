using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DNF115CN.Server.Diagnostics;

public sealed class WireCapture : IDisposable
{
	private readonly Lock _gate = new Lock();

	private readonly string _directory;

	private readonly StreamWriter _index;

	private long _sequence;

	public string RunId { get; } = $"wire-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}";

	public string ClientProfile { get; }

	public WireCapture(string logDirectory, string clientProfile)
	{
		ClientProfile = clientProfile;
		_directory = Path.Combine(logDirectory, RunId);
		Directory.CreateDirectory(_directory);
		_index = new StreamWriter(Path.Combine(_directory, "index.jsonl"), append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
		{
			AutoFlush = true
		};
		File.WriteAllText(Path.Combine(_directory, "session.json"), JsonSerializer.Serialize(new
		{
			runId = RunId,
			clientProfile = clientProfile,
			startedAt = DateTimeOffset.UtcNow,
			formatVersion = 1,
			transport = "TCP chunks; concatenate by connectionId/direction and streamOffset",
			scope = "Traffic accepted/sent by this local server, not external game traffic"
		}));
	}

	public void Record(long connectionId, string protocol, string direction, long streamOffset, string local, string remote, ReadOnlySpan<byte> data)
	{
		using (_gate.EnterScope())
		{
			long num = ++_sequence;
			string text = $"{num:D8}-c{connectionId}-{direction}.bin";
			using (FileStream fileStream = new FileStream(Path.Combine(_directory, text), FileMode.CreateNew, FileAccess.Write))
			{
				fileStream.Write(data);
			}
			_index.WriteLine(JsonSerializer.Serialize(new
			{
				runId = RunId,
				clientProfile = ClientProfile,
				sequence = num,
				time = DateTimeOffset.UtcNow,
				connectionId = connectionId,
				protocol = protocol,
				direction = direction,
				streamOffset = streamOffset,
				local = local,
				remote = remote,
				length = data.Length,
				sha256 = Convert.ToHexString(SHA256.HashData(data)),
				file = text
			}));
		}
	}

	public void Dispose()
	{
		using (_gate.EnterScope())
		{
			_index.Dispose();
		}
	}
}
