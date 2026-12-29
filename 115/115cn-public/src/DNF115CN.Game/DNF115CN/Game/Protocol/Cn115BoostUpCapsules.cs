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

	public TimeProvider Clock { get; set; } = TimeProvider.System;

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

	public int ProjectionStageR500(CharacterRecord character, uint index)
    {
        PvfBoostUpCapsuleRewards script = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
        return store.ProjectionStageR440(character.AccountId, character.Id, Event, script.Edition, $"capsule:{index}");
    }

    public void AdvanceProjectionR500(CharacterRecord character, uint index, int stage)
    {
        PvfBoostUpCapsuleRewards script = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
        store.AdvanceProjectionR119(character.AccountId, character.Id, Event, script.Edition, $"capsule:{index}", stage, Clock.GetUtcNow().ToUnixTimeSeconds());
    }

    public bool CompleteProjectionR500(CharacterRecord character, uint index, int requiredStage)
    {
        PvfBoostUpCapsuleRewards script = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
        return store.CompleteProjectionR440(character.AccountId, character.Id, Event, script.Edition, $"capsule:{index}", requiredStage);
    }

    public Cn110ActivityProjectionBatchR880 CaptureLoginStateProjectionR900(CharacterRecord character)
    {
        PvfBoostUpCapsuleRewards script = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
        return store.CaptureProjectionBatchR880(character.AccountId, character.Id, Event, script.Edition);
    }

    public void MarkLoginStateProjectionR900(Cn110ActivityProjectionBatchR880 batch)
        => store.AdvanceProjectionBatchR880(batch, 1, false,
            Clock.GetUtcNow().ToUnixTimeSeconds());

	public ActivityClaimStatus Claim(CharacterRecord character, uint index)
	{
		PvfBoostUpCapsuleRewards pvfBoostUpCapsuleRewards = rewards() ?? throw new InvalidDataException("Current PVF has no event 662 capsule rewards");
		(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pvfBoostUpCapsuleRewards);
		ActivityEventRecord item = tuple.Record;
		State item2 = tuple.State;
		string text = $"capsule:{index}";
		ActivityClaimStatus activityClaimStatus = ActivityClaimStatus.Conflict;
		if (index < pvfBoostUpCapsuleRewards.Rewards.Length)
		{
			ActivityRewardItem activityRewardItem = pvfBoostUpCapsuleRewards.Rewards[index];
			string fingerprint = Cn110BoostUpCapsuleReplayR63.Fingerprint(pvfBoostUpCapsuleRewards.Edition, text, activityRewardItem);
			if ((item2.Claimed & (1 << (int)index)) == 0)
			{
				long num = Clock.GetUtcNow().ToUnixTimeSeconds();
				IReadOnlyList<MailAttachment> readOnlyList = plan(activityRewardItem.Item, activityRewardItem.Count);
				if (readOnlyList != null && readOnlyList.Count > 0)
				{
					item2.Claimed |= 1 << (int)index;
					ActivityRewardMail mail = new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"capsule|{character.AccountId}|{662}|{pvfBoostUpCapsuleRewards.Edition}|{text}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(pvfBoostUpCapsuleRewards.MailTitle, 662), readOnlyList, checked(num + 2592000));
					activityClaimStatus = store.Claim(character.AccountId, character.Id, 662, pvfBoostUpCapsuleRewards.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, fingerprint, mail, num);
				}
			}
			else
			{
				activityClaimStatus = Cn110BoostUpCapsuleReplayR63.Replay(store, character.AccountId, character.Id, pvfBoostUpCapsuleRewards.Edition, text, fingerprint);
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{662} capsule claim index={index} account={character.AccountId} result={activityClaimStatus}");
		return activityClaimStatus;
	}
}
