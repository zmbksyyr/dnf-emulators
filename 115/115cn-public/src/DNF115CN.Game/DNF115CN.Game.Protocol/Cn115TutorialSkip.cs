using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// 1.1 behaviour, off unless DNF115CN_TUTORIAL_SKIP=1: leaving the prologue with C42 completes it (recording
// sniff-batch-20261101-165207 answers with N37 level 2, 1000 experience, then the quest list). 1.0.3 left such
// a character at level 1 with no quest. A character stranded that way is completed once it walks in town.
public sealed class Cn115TutorialSkip(Cn115Progression progression, ICharacterStore characters, IProtocolLog log)
{
	private sealed class Selection
	{
		public long Character;

		public DateTimeOffset Since;
	}

	private const ushort LeaveDungeon = 42;

	private const ushort PositionReport = 35;

	private static readonly TimeSpan StrandedAfter = TimeSpan.FromSeconds(15);

	private readonly ConditionalWeakTable<GameConnectionState, Selection> selections = new ConditionalWeakTable<GameConnectionState, Selection>();

	public async Task ObserveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected || frame.Length < 13 || frame.Span[0] != 1)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue || !selectedCharacterId.HasValue)
		{
			return;
		}
		Selection selection = selections.GetOrCreateValue(c);
		if (selection.Character != selectedCharacterId.Value)
		{
			selection.Character = selectedCharacterId.Value;
			selection.Since = DateTimeOffset.UtcNow;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1));
		bool flag = num == LeaveDungeon && c.SceneEntrySent && c.QuestAdventure == null;
		bool flag2 = num == PositionReport && !c.SceneEntrySent && DateTimeOffset.UtcNow - selection.Since >= StrandedAfter;
		if (!flag && !flag2)
		{
			return;
		}
		CharacterRecord character = characters.Find(accountId.Value, selectedCharacterId.Value);
		if ((object)character == null || character.TutorialCompleted || character.Level != 1)
		{
			return;
		}
		CharacterRecord completed = progression.Complete(c);
		log.Write(ProtocolLogLevel.Info, "TUTORIAL", $"Completed without settlement character={completed.Id} stranded={flag2}", c.ConnectionId);
		if (flag)
		{
			c.TutorialReturnSent = true;
		}
		await progression.SendExperienceAsync(c, completed, ct);
		await progression.SendQuestsAsync(c, completed, ct);
	}
}
