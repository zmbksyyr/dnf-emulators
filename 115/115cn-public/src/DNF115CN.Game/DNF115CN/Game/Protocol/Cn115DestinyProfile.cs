using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
	private const int DestinyEventId = 4171;

	private const int DestinyStatusOpcode = 2047;

	private const string DestinyEdition = "destiny2-2021";

	private const int DestinyMaxAngel = 130000;

	private const int DestinyMaxSins = 77000;

	private static readonly int[] DestinyBlessCap = new int[7] { 5, 5, 5, 3, 5, 5, 5 };

	private static readonly int[] DestinyBlessCost = new int[7] { 5000, 6000, 3000, 5000, 3000, 3000, 3000 };

	private static readonly int[] DestinySinCap = new int[7] { 5, 5, 5, 1, 1, 3, 3 };

	private static readonly int[] DestinySinCost = new int[7] { 2000, 3000, 3000, 5000, 5000, 5000, 4000 };

	private sealed record DestinyState
	{
		public int Angel { get; init; }

		public int[] Bless { get; init; } = new int[7];

		public int[] Sins { get; init; } = new int[7];

		public bool FinalCleared { get; init; }

		public bool AuraPaid { get; init; }

		public bool BookPaid { get; init; }

		public int Day { get; init; } = -1;

		public int Paid { get; init; }

		public int StoryWeek { get; init; } = -1;

		public int Chapters { get; init; }

		public int StoryViewed { get; init; }

		public int[] Relics { get; init; } = new int[3];

		public int RelicMask { get; init; }
	}

	private static int DestinyTotal(int[]? values, bool sins)
	{
		if (values == null || values.Length != 7)
		{
			return -1;
		}
		int[] cap = sins ? DestinySinCap : DestinyBlessCap;
		int[] cost = sins ? DestinySinCost : DestinyBlessCost;
		int num = 0;
		for (int i = 0; i < 7; i++)
		{
			if (values[i] < 0 || values[i] > cap[i])
			{
				return -1;
			}
			num += cost[i] * values[i];
		}
		return num;
	}

	// One revision per read/modify/write. Never retry an old state against a fresh revision.
	private DestinyState? LoadDestiny(long account, out long revision)
	{
		ActivityEventRecord? record = store.Find(account, DestinyEventId);
		revision = record?.Revision ?? 0;
		if (record == null) return new DestinyState();
		if (record.Edition != DestinyEdition) return null;
		try
		{
			var state = JsonSerializer.Deserialize<DestinyState>(record.State, Json);
			if (state == null || state.Angel is < 0 or > DestinyMaxAngel ||
				state.Chapters is < 0 or > 6 || state.StoryViewed < 0 || state.StoryViewed > state.Chapters ||
				state.Paid is < 0 or > 31 || state.Relics?.Length != 3 || state.RelicMask is < 0 or >= (1 << 24))
				return null;
			int bless = DestinyTotal(state.Bless, false);
			int sins = DestinyTotal(state.Sins, true);
			return bless < 0 || bless > state.Angel || sins is < 0 or > DestinyMaxSins ||
				(!state.FinalCleared && sins != 0) ? null : state;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private bool SaveDestiny(long account, long revision, DestinyState state) =>
		store.Save(account, DestinyEventId, DestinyEdition, revision, JsonSerializer.Serialize(state, Json), Now);

	internal bool CanUseDestiny(GameConnectionState c, CharacterRecord character) =>
		character.Level >= 100 && IsActive(DestinyEventId) &&
		Cn110ProjectionIdentityR1680.Owns(c, character, c.Session.ReadIdentity());

	private static byte[] BuildDestinyStatus(DestinyState state)
	{
		byte[] array = new byte[178];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), state.Angel);
		for (int i = 0; i < 7; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(17 + 8 * i), i + 1);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(21 + 8 * i), state.Bless[i]);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(77 + 8 * i), i + 1);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(81 + 8 * i), state.Sins[i]);
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(73), Math.Max(0, DestinyTotal(state.Sins, true)));
		for (int j = 0; j < 3; j++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(134 + 4 * j), state.Relics[j]);
		}
		array[150] = (byte)((state.BookPaid && state.StoryViewed == 6) ? 1u : 0u);
		array[151] = (byte)((state.StoryViewed >= state.Chapters) ? 1u : 0u);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(152), Math.Clamp(state.Chapters - 1, 0, 5));
		for (int k = 0; k < state.Chapters && 156 + k < array.Length; k++)
		{
			array[156 + k] = 1;
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(170), state.FinalCleared ? 1 : 0);
		return array;
	}

	internal async Task SendDestinyStatusAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (!CanUseDestiny(connection, character) || LoadDestiny(character.AccountId, out _) is not { } state) return;
		await Send(connection, 0, DestinyStatusOpcode, BuildDestinyStatus(state), "CN115 destiny4171 status", ct);
	}

	private static DestinyState? ApplyDestinyAction(DestinyState state, int action, int id)
	{
		bool sins = action >= 4 && action <= 6;
		if (action == 3 || action == 6)
		{
			if (action == 6 && !state.FinalCleared)
			{
				return state;
			}
			return sins ? state with { Sins = new int[7] } : state with { Bless = new int[7] };
		}
		if (action != 1 && action != 2 && action != 4 && action != 5)
		{
			return null;
		}
		if (sins && !state.FinalCleared)
		{
			return null;
		}
		if (id < 1 || id > 7)
		{
			return null;
		}
		int index = id - 1;
		int[] source = sins ? state.Sins : state.Bless;
		int[] values = (int[])source.Clone();
		values[index] += (action == 1 || action == 4) ? 1 : -1;
		int total = DestinyTotal(values, sins);
		if (total < 0)
		{
			return null;
		}
		if (sins)
		{
			if (total > DestinyMaxSins)
			{
				return null;
			}
			return state with { Sins = values };
		}
		if (total > state.Angel)
		{
			return null;
		}
		return state with { Bless = values };
	}

	private async Task DestinyRequestAsync(GameConnectionState connection, CharacterRecord character,
		ActivityEventCn115.Command command, CancellationToken ct)
	{
		var owner = connection.Session.ReadIdentity();
		if (!Cn110ProjectionIdentityR1680.Owns(connection, character, owner)) return;
		int action = (int)command.Word(0);
		int id = (int)command.Word(1);
		bool ok = false;
		if (CanUseDestiny(connection, character) && LoadDestiny(character.AccountId, out long revision) is { } state)
		{
			DestinyState? next = action switch
			{
				7 when id == 0 => state with { StoryViewed = state.Chapters },
				8 => state, // 选卡提示，效果由客户端处理。
				9 when id is 0 or 1 => state,
				_ when connection.QuestAdventure == null => ApplyDestinyAction(state, action, id),
				_ => null
			};
			ok = next != null && (next == state || SaveDestiny(character.AccountId, revision, next));
			await SendDestinyStatusAsync(connection, character, ct);
		}
		if (!Cn110ProjectionIdentityR1680.Owns(connection, character, owner)) return;
		uint[] words = command.Words.Take(10).ToArray();
		byte[] reply = ok
			? ActivityEventCn115.Success(681, DestinyEventId, words)
			: ActivityEventCn115.Failure(681, 19, DestinyEventId, words);
		await Send(connection, 1, 681, reply, "CN115 destiny4171 reply", ct);
	}

	private sealed class DestinyRunTracker(LogicalSession.IdentityStamp owner, int sins)
	{
		public readonly LogicalSession.IdentityStamp Owner = owner;
		public readonly int Sins = sins;
		public readonly int RelicBoss = sins == DestinyMaxSins ? Random.Shared.Next(5) : -1;
		public int StagePoints;
		public int Completed;
		public int Earned;
		public int Chests;
		public bool Finished;
		public readonly HashSet<int> Seen = new();
	}

	// A new connection, another avatar or a new instance must never inherit an earlier run.
	private readonly ConditionalWeakTable<QuestAdventureState, DestinyRunTracker> destinyRuns = new();

	// Layout index 0 / preset index 0 of grid1.evt (the layout bytes in N2047 are zero).
	private static readonly byte[] DestinyGrid1Preset0 = new byte[15] { 1, 2, 2, 2, 2, 2, 5, 2, 5, 2, 2, 2, 6, 4, 3 };

	private static int DestinyNodeKind(int node)
	{
		return ((uint)node < 15u) ? DestinyGrid1Preset0[node] : 0;
	}

	private static int DestinyNodePoints(int stage, int node)
	{
		return DestinyNodeKind(node) switch
		{
			2 => 100 + stage * 10,
			3 => 200 + stage * 100,
			4 => 120 + stage * 30,
			5 => 50 + stage * 5,
			6 => 80 + stage * 10,
			7 => 600,
			_ => 0,
		};
	}

	private static int DestinyAdditional(int sins)
	{
		if (sins >= 60000)
		{
			return 50;
		}
		if (sins >= 45000)
		{
			return 40;
		}
		if (sins >= 30000)
		{
			return 30;
		}
		if (sins >= 15000)
		{
			return 20;
		}
		if (sins >= 10000)
		{
			return 10;
		}
		return 0;
	}

	internal bool BeginDestinyRun(GameConnectionState connection, CharacterRecord character)
	{
		var owner = connection.Session.ReadIdentity();
		if (connection.QuestAdventure is not { Settled: false, Profile.Id: Cn115QuestAdventure.DestinyDungeonId } dungeon ||
			!CanUseDestiny(connection, character) || LoadDestiny(character.AccountId, out _) is not { } state)
			return false;
		return destinyRuns.TryAdd(dungeon, new DestinyRunTracker(owner, DestinyTotal(state.Sins, true)));
	}

	private DestinyRunTracker? CurrentDestiny(GameConnectionState c, CharacterRecord character)
	{
		return CanUseDestiny(c, character) && c.QuestAdventure is { Profile.Id: Cn115QuestAdventure.DestinyDungeonId } dungeon &&
			destinyRuns.TryGetValue(dungeon, out var run) && Cn110ProjectionIdentityR1680.Owns(c, character, run.Owner)
			? run : null;
	}

	// C1945: flags, zero-based stage, zero-based node, five opaque bytes.
	internal bool DestinyDungeonClearNode(GameConnectionState c, CharacterRecord character, byte[] body)
	{
		if (body.Length != 8 || body[1] >= 5 || body[2] >= 15 ||
			c.QuestAdventure is not { Loaded: true, Settled: false } || CurrentDestiny(c, character) is not { } run)
			return false;
		int stage = body[1], node = body[2];
		lock (run)
		{
			if (run.Finished || stage != run.Completed || run.Seen.Contains(node)) return false;
			int points = DestinyNodePoints(stage, node);
			if (DestinyNodeKind(node) != 3)
			{
				run.Seen.Add(node);
				run.StagePoints += points;
				return true;
			}

			// Do not turn an isolated boss packet into a clear. A failed mail/transaction
			// leaves the boss unconsumed so a retry can complete the same stage.
			if (run.StagePoints == 0 || !AwardDestinyStage(character, run, stage, run.StagePoints + points)) return false;
			run.Completed++;
			run.StagePoints = 0;
			run.Seen.Clear();
			return true;
		}
	}

	private bool AwardDestinyStage(CharacterRecord character, DestinyRunTracker run, int stage, int points)
	{
		long account = character.AccountId;
		int day = Day(Now).DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber;
		int week = (day - 3) / 7;
		int bit = 1 << stage;
		for (int attempt = 0; attempt < 3; ++attempt)
		{
			if (LoadDestiny(account, out long revision) is not { } state) return false;
			int paid = state.Day == day ? state.Paid : 0;
			bool first = (paid & bit) == 0;
			bool final = stage == 4;
			bool chapter = final && state.StoryWeek < week && state.Chapters < 6;
			bool book = chapter && state.Chapters == 5 && !state.BookPaid;
			bool aura = final && !state.AuraPaid && run.Sins >= 60000;
			if (!first && !chapter && !aura) return true;
			int angel = first ? Math.Min(DestinyMaxAngel - state.Angel, points * (100 + DestinyAdditional(run.Sins)) / 100) : 0;
			int mask = state.RelicMask;
			var items = new List<ActivityRewardItem>();
			if (first) items.Add(new ActivityRewardItem((uint)(490023499 + stage), 1u));
			if (first && run.RelicBoss == stage)
			{
				int[] available = Enumerable.Range(0, 24).Where(i => (mask & (1 << i)) == 0).ToArray();
				if (available.Length != 0)
				{
					int pick = available[Random.Shared.Next(available.Length)];
					mask |= 1 << pick;
					items.Add(new ActivityRewardItem((uint)(490023189 + pick), 1u));
				}
			}
			if (aura) items.Add(new ActivityRewardItem(490023517u, 1u));
			if (book) items.Add(new ActivityRewardItem(490023497u, 1u));
			var updated = state with
			{
				Day = day, Paid = paid | bit, Angel = state.Angel + angel, RelicMask = mask,
				StoryWeek = chapter ? week : state.StoryWeek, Chapters = state.Chapters + (chapter ? 1 : 0),
				BookPaid = state.BookPaid || book, AuraPaid = state.AuraPaid || aura, FinalCleared = state.FinalCleared || final
			};
			if (items.Count == 0) return SaveDestiny(account, revision, updated);

			string key = first ? $"stage:{day}:{stage}" : $"extra:{week}:{aura}:{book}";
			ActivityRewardMail? mail = Mail(account, DestinyEventId, DestinyEdition, key, "命运抉择：混沌的余响", items);
			if (mail == null) return false;
			var status = store.Claim(account, character.Id, DestinyEventId, DestinyEdition, revision,
				JsonSerializer.Serialize(updated, Json), key, Fingerprint(DestinyEventId, DestinyEdition, key, items), mail, Now);
			if (status is ActivityClaimStatus.Stale or ActivityClaimStatus.Replayed) continue;
			if (status != ActivityClaimStatus.Applied)
			{
				log.Write(ProtocolLogLevel.Warn, "DESTINY", $"stage {stage} claim rejected: {status}", 0L);
				return false;
			}
			run.Earned += angel;
			if (first) run.Chests |= bit;
			return true;
		}
		return false;
	}

	internal bool DestinyDungeonEquipChange(GameConnectionState connection, CharacterRecord character, byte[] body)
	{
		if (body.Length != 8 || !CanUseDestiny(connection, character) ||
			LoadDestiny(character.AccountId, out long revision) is not { } state) return false;
		int item = BinaryPrimitives.ReadInt32LittleEndian(body);
		int slot = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4));
		if (slot is < 0 or > 2) return false;
		if (item != 0 && (item is < 400311032 or >= 400311056 ||
			(state.RelicMask & (1 << (item - 400311032))) == 0 ||
			(state.Relics[slot] != item && state.Relics.Contains(item)))) return false;
		int[] relics = (int[])state.Relics.Clone();
		relics[slot] = item;
		return SaveDestiny(character.AccountId, revision, state with { Relics = relics });
	}

	// C1895 is a read-only receipt of committed stages, never a grant request.
	internal byte[]? DestinyDungeonResult(GameConnectionState c, CharacterRecord character)
	{
		if (CurrentDestiny(c, character) is not { } run) return null;
		lock (run)
		{
			run.Finished = true;
			return BuildDestinyResult(run.Completed, run.Earned, run.Chests);
		}
	}

	private static byte[] BuildDestinyResult(int finished, int earned, int chests)
	{
		byte[] array = new byte[57];
		array[0] = 1;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), finished);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), earned);
		for (int i = 0; i < 5; i++)
		{
			bool flag = (chests & (1 << i)) != 0;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9 + 8 * i), flag ? (490023499 + i) : (-1));
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13 + 8 * i), flag ? 1 : 0);
		}
		return array;
	}
}
