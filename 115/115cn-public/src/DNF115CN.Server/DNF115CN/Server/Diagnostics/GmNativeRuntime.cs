using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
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

	public static PotionDisplayMonitor CreatePotionDisplayMonitor(ServerConfig config)
	{
		return new PotionDisplayMonitor(config);
	}

	/// <summary>
	/// 全服共享的客户端 GM 药水显示探针：所有连接共用一个后台循环，每次只抓取一次系统 TCP 表，
	/// 同一客户端 PID 的共享内存只读取一次；连接空闲 60 秒后自动移除条目，无活跃连接时循环自动退出。
	/// </summary>
	public sealed class PotionDisplayMonitor
	{
		private const long IdleTimeoutMs = 60000L;

		internal sealed class Entry(long id, IPEndPoint client, IPEndPoint server)
		{
			public readonly long Id = id;

			public readonly IPEndPoint Client = client;

			public readonly IPEndPoint Server = server;

			public long LastAccess = Environment.TickCount64;

			public long PidCheckedAt = long.MinValue / 2;

			public uint Pid;

			public int Ready;
		}

		public sealed class Binding
		{
			private readonly PotionDisplayMonitor? _owner;

			private readonly Entry? _entry;

			private int _released;

			internal Binding(PotionDisplayMonitor? owner, Entry? entry)
			{
				_owner = owner;
				_entry = entry;
			}

			public bool Read()
			{
				PotionDisplayMonitor? owner = _owner;
				Entry? entry = _entry;
				if (owner == null || entry == null || Volatile.Read(ref _released) != 0)
				{
					return false;
				}
				Volatile.Write(ref entry.LastAccess, Environment.TickCount64);
				owner.EnsureLoop();
				return Volatile.Read(ref entry.Ready) != 0;
			}

			public void Release()
			{
				if (Interlocked.Exchange(ref _released, 1) != 0)
				{
					return;
				}
				PotionDisplayMonitor? owner = _owner;
				Entry? entry = _entry;
				if (owner != null && entry != null)
				{
					owner.RemoveEntry(entry);
				}
			}
		}

		private sealed class PidProbe(string expectedPath)
		{
			private readonly string _expectedPath = expectedPath;
			private bool _moduleVerified;
			private MemoryMappedFile? _map;
			private MemoryMappedViewAccessor? _view;
			private readonly byte[] _buffer = new byte[72];
			private int _misses;

			public bool Read(ServerConfig config, uint pid)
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
					_map = MemoryMappedFile.OpenExisting($"Local\\DNF115CN.GM.Runtime.{pid}", MemoryMappedFileRights.Read);
					_view = _map.CreateViewAccessor(0L, 72L, MemoryMappedFileAccess.Read);
					_misses = 0;
				}
				uint first = _view.ReadUInt32(24L);
				_view.ReadArray(0L, _buffer, 0, 72);
				uint second = _view.ReadUInt32(24L);
				if (first != second || (first & 1) != 0)
				{
					_misses = 0;
					return false;
				}
				Status? status = Decode(_buffer, pid, (uint)config.HttpPort, (ulong)Environment.TickCount64);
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

			public void CloseHandles()
			{
				_view?.Dispose();
				_view = null;
				_map?.Dispose();
				_map = null;
			}
		}

		private readonly ServerConfig _config;
		private readonly string? _expectedPath;
		private readonly ConcurrentDictionary<long, Entry> _entries = new ConcurrentDictionary<long, Entry>();
		private long _nextEntryId;
		private int _loopRunning;

		internal PotionDisplayMonitor(ServerConfig config)
		{
			_config = config;
			_expectedPath = string.IsNullOrWhiteSpace(config.ClientDirectory) ? null : Path.GetFullPath(Path.Combine(config.ClientDirectory, "DNF.exe"));
		}

		public Binding Bind(IPEndPoint client, IPEndPoint server)
		{
			if (!OperatingSystem.IsWindows() || _expectedPath == null)
			{
				return new Binding(null, null);
			}
			long id = Interlocked.Increment(ref _nextEntryId);
			Entry entry = new Entry(id, client, server);
			_entries[id] = entry;
			EnsureLoop();
			return new Binding(this, entry);
		}

		private void RemoveEntry(Entry entry)
		{
			((ICollection<KeyValuePair<long, Entry>>)_entries).Remove(new KeyValuePair<long, Entry>(entry.Id, entry));
		}

		private void EnsureLoop()
		{
			if (OperatingSystem.IsWindows() && _expectedPath != null && Volatile.Read(ref _loopRunning) == 0 &&
				Interlocked.CompareExchange(ref _loopRunning, 1, 0) == 0)
			{
				_ = Task.Run(RefreshLoopAsync);
			}
		}

		private async Task RefreshLoopAsync()
		{
			Dictionary<uint, PidProbe> probes = new Dictionary<uint, PidProbe>();
			try
			{
				while (true)
				{
					long now = Environment.TickCount64;
					KeyValuePair<long, Entry>[] snapshot = _entries.ToArray();
					List<Entry> active = new List<Entry>(snapshot.Length);
					foreach (KeyValuePair<long, Entry> pair in snapshot)
					{
						if (now - Volatile.Read(ref pair.Value.LastAccess) >= IdleTimeoutMs)
						{
							((ICollection<KeyValuePair<long, Entry>>)_entries).Remove(pair);
							continue;
						}
						active.Add(pair.Value);
					}
					if (active.Count == 0)
					{
						break;
					}
					try
					{
						ProbeOnce(active, probes, now);
					}
					catch (Exception)
					{
					}
					try
					{
						await Task.Delay(1000).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (Exception)
					{
						break;
					}
				}
			}
			finally
			{
				foreach (PidProbe value in probes.Values)
				{
					value.CloseHandles();
				}
				probes.Clear();
				Volatile.Write(ref _loopRunning, 0);
				if (HasActiveEntry())
				{
					EnsureLoop();
				}
			}
		}

		private bool HasActiveEntry()
		{
			long now = Environment.TickCount64;
			foreach (KeyValuePair<long, Entry> item in _entries)
			{
				if (now - Volatile.Read(ref item.Value.LastAccess) < IdleTimeoutMs)
				{
					return true;
				}
			}
			return false;
		}

		private void ProbeOnce(List<Entry> active, Dictionary<uint, PidProbe> probes, long now)
		{
			bool needTable = false;
			for (int i = 0; i < active.Count; i++)
			{
				Entry entry = active[i];
				if (entry.Pid == 0 || now - entry.PidCheckedAt >= 30000)
				{
					needTable = true;
					break;
				}
			}
			if (needTable)
			{
				byte[]? table = LocalTcpOwner.CaptureTable();
				for (int j = 0; j < active.Count; j++)
				{
					Entry entry2 = active[j];
					if (entry2.Pid == 0 || now - entry2.PidCheckedAt >= 30000)
					{
						entry2.PidCheckedAt = now;
						uint newPid = table == null ? 0u : (LocalTcpOwner.Match(table, entry2.Client, entry2.Server) ?? 0u);
						if (newPid != entry2.Pid)
						{
							entry2.Pid = newPid;
							Volatile.Write(ref entry2.Ready, 0);
						}
					}
				}
			}
			HashSet<uint> used = new HashSet<uint>();
			for (int k = 0; k < active.Count; k++)
			{
				uint pid = active[k].Pid;
				if (pid != 0)
				{
					used.Add(pid);
				}
			}
			if (probes.Count > 0)
			{
				List<uint>? stale = null;
				foreach (uint existing in probes.Keys)
				{
					if (!used.Contains(existing))
					{
						(stale ??= new List<uint>()).Add(existing);
					}
				}
				if (stale != null)
				{
					foreach (uint id in stale)
					{
						if (probes.Remove(id, out PidProbe? probe))
						{
							probe.CloseHandles();
						}
					}
				}
			}
			Dictionary<uint, bool>? availability = null;
			HashSet<uint>? failedPids = null;
			if (used.Count > 0)
			{
				availability = new Dictionary<uint, bool>(used.Count);
				uint[] pids = new uint[used.Count];
				used.CopyTo(pids);
				foreach (uint pid in pids)
				{
					bool ready = false;
					if (pid <= int.MaxValue)
					{
						if (!probes.TryGetValue(pid, out PidProbe? probe))
						{
							probe = new PidProbe(_expectedPath!);
							probes[pid] = probe;
						}
						long started = Stopwatch.GetTimestamp();
						try
						{
							ready = probe.Read(_config, pid);
						}
						catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
						{
							probe.CloseHandles();
							probes.Remove(pid);
							(failedPids ??= new HashSet<uint>()).Add(pid);
						}
						double totalMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
						if (totalMs >= 100.0)
						{
							Trace?.Invoke(FormattableString.Invariant($"pid={pid} total={totalMs:F1} ready={(ready ? 1 : 0)}"));
						}
					}
					availability[pid] = ready;
				}
			}
			for (int m = 0; m < active.Count; m++)
			{
				Entry entry3 = active[m];
				if (failedPids != null && failedPids.Contains(entry3.Pid))
				{
					entry3.Pid = 0u;
					entry3.PidCheckedAt = long.MinValue / 2;
				}
				bool ready2 = entry3.Pid != 0 && availability != null && availability.TryGetValue(entry3.Pid, out bool value) && value;
				Volatile.Write(ref entry3.Ready, ready2 ? 1 : 0);
			}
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
