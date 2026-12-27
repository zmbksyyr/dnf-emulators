using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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

	public Cn115ExplorerClub? ExplorerClub { get; set; }

    internal CharacterRecord? VisibleCharacter(GameConnectionState connection, long account, int slot)
    {
        if (slot < 0 || slot >= CapacityFor(account)) return null;
        var row = _characters?.List(account).FirstOrDefault(c => c.Slot == slot);
        var visible = connection.PublishedRoster;
        if (visible != null && (!visible.TryGetValue(slot, out long id) || row?.Id != id)) return null;
        return row;
    }

    public int Capacity { get; }

    public Func<long, int>? AccountAdditionalCapacityR1791 { get; set; }

    public int CapacityFor(long account) => Math.Clamp(checked(Capacity + (AccountAdditionalCapacityR1791?.Invoke(account) ?? 0)), Capacity, 1024);

	public Cn115Odyssey? Odyssey { get; set; }

	public Cn115Fatigue? Fatigue { get; set; }

	public Cn115BoostUpTraining? Training { get; set; }

	public Func<GameConnectionState, CancellationToken, Task>? RestoreAccountSettingsAsync { get; set; }

	public Func<GameConnectionState, CancellationToken, Task>? SendActiveEventsAsync { get; set; }

	public Cn115RosterBackgrounds? RosterBackgrounds { get; set; }

	public ChannelScriptCatalog? Channels { get; set; }

	public Cn115RosterUnlocks? RosterUnlocks { get; set; }

	public Cn115BootstrapFlow(Cn115BootstrapOptions options, ICharacterStore? characters = null, Cn115Inventory? inventory = null)
	{
		IPAddress avatarAddress = null;
		bool flag = !Uri.TryCreate(options.AvatarEndpoint, UriKind.Absolute, out Uri result);
		if (result != null)
		{
			string scheme = result.Scheme;
			flag = (!(scheme == "http") && !(scheme == "https")) || !IPAddress.TryParse(result.Host, out avatarAddress) || avatarAddress.AddressFamily != AddressFamily.InterNetwork;
		}
		if (flag || avatarAddress == null || !IPAddress.TryParse(options.RelayAddress, out IPAddress address) || address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any) || options.RelayPort < 1 || options.RelayPort > 65535 || !address.Equals(avatarAddress))
		{
			throw new ArgumentException("Bootstrap requires matching explicit IPv4 relay and avatar endpoints");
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
		Capacity = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(3));
		int capacity = Capacity;
		if (((capacity < 1 || capacity > 1024) ? true : false) || _footer.Length != 10 || _entryPrefix.Length != 7 || _tailPrefix.Length != 8 || _tailSuffix.Length != 93)
		{
			throw new ArgumentException("Invalid roster trial configuration");
		}
		_characters = characters;
		_inventory = inventory;
	}

	public async Task SendAsync(GameConnectionState connection, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
		if (stamp.State == SessionState.Authenticated)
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
				// Client 0x144f6a810 reads 8-byte LE relay session key at S1 prefix[5..12] into _DAT_14ec63ea8 (0x1477a0e10).
				BinaryPrimitives.WriteUInt64LittleEndian(padded.AsSpan(5, 8), connection.RelaySessionKey);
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
				if (connection.Session.ReadIdentity() != stamp) return;
				await SendRosterAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (connection.Session.ReadIdentity() == stamp)
					connection.Session.TryAdvance(SessionState.RosterReady);
				return;
			}
		}
		throw new InvalidOperationException("Bootstrap requires an authenticated local connection");
	}

	public async Task SendRosterAsync(GameConnectionState connection, CancellationToken ct, IReadOnlyList<CharacterRecord>? snapshot = null)
	{
		var stamp = connection.Session.ReadIdentity();
		long? accountId = stamp.Account;
		checked
		{
			if (accountId.HasValue)
			{
				long account = accountId.GetValueOrDefault();
				byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
				if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
				{
					int effectiveCapacity = CapacityFor(account);
					var all = (snapshot ?? _characters?.List(account) ?? Array.Empty<CharacterRecord>())
                        .OrderBy(c => c.Slot).ThenBy(c => c.Id).ToArray();
                    IReadOnlyList<CharacterRecord> readOnlyList = all.Where(c => c.Slot >= 0 && c.Slot < effectiveCapacity).ToArray();
                    var hidden = all.Where(c => c.Slot >= effectiveCapacity).ToArray();
					byte[] array = _header.ToArray();
					BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(3), checked((ushort)effectiveCapacity));
					BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(5), checked((ushort)effectiveCapacity));
					array[1] = connection.Cn115ServerNo;
					array[2] = connection.Cn115ChannelNo;
					BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7), (ushort)readOnlyList.Count);
					DateTimeOffset? now = Fatigue?.Clock.GetUtcNow();
					bool? diamondActive = Fatigue?.BlackDiamond?.Active(account, now);
					CharacterRosterCn115.Entry[] array2 = readOnlyList.Select((CharacterRecord character) =>
					{
						byte[] array4 = _entryPrefix.ToArray();
						array4[2] = character.Job;
						array4[3] = AwakeningCn115.PackGrowth(character.Growth, character.Awakening);
						array4[4] = character.Level;
						byte[] array5 = FameStateCn115.Roster(OdysseyIdentityCn115.Roster(_tailSuffix, character.IsOdyssey), _inventory?.Fame(character) ?? 0);
						if (diamondActive is bool active)
							BlackDiamondCn115.WriteRosterFlag(array5, active);
						if (RosterUnlocks != null)
						{
							array5 = RosterUnlocks.Project(account, character.Id, array5, character.Level);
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
					if (connection.Session.ReadIdentity() != stamp) return;
					connection.PublishedRoster = readOnlyList.ToDictionary(c => c.Slot, c => c.Id);
                    if (hidden.Length > 0 || connection.HadHiddenCharacters)
                    {
                        await Cn110CharacterBulk.SendHiddenAsync(connection, hidden, ct);
                        if (connection.Session.ReadIdentity() != stamp) return;
                        connection.HadHiddenCharacters = hidden.Length > 0;
                    }
                    if (ExplorerClub != null && readOnlyList.Count > 0 && readOnlyList[0].Id <= ushort.MaxValue)
                        await ExplorerClub.SendRosterOverviewAsync(connection, account, (ushort)readOnlyList[0].Id, ct);
                    if (connection.Session.ReadIdentity() != stamp) return;
                    if (Odyssey != null)
                    {
						await Odyssey.SendAccountAsync(connection, ct);
					}
					if (connection.Session.ReadIdentity() != stamp) return;
					if (RosterBackgrounds != null)
					{
						await RosterBackgrounds.SendSnapshotAsync(connection, ct);
					}
					if (connection.Session.ReadIdentity() != stamp) return;
					if (RosterUnlocks != null)
					{
						await connection.Sink.SendAsync(RosterUnlocks.BuildAccountEnterInfoFrame(cn115KeyMaterial, account), "CN115 account special channel enter info N2711", ct);
					}
					return;
				}
			}
			throw new InvalidOperationException("Roster requires local authentication");
		}
	}
}
