using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Server.Configuration;

namespace DNF115CN.Server.Diagnostics;

public static class GmNativeRuntime
{
	public sealed record Status(bool Connected, string Note, uint ProcessId = 0u, uint Phase = 0u, uint Capabilities = 0u, uint Dungeon = 0u, uint Actors = 0u, bool PotionDisplay = false);

	private static readonly Status Missing = new Status(Connected: false, "尚未发现当前客户端的 GM 运行模块；请通过本次发布的登录器启动游戏。");

	public static Action<string>? Trace { get; set; }

	public static Func<bool> BindPotionDisplay(ServerConfig config, IPEndPoint client, IPEndPoint server)
	{
		return new PotionDisplayProbe(config, client, server).Read;
	}

	/// <summary>客户端 GM 药水显示就绪探针：后台定频刷新，前台零阻塞读取；60 秒无读取自动休眠并在下次 Read 时按需唤醒。</summary>
	private sealed class PotionDisplayProbe
	{
		private readonly ServerConfig _config;
		private readonly IPEndPoint _client;
		private readonly IPEndPoint _server;
		private readonly string? _expectedPath;
		private long _ready;
		private long _lastAccess = Environment.TickCount64;
		private int _loopRunning;
		private uint _pid;
		private long _pidCheckedAt = -100000L;
		private bool _moduleVerified;
		private MemoryMappedFile? _map;
		private MemoryMappedViewAccessor? _view;
		private readonly byte[] _buffer = new byte[72];
		private int _misses;
		private double _openMs;
		private double _viewMs;

		public PotionDisplayProbe(ServerConfig config, IPEndPoint client, IPEndPoint server)
		{
			_config = config;
			_client = client;
			_server = server;
			_expectedPath = string.IsNullOrWhiteSpace(config.ClientDirectory) ? null : Path.GetFullPath(Path.Combine(config.ClientDirectory, "DNF.exe"));
			if (OperatingSystem.IsWindows() && _expectedPath != null)
			{
				_loopRunning = 1;
				_ = Task.Run(RefreshLoopAsync);
			}
		}

		public bool Read()
		{
			Volatile.Write(ref _lastAccess, Environment.TickCount64);
			if (Volatile.Read(ref _loopRunning) == 0 && OperatingSystem.IsWindows() && _expectedPath != null &&
				Interlocked.CompareExchange(ref _loopRunning, 1, 0) == 0)
			{
				_ = Task.Run(RefreshLoopAsync);
			}
			return Volatile.Read(ref _ready) != 0;
		}

		private async Task RefreshLoopAsync()
		{
			try
			{
				while (Environment.TickCount64 - Volatile.Read(ref _lastAccess) < 60000)
				{
					try
					{
						Probe();
					}
					catch (Exception)
					{
					}
					try
					{
						await Task.Delay(1000).ConfigureAwait(false);
					}
					catch (Exception)
					{
						break;
					}
				}
			}
			finally
			{
				CloseHandles();
				_pid = 0u;
				_moduleVerified = false;
				Volatile.Write(ref _loopRunning, 0);
				if (Environment.TickCount64 - Volatile.Read(ref _lastAccess) < 60000 &&
					OperatingSystem.IsWindows() && _expectedPath != null &&
					Interlocked.CompareExchange(ref _loopRunning, 1, 0) == 0)
				{
					_ = Task.Run(RefreshLoopAsync);
				}
			}
		}

		private void Probe()
		{
			long started = Stopwatch.GetTimestamp();
			double pidMs = 0.0;
			double readMs = 0.0;
			bool ready = false;
			if (OperatingSystem.IsWindows() && _expectedPath != null)
			{
				long tickCount = Environment.TickCount64;
				if (_pid == 0 || tickCount - _pidCheckedAt >= 30000)
				{
					_pidCheckedAt = tickCount;
					_pid = LocalTcpOwner.Find(_client, _server) ?? 0u;
					_moduleVerified = false;
					CloseHandles();
					pidMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
				}
				uint pid = _pid;
				if (pid != 0 && pid <= int.MaxValue)
				{
					long readStart = Stopwatch.GetTimestamp();
					try
					{
						ready = ReadCached(pid);
					}
					catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
					{
						CloseHandles();
						_pid = 0u;
						_moduleVerified = false;
					}
					readMs = Stopwatch.GetElapsedTime(readStart).TotalMilliseconds;
				}
			}
			Volatile.Write(ref _ready, ready ? 1L : 0L);
			double totalMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			if (totalMs >= 100.0)
			{
				Trace?.Invoke(FormattableString.Invariant($"pid={pidMs:F1} read={readMs:F1} total={totalMs:F1} open={_openMs:F1} view={_viewMs:F1} ready={(ready ? 1 : 0)}"));
			}
		}

