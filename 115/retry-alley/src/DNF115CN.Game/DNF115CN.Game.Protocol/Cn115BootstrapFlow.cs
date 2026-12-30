using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BootstrapFlow
{
	private readonly byte[] _login;

	private readonly byte[] _header;

	private readonly byte[] _footer;

	private readonly byte[] _entryPrefix;

	private readonly byte[] _tailPrefix;

	private readonly byte[] _tailSuffix;

	private readonly ICharacterStore? _characters;

	private readonly Cn115Inventory? _inventory;

	public int Capacity { get; }

	public Cn115CharacterSlotStore? CharacterSlots { get; init; }

	public int CapacityFor(long accountId) => new CharacterSlotLedger(accountId, Capacity,
		CharacterSlots?.Extra(accountId) ?? 0, CharacterRosterCn115.MaximumEntries).Effective;

	public Cn115Odyssey? Odyssey { get; init; }

	public Cn115Fatigue? Fatigue { get; init; }

	public Cn115BoostUpTraining? Training { get; set; }

	public Func<GameConnectionState, CancellationToken, Task>? RestoreAccountSettingsAsync { get; set; }

	public Func<GameConnectionState, CancellationToken, Task>? SendActiveEventsAsync { get; set; }

	public Cn115RosterBackgrounds? RosterBackgrounds { get; set; }

	public ChannelScriptCatalog? Channels { get; init; }

	public Cn115RosterUnlocks? RosterUnlocks { get; init; }

	public Cn115BootstrapFlow(Cn115BootstrapOptions options, ICharacterStore? characters = null, Cn115Inventory? inventory = null)
	{
		bool flag = !Uri.TryCreate(options.AvatarEndpoint, UriKind.Absolute, out Uri result) || !result.IsLoopback;
		if (!flag)
		{
			string scheme = result.Scheme;
			flag = (!(scheme == "http") && !(scheme == "https")) || 1 == 0;
		}
		if (flag || !IPAddress.TryParse(options.RelayAddress, out IPAddress address) || !IPAddress.IsLoopback(address) || options.RelayPort > 65535)
		{
			throw new ArgumentException("Experimental bootstrap requires loopback endpoints");
		}
		_login = LoginReplyCn115.Build(new LoginReplyCn115.Body(Convert.FromHexString(options.PrefixHex), Encoding.ASCII.GetBytes(options.RelayAddress), options.RelayPort, options.RelayPort, Encoding.ASCII.GetBytes(options.AvatarEndpoint), Convert.FromHexString(options.MiddleHex), Array.Empty<byte>(), Convert.FromHexString(options.TailHex)));
		byte[] array = Convert.FromHexString(options.RosterHeaderHex);
		if (array.Length != 15 || ((ReadOnlySpan<byte>)array.AsSpan(7, 2)).IndexOfAnyExcept((byte)0) >= 0 || ((ReadOnlySpan<byte>)array.AsSpan(13, 2)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new ArgumentException("Empty roster trial must advertise zero records");
		}
		_header = array;
		_footer = Convert.FromHexString(options.RosterFooterHex);
		_entryPrefix = Convert.FromHexString(options.RosterEntryPrefixHex);
		_tailPrefix = Convert.FromHexString(options.RosterEntryTailPrefixHex);
		_tailSuffix = Convert.FromHexString(options.RosterEntryTailSuffixHex);
		Capacity = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(CharacterRosterCn115.CapacityOffset));
		int capacity = Capacity;
		if (((capacity < 1 || capacity > CharacterRosterCn115.MaximumEntries) ? true : false) || _footer.Length != 10 || _entryPrefix.Length != 7 || _tailPrefix.Length != 8 || _tailSuffix.Length != 93)
		{
			throw new ArgumentException("Invalid roster trial configuration");
		}
		_characters = characters;
		_inventory = inventory;
	}

	public async Task SendAsync(GameConnectionState connection, CancellationToken ct)
	{
		if (connection.Session.State == SessionState.Authenticated)
		{
			byte[] keys = connection.Cn115KeyMaterial;
			if (keys != null && keys.Length == 334)
			{
				byte[] padded = new byte[(_login.Length + 7) / 8 * 8];
				_login.CopyTo(padded, 0);
				if (Channels != null)
				{
					ChannelScriptCatalog.Entry entry = Channels.Find(connection.Cn115ServerNo, connection.Cn115ChannelNo) ?? throw new InvalidOperationException("Login channel is absent from the client channel script");
					padded[3] = checked((byte)entry.Type);
				}
				if (SendActiveEventsAsync != null)
				{
					await SendActiveEventsAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				byte[] array = Cn115PacketCipher.Transform(keys, 1, padded, encrypt: true);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 1, array), "CN115 local login reply (experimental fields)", ct).ConfigureAwait(continueOnCapturedContext: false);
				if (RestoreAccountSettingsAsync != null)
				{
					await RestoreAccountSettingsAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				if (Training != null)
				{
					await Training.SendAccountListAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				await SendRosterAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				connection.Session.TryAdvance(SessionState.RosterReady);
				return;
			}
		}
		throw new InvalidOperationException("Bootstrap requires an authenticated local connection");
	}

	public async Task SendRosterAsync(GameConnectionState connection, CancellationToken ct, IReadOnlyList<CharacterRecord>? snapshot = null)
	{
		long? accountId = connection.Session.AccountId;
		checked
		{
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					IReadOnlyList<CharacterRecord> readOnlyList = snapshot ?? _characters?.List(account) ?? Array.Empty<CharacterRecord>();
					byte[] array = _header.ToArray();
					array[1] = connection.Cn115ServerNo;
					array[2] = connection.Cn115ChannelNo;
					Cn115CharacterCapacityNoticeHandler.ProjectRoster(array, CapacityFor(account), readOnlyList.Count);
					DateTimeOffset? now = Fatigue?.Clock.GetUtcNow();
					CharacterRosterCn115.Entry[] array2 = readOnlyList.Select(delegate(CharacterRecord character)
					{
						byte[] array4 = _entryPrefix.ToArray();
						array4[2] = character.Job;
						array4[3] = AwakeningCn115.PackGrowth(character.Growth, character.Awakening);
						array4[4] = character.Level;
						byte[] array5 = FameStateCn115.Roster(OdysseyIdentityCn115.Roster(_tailSuffix, character.IsOdyssey), _inventory?.Fame(character) ?? 0);
						if (RosterUnlocks != null)
						{
							array5 = RosterUnlocks.Project(account, character.Id, array5);
						}
						array5 = CharacterOrderCn115.Roster(array5, character.FixedSlot);
						if (Fatigue != null)
						{
							array5 = Fatigue.Roster(account, character.Id, array5, now.Value);
						}
						return new CharacterRosterCn115.Entry((ushort)character.Slot, character.NameBytes, array4, _inventory?.RosterAppearance(character) ?? Array.Empty<CharacterRosterCn115.Equipment>(), _tailPrefix, Array.Empty<byte[]>(), array5);
					}).ToArray();
					byte[] array3 = CharacterRosterCn115.Build(new CharacterRosterCn115.Roster(array, array2, _footer));
					await connection.Sink.SendAsync(Cn115PacketCipher.BuildOp2(cn115KeyMaterial, array3, compressed: true), $"CN115 roster mode2 records={array2.Length} (configured opaque fields)", ct);
					if (Odyssey != null)
					{
						await Odyssey.SendAccountAsync(connection, ct);
					}
					if (RosterBackgrounds != null)
					{
						await RosterBackgrounds.SendSnapshotAsync(connection, ct);
					}
					return;
				}
			}
			throw new InvalidOperationException("Roster requires local authentication");
		}
	}
}
