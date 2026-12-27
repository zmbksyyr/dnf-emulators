using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidModuleRegistry : IAsyncDisposable
{
	private sealed class Handler(Cn115RaidModuleRegistry registry, ushort opcode, IGameMessageHandler? fallback) : IGameMessageHandler
	{
		public byte Category => 1;

		public ushort OpCode => opcode;

		public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
		{
			ICn115RaidModule[] array;
			if (!c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId.HasValue && c.Session.SelectedCharacterId.HasValue)
			{
				byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					array = registry.commands[opcode].Where((ICn115RaidModule m) => m.Owns(c)).ToArray();
					goto IL_00db;
				}
			}
			array = Array.Empty<ICn115RaidModule>();
			goto IL_00db;
			IL_00db:
			ICn115RaidModule[] array2 = array;
			if (array2.Length > 1)
			{
				throw new InvalidDataException("Multiple raid modules claim one connection");
			}
			if (array2 != null && array2.Length == 1)
			{
				ICn115RaidModule cn115RaidModule = array2[0];
				await cn115RaidModule.HandleAsync(c, opcode, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			else if (fallback != null)
			{
				await fallback.HandleAsync(c, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}

	private readonly Dictionary<byte, ICn115RaidModule> modules;

	private readonly Dictionary<ushort, ICn115RaidModule[]> commands;

	public static Cn115RaidModuleRegistry Empty { get; } = new Cn115RaidModuleRegistry(Array.Empty<ICn115RaidModule>());

	public IReadOnlyCollection<byte> RaidIds => modules.Keys;

	public Cn115RaidModuleRegistry(IEnumerable<ICn115RaidModule> registered)
	{
		ArgumentNullException.ThrowIfNull(registered, "registered");
		modules = new Dictionary<byte, ICn115RaidModule>();
		Dictionary<ICn115RaidModule, ushort[]> dictionary = new Dictionary<ICn115RaidModule, ushort[]>();
		foreach (ICn115RaidModule item in registered)
		{
			ArgumentNullException.ThrowIfNull(item, "module");
			if (!modules.TryAdd(item.RaidId, item))
			{
				throw new InvalidDataException("Duplicate raid module ID");
			}
			ushort[] array = item.CommandOpcodes.ToArray();
			if (array.Distinct().Count() != array.Length)
			{
				throw new InvalidDataException("Duplicate raid module command");
			}
			dictionary.Add(item, array);
		}
		commands = (from p in dictionary.SelectMany((KeyValuePair<ICn115RaidModule, ushort[]> p) => p.Value.Select((ushort op) => (op: op, Key: p.Key)))
			group p by p.op).ToDictionary((IGrouping<ushort, (ushort op, ICn115RaidModule Key)> g) => g.Key, (IGrouping<ushort, (ushort op, ICn115RaidModule Key)> g) => g.Select(((ushort op, ICn115RaidModule Key) p) => p.Key).ToArray());
	}

	public ICn115RaidModule? Find(byte raid)
	{
		return modules.GetValueOrDefault(raid);
	}

	public static Cn115RaidModuleRegistry Create(IEnumerable<Func<ICn115RaidModule>> factories)
	{
		ArgumentNullException.ThrowIfNull(factories, "factories");
		List<ICn115RaidModule> list = new List<ICn115RaidModule>();
		try
		{
			foreach (Func<ICn115RaidModule> factory in factories)
			{
				ICn115RaidModule cn115RaidModule = factory();
				ArgumentNullException.ThrowIfNull(cn115RaidModule, "module");
				list.Add(cn115RaidModule);
			}
			return new Cn115RaidModuleRegistry(list);
		}
		catch (Exception ex)
		{
			List<Exception> list2 = new List<Exception>();
			foreach (ICn115RaidModule item2 in list)
			{
				try
				{
					item2.DisposeAsync().AsTask().GetAwaiter()
						.GetResult();
				}
				catch (Exception item)
				{
					list2.Add(item);
				}
			}
			if (list2.Count != 0)
			{
				Exception ex2 = ex;
				List<Exception> list3 = list2;
				int num = 0;
				Exception[] array = new Exception[1 + list3.Count];
				array[num] = ex2;
				num++;
				Span<Exception> span = CollectionsMarshal.AsSpan(list3);
				span.CopyTo(new Span<Exception>(array).Slice(num, span.Length));
				num += span.Length;
				throw new AggregateException("Raid module startup and cleanup failed", array);
			}
			throw;
		}
	}

	public void ValidateExistingIds(IEnumerable<int> existing)
	{
		if (existing.Any((int id) => id >= 0 && id <= 255 && modules.ContainsKey((byte)id)))
		{
			throw new InvalidDataException("A raid module duplicates an existing raid dialect");
		}
	}

	public IGameMessageHandler[] WrapHandlers(IEnumerable<IGameMessageHandler> original)
	{
		Dictionary<(byte, ushort), IGameMessageHandler> dictionary = original.ToDictionary((IGameMessageHandler h) => (Category: h.Category, OpCode: h.OpCode));
		foreach (ushort key in commands.Keys)
		{
			dictionary.TryGetValue((1, key), out var value);
			dictionary[(1, key)] = new Handler(this, key, value);
		}
		return dictionary.Values.ToArray();
	}

	public async Task ReconcileAsync(GameConnectionState c, CancellationToken ct)
	{
		foreach (ICn115RaidModule value in modules.Values)
		{
			await value.ReconcileAsync(c, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async Task DisconnectAsync(GameConnectionState c)
	{
		List<Exception> errors = new List<Exception>();
		foreach (ICn115RaidModule value in modules.Values)
		{
			try
			{
				await value.DisconnectAsync(c).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception item)
			{
				errors.Add(item);
			}
		}
		if (errors.Count != 0)
		{
			throw new AggregateException("Raid module disconnect failed", errors);
		}
	}

	public async Task ReleasePreviousChannelAsync(GameConnectionState c, ushort sequence, byte[] identity, CancellationToken ct)
	{
		foreach (ICn115RaidModule value in modules.Values)
		{
			await value.ReleasePreviousChannelAsync(c, sequence, identity, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async ValueTask DisposeAsync()
	{
		List<Exception> errors = new List<Exception>();
		foreach (ICn115RaidModule value in modules.Values)
		{
			try
			{
				await value.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception item)
			{
				errors.Add(item);
			}
		}
		if (errors.Count != 0)
		{
			throw new AggregateException("Raid module cleanup failed", errors);
		}
	}
}
