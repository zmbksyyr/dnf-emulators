using System.Runtime.Versioning;
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed class GmPipeHost
{
	private sealed record GmRequest(string Operation, JsonElement Payload);

	private sealed record GmReply(bool Success, object? Data, string? Error);

	private const int MaxRequestBytes = 65536;

	private const int MaxResponseBytes = 8388608;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly string _root;

	private readonly GmApplication _app;

	private readonly FileLog _log;

	private readonly CancellationTokenSource _stopped = new CancellationTokenSource();

	private Task? _loop;

	public string StorePath => Path.Combine(_root, "state", "store.json");

	public GmPipeHost(string root, GmApplication app, FileLog log)
	{
		_root = root;
		_app = app;
		_log = log;
	}

	public static string PipeName(string storePath)
	{
		string s = Path.GetFullPath(storePath).ToUpperInvariant();
		return "DNF100-GM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).Substring(0, 24);
	}

	// 非 Windows 上用 Unix 域套接字，路径同样由 store.json 路径推导，GM Web 侧可自行计算。
	public static string SocketPath(string storePath) =>
		Path.Combine(Path.GetTempPath(), PipeName(storePath) + ".sock");

	public void Start()
	{
		if (OperatingSystem.IsWindows())
		{
			_loop = LoopAsync(_stopped.Token);
		}
		else
		{
			_loop = UnixLoopAsync(_stopped.Token);
		}
	}

	public async Task StopAsync()
	{
		_stopped.Cancel();
		if (_loop != null)
		{
			try
			{
				await _loop;
			}
			catch (OperationCanceledException)
			{
			}
		}
		_stopped.Dispose();
	}

	[SupportedOSPlatform("windows")]
	private NamedPipeServerStream CreatePipe()
	{
		SecurityIdentifier securityIdentifier = WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("Missing Windows user SID.");
		PipeSecurity pipeSecurity = new PipeSecurity();
		pipeSecurity.SetOwner(securityIdentifier);
		pipeSecurity.AddAccessRule(new PipeAccessRule(securityIdentifier, PipeAccessRights.FullControl, AccessControlType.Allow));
		return NamedPipeServerStreamAcl.Create(PipeName(StorePath), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, pipeSecurity);
	}

	[SupportedOSPlatform("windows")]
	private async Task LoopAsync(CancellationToken ct)
	{
		NamedPipeServerStream pipe;
		try
		{
			pipe = CreatePipe();
		}
		catch (Exception ex)
		{
			_log.Write("gm pipe unavailable: " + ex.Message);
			return;
		}
		try
		{
			while (!ct.IsCancellationRequested)
			{
				using (pipe)
				{
					_ = 1;
					try
					{
						await pipe.WaitForConnectionAsync(ct);
						await HandleOneAsync(pipe, ct);
					}
					catch (OperationCanceledException) when (ct.IsCancellationRequested)
					{
						break;
					}
					catch (Exception ex3) when ((ex3 is IOException || ex3 is OperationCanceledException || ex3 is UnauthorizedAccessException || ex3 is JsonException || ex3 is InvalidDataException) ? true : false)
					{
						_log.Write("gm connection closed: " + ex3.Message);
					}
				}
				if (!ct.IsCancellationRequested)
				{
					pipe = CreatePipe();
				}
			}
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
		}
		catch (Exception ex5)
		{
			_log.Write("gm pipe listener stopped: " + ex5.Message);
		}
		finally
		{
			pipe.Dispose();
		}
	}

	private async Task UnixLoopAsync(CancellationToken ct)
	{
		string path = SocketPath(StorePath);
		try
		{
			if (File.Exists(path)) File.Delete(path);
		}
		catch (Exception ex)
		{
			_log.Write("gm socket stale file cleanup failed: " + ex.Message);
		}
		using Socket socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		try
		{
			socket.Bind(new UnixDomainSocketEndPoint(path));
			socket.Listen(1);
		}
		catch (Exception ex)
		{
			_log.Write("gm socket unavailable: " + ex.Message);
			return;
		}
		if (!OperatingSystem.IsWindows())
		{
			try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
			catch { }
		}
		_log.Write("gm pipe listening name=" + Path.GetFileName(path) + " platform=unix");
		try
		{
			while (!ct.IsCancellationRequested)
			{
				using Socket connection = await socket.AcceptAsync(ct);
				try
				{
					using NetworkStream stream = new NetworkStream(connection, ownsSocket: false);
					await HandleOneAsync(stream, ct);
				}
				catch (Exception ex) when (ex is IOException || ex is SocketException || ex is OperationCanceledException || ex is JsonException || ex is InvalidDataException)
				{
					_log.Write("gm connection closed: " + ex.Message);
				}
			}
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			_log.Write("gm socket listener stopped: " + ex.Message);
		}
		finally
		{
			try { File.Delete(path); }
			catch { }
		}
	}

	private async Task HandleOneAsync(Stream pipe, CancellationToken ct)
	{
		using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		deadline.CancelAfter(TimeSpan.FromSeconds(15L));
		GmRequest gmRequest = JsonSerializer.Deserialize<GmRequest>(await ReadFrameAsync(pipe, 65536, deadline.Token), Json) ?? throw new InvalidDataException("Empty GM request.");
		if (string.IsNullOrWhiteSpace(gmRequest.Operation))
		{
			throw new InvalidDataException("GM request needs an operation.");
		}
		GmReply value;
		try
		{
			object? data = await _app.Dispatch(gmRequest.Operation, gmRequest.Payload.Clone());
			// Keep polling quiet without suppressing errors or successful changes.
			if (gmRequest.Operation is not ("status" or "characters" or "events-status" or "town-robots-status"))
				_log.Write("gm " + gmRequest.Operation + " ok");
			value = new GmReply(Success: true, data, null);
		}
		catch (Exception ex)
		{
			_log.Write("gm " + gmRequest.Operation + " error=" + ex.Message);
			value = new GmReply(Success: false, null, ex.Message);
		}
		deadline.CancelAfter(TimeSpan.FromSeconds(15L));
		await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(value, Json), 8388608, deadline.Token);
	}

	private static async Task<byte[]> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken ct)
	{
		byte[] lenBuf = new byte[4];
		await ReadExactAsync(stream, lenBuf, ct);
		int num = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
		if (num <= 0 || num > maxBytes)
		{
			throw new InvalidDataException($"GM frame length {num} out of range (max {maxBytes}).");
		}
		byte[] body = new byte[num];
		await ReadExactAsync(stream, body, ct);
		return body;
	}

	private static async Task WriteFrameAsync(Stream stream, byte[] body, int maxBytes, CancellationToken ct)
	{
		if (body.Length > maxBytes)
		{
			throw new InvalidDataException($"GM reply too large: {body.Length} bytes (max {maxBytes}).");
		}
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, body.Length);
		await stream.WriteAsync(array, ct);
		await stream.WriteAsync(body, ct);
		await stream.FlushAsync(ct);
	}

	private static async Task ReadExactAsync(Stream stream, byte[] buf, CancellationToken ct)
	{
		int num;
		for (int read = 0; read < buf.Length; read += num)
		{
			num = await stream.ReadAsync(buf.AsMemory(read), ct);
			if (num == 0)
			{
				throw new IOException("GM connection closed mid-frame.");
			}
		}
	}
}
