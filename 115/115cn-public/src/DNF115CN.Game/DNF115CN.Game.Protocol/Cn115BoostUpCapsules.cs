using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BoostUpCapsules(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfBoostUpCapsuleRewards?> rewards, IProtocolLog log)
{
	private sealed class State
	{
		public int Claimed { get; set; }
	}

	public const int Event = 662;

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public bool Available => (object)rewards() != null;

	private (ActivityEventRecord? Record, State State) Load(long account, PvfBoostUpCapsuleRewards script)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, 662);
		return (Record: activityEventRecord, State: (activityEventRecord?.Edition == script.Edition) ? (JsonSerializer.Deserialize<State>(activityEventRecord.State, Json) ?? new State()) : new State());
	}

	public byte Flags(long account)
	{
		PvfBoostUpCapsuleRewards pvfBoostUpCapsuleRewards = rewards();
		if ((object)pvfBoostUpCapsuleRewards == null)
		{
			return 0;
		}
		return (byte)(Load(account, pvfBoostUpCapsuleRewards).State.Claimed & ((1 << pvfBoostUpCapsuleRewards.Rewards.Length) - 1));
	}

	public ActivityClaimStatus Claim(CharacterRecord character, uint index)
	{
		PvfBoostUpCapsuleRewards pvfBoostUpCapsuleRewards = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
		(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pvfBoostUpCapsuleRewards);
		ActivityEventRecord item = tuple.Record;
		State item2 = tuple.State;
		string text = $"capsule:{index}";
		ActivityClaimStatus activityClaimStatus = ActivityClaimStatus.Conflict;
		if (index < pvfBoostUpCapsuleRewards.Rewards.Length && (item2.Claimed & (1 << (int)index)) == 0)
		{
			ActivityRewardItem activityRewardItem = pvfBoostUpCapsuleRewards.Rewards[index];
			long num = Clock.GetUtcNow().ToUnixTimeSeconds();
			IReadOnlyList<MailAttachment> readOnlyList = plan(activityRewardItem.Item, activityRewardItem.Count);
			if (readOnlyList != null && readOnlyList.Count > 0)
			{
				item2.Claimed |= 1 << (int)index;
				ActivityRewardMail mail = new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"capsule|{character.AccountId}|{662}|{pvfBoostUpCapsuleRewards.Edition}|{text}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(pvfBoostUpCapsuleRewards.MailTitle, 662), readOnlyList, checked(num + 2592000));
				activityClaimStatus = store.Claim(character.AccountId, character.Id, 662, pvfBoostUpCapsuleRewards.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
				{
					Event = 662,
					Edition = pvfBoostUpCapsuleRewards.Edition,
					key = text,
					reward = activityRewardItem
				}))), mail, num);
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{662} capsule claim index={index} account={character.AccountId} result={activityClaimStatus}");
		return activityClaimStatus;
	}
}
