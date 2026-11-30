using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace FreshRoot;

public sealed class GameSession
{
	public string? Account;

	public string? Mac;

	public bool IsLoopback;

	public string? AdventureGroup;

	public int Peer;

	public int GamePort;

	public bool Authed;

    public bool ChannelReconnect;

    public bool ChannelEntryAreaPending;

    public string? RemoteAddress;

	public List<CharRow> Roster = new List<CharRow>();

	public CharRow? Selected;

	public string Phase = "CharacterList";

	public uint Town = 38u;

	public uint Area;

	public int X = 1677;

	public int Y = 222;

	public byte Dir = 5;

	public uint DungeonId;

	public uint MapId;

	public int Kills;

	public int Room;

	public int Op43Count;

	public HashSet<uint> PickedDrops = new HashSet<uint>();

	public HashSet<uint> RoomKills = new HashSet<uint>();

	public bool Op31Sent;

	public uint PartyId;

    public readonly ConcurrentDictionary<int,byte> KnownTownActors = new();

	public Stream? Stream;

	public readonly SemaphoreSlim SendLock = new SemaphoreSlim(1, 1);

	public PartyUdp.UdpEndpoint? UdpEndpoint;

	public byte? LastUdpHostSlot;

	public List<uint> AcceptedQuests = new List<uint>();

	public bool BackpackInitSent;

    public bool TownAvatarRefreshPending;

	internal readonly Dictionary<ushort, int> InteractionTraceCounts = new();

	public ushort Seq;
}