		private bool ReadCached(uint pid)
		{
			if (!OperatingSystem.IsWindows())
			{
				return false;
			}
			if (!_moduleVerified)
			{
				using Process process = Process.GetProcessById((int)pid);
				if (!string.Equals(process.MainModule?.FileName, _expectedPath, StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
				_moduleVerified = true;
			}
			if (_view == null)
			{
				long openStart = Stopwatch.GetTimestamp();
				_map = MemoryMappedFile.OpenExisting($"Local\\DNF115CN.GM.Runtime.{pid}", MemoryMappedFileRights.Read);
				_view = _map.CreateViewAccessor(0L, 72L, MemoryMappedFileAccess.Read);
				_openMs = Stopwatch.GetElapsedTime(openStart).TotalMilliseconds;
				_misses = 0;
			}
			long viewStart = Stopwatch.GetTimestamp();
			uint first = _view.ReadUInt32(24L);
			_view.ReadArray(0L, _buffer, 0, 72);
			uint second = _view.ReadUInt32(24L);
			if (first != second || (first & 1) != 0)
			{
				_misses = 0;
				_viewMs = Stopwatch.GetElapsedTime(viewStart).TotalMilliseconds;
				return false;
			}
			Status? status = Decode(_buffer, pid, (uint)_config.HttpPort, (ulong)Environment.TickCount64);
			_viewMs = Stopwatch.GetElapsedTime(viewStart).TotalMilliseconds;
			if (status == null)
			{
				if (++_misses >= 30)
				{
					CloseHandles();
					_misses = 0;
				}
				return false;
			}
			_misses = 0;
			return status.PotionDisplay;
		}

		private void CloseHandles()
		{
			_view?.Dispose();
			_view = null;
			_map?.Dispose();
			_map = null;
		}
	}

	public static Status Read(ServerConfig config)
	{
		if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(config.ClientDirectory))
		{
			return Missing;
		}
		string fullPath = Path.GetFullPath(Path.Combine(config.ClientDirectory, "DNF.exe"));
		Status result = Missing;
		Process[] processesByName = Process.GetProcessesByName("DNF");
		foreach (Process process in processesByName)
		{
			using (process)
			{
				Status status = ReadProcess(process, fullPath, config.HttpPort);
				if ((object)status != null)
				{
					if (status.Connected)
					{
						return status;
					}
					result = status;
				}
			}
		}
		return result;
	}

	private static Status? ReadProcess(Process process, string expected, int port)
	{
		if (!OperatingSystem.IsWindows())
		{
			return null;
		}
		try
		{
			if (!string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			using MemoryMappedFile memoryMappedFile = MemoryMappedFile.OpenExisting($"Local\\DNF115CN.GM.Runtime.{process.Id}", MemoryMappedFileRights.Read);
			using MemoryMappedViewAccessor memoryMappedViewAccessor = memoryMappedFile.CreateViewAccessor(0L, 72L, MemoryMappedFileAccess.Read);
			uint num = memoryMappedViewAccessor.ReadUInt32(24L);
			byte[] array = new byte[72];
			memoryMappedViewAccessor.ReadArray(0L, array, 0, array.Length);
			uint num2 = memoryMappedViewAccessor.ReadUInt32(24L);
			if (num != num2 || (num & 1) != 0)
			{
				return null;
			}
			return Decode(array, (uint)process.Id, (uint)port, (ulong)Environment.TickCount64);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception) ? true : false)
		{
			return null;
		}
	}

	public static Status? Decode(ReadOnlySpan<byte> bytes, uint processId, uint httpPort, ulong now)
	{
		if (bytes.Length != 72 || !bytes.Slice(0, 8).SequenceEqual("CNGMR001"u8))
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(8));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12));
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(16));
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(20));
		uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(24));
		uint num6 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(28));
		uint num7 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(32));
		uint dungeon = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(36));
		uint actors = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(40));
		uint num8 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(44));
		ulong num9 = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(48));
		ulong num10 = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(56));
		bool flag = num != 1 || num2 != 72 || num3 != processId || num6 != httpPort || (num5 & 1) != 0;
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((num4 < 1 || num4 > 5) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			return null;
		}
		bool flag4 = num9 <= now && now - num9 <= 3000;
		bool flag5 = ((num4 == 2) & flag4) && num8 == 1 && num10 <= now && now - num10 <= 1500 && (num7 & 0x3F) == 63;
		string text;
		if (flag5)
		{
			text = "已连接当前客户端：生命、血条、攻防、速度、AI 与硬直参数可在当前实例应用；原生机制改写的字段会停止接管。";
		}
		else
		{
			string text2;
			switch (num4)
			{
			case 1u:
				text2 = "GM 运行模块正在核对当前客户端代码。";
				break;
			case 3u:
				text2 = "客户端代码与已验证的 DOF 115 台改 运行模块不匹配，未安装调整。";
				break;
			case 4u:
				text2 = "GM 运行模块安装未完成，请检查本次启动记录。";
				break;
			case 5u:
				text2 = "GM 运行模块启动配置无效。";
				break;
			case 2u:
				if (flag4 && (num7 & 0x3F) != 63)
				{
					text2 = "当前客户端的 GM 运行模块缺少本次功能，请通过更新后的登录器重新启动游戏。";
					break;
				}
				goto default;
			default:
				text2 = "GM 规则连接已中断；仍由模块管理的存活怪物字段将在下次原生读取时恢复。";
				break;
			}
			text = text2;
		}
		string note = text;
		bool potionDisplay = ((num4 == 2) & flag4) && (num7 & 0x20) != 0;
		return new Status(flag5, note, num3, num4, num7, dungeon, actors, potionDisplay);
	}
}
