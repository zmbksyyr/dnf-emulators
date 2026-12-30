using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SettlementKeyHandler(ICharacterStore characters, Cn115BootstrapOptions options, Cn115Progression? progression = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 42;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long valueOrDefault = default(long);
		long valueOrDefault2 = default(long);
		int num2;
		if (options.TutorialSettlementEnabled && frame.Length == 13 && connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				int num;
				if (accountId.HasValue)
				{
					valueOrDefault2 = accountId.GetValueOrDefault();
					num = 1;
				}
				else
				{
					num = 0;
				}
				num2 = ((num == 0) ? 1 : 0);
				goto IL_009a;
			}
		}
		num2 = 1;
		goto IL_009a;
		IL_009a:
		bool flag = (byte)num2 != 0;
		bool flag2;
		if (!flag)
		{
			flag2 = ((valueOrDefault2 < 0 || valueOrDefault2 > 65535) ? true : false);
			flag = flag2;
		}
		byte[] cn115KeyMaterial = default(byte[]);
		int num3;
		if (!flag && connection.DungeonSelectionCharacterId == valueOrDefault2)
		{
			cn115KeyMaterial = connection.Cn115KeyMaterial;
			num3 = ((cn115KeyMaterial == null || cn115KeyMaterial.Length != 334) ? 1 : 0);
		}
		else
		{
			num3 = 1;
		}
		bool flag3 = (byte)num3 != 0;
		if (!flag3)
		{
			CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
			if ((object)characterRecord != null)
			{
				byte level = characterRecord.Level;
				if ((uint)(level - 1) <= 1u)
				{
					flag2 = true;
					goto IL_0139;
				}
			}
			flag2 = false;
			goto IL_0139;
		}
		goto IL_0140;
		IL_0140:
		if (!flag3 && (connection.TutorialSettlementSent || connection.SceneEntrySent))
		{
			connection.TutorialSettlementKeyRequested = true;
			if (!connection.TutorialSettlementSent && !connection.TutorialReturnSent)
			{
				// C2S42 is also the client's explicit exit from the prologue. When it
				// arrives before the final-room settlement, complete the persisted
				// onboarding state before exposing the town's level-2 quest chain.
				CharacterRecord? character = characters.Find(valueOrDefault, valueOrDefault2);
				CharacterRecord? earlyExitCompletion = null;
				if (progression != null && connection.TutorialDungeonId.HasValue && character != null && !character.TutorialCompleted)
				{
					earlyExitCompletion = progression.Complete(connection);
				}
				await new Cn115TutorialReturnHandler(characters, options).ReturnAsync(connection, valueOrDefault2, cn115KeyMaterial, ct);
				if (progression != null && earlyExitCompletion != null)
				{
					await progression.SendExperienceAsync(connection, earlyExitCompletion, ct);
					await progression.SendCompletedQuestsAsync(connection, earlyExitCompletion, ct);
					await progression.SendQuestsAsync(connection, earlyExitCompletion, ct);
				}
			}
			else if (connection.TutorialReturnSent)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 42, Cn115PacketCipher.Transform(cn115KeyMaterial, 42, Convert.FromHexString(options.LoadingAckHex), encrypt: true)), "CN115 settlement key ACK", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		return;
		IL_0139:
		flag3 = !flag2;
		goto IL_0140;
	}
}
