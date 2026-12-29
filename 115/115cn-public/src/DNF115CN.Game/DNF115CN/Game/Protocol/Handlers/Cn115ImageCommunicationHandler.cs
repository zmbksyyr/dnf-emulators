using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ImageCommunicationHandler(SqliteCharacterStore characters, SqliteInventoryStore inventory, PvfQuestChain chain, PvfImageCommunication definition, IProtocolLog log, TimeProvider? time = null, int reserved = 0) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 467;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		if (frame.Length == 13 && c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (c.QuestAdventure == null && !c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
					{
						uint? questTownId = c.QuestTownId;
						if (questTownId.HasValue)
						{
							uint valueOrDefault3 = questTownId.GetValueOrDefault();
							CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)characterRecord != null && characterRecord.TownId == valueOrDefault3 && characterRecord.AreaId == c.QuestTownArea)
							{
								DateTimeOffset utcNow = (time ?? TimeProvider.System).GetUtcNow();
								ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
								if (c.ImageCommunicationRequests.Contains((valueOrDefault2, num)) || (c.ImageCommunicationUntil.TryGetValue(valueOrDefault2, out var value) && utcNow < value))
								{
									return;
								}
								IReadOnlyList<QuestRecord> active = characters.ActiveQuests(valueOrDefault, valueOrDefault2);
								IReadOnlyList<uint> completed = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								ImageCommunicationTarget imageCommunicationTarget = definition.Select(characterRecord, chain, active, completed);
								if ((object)imageCommunicationTarget == null)
								{
									await Reject("No eligible active communication quest");
									return;
								}
								long num2 = inventory.Gold(valueOrDefault, valueOrDefault2);
								if (num2 < definition.Charge || num2 > int.MaxValue)
								{
									await Reject("Insufficient or unrepresentable gold");
									return;
								}
								byte[] response = ImageCommunicationCn115.Success((int)num2 - definition.Charge, reserved);
								byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new
								{
									id = valueOrDefault2,
									Quest = imageCommunicationTarget.Quest,
									Npc = imageCommunicationTarget.Npc,
									Charge = definition.Charge,
									sequence = num
								});
								string key = $"imagecall:{c.ImageCommunicationSession}:{valueOrDefault2}:{num}";
								InventoryUseResult inventoryUseResult;
								try
								{
									inventoryUseResult = inventory.PayImageCommunication(characterRecord, imageCommunicationTarget.Quest, active, completed, (int)num2, definition.Charge, key, identity, response);
								}
								catch (SqliteException ex)
								{
									await Reject($"Payment rolled back ({ex.SqliteErrorCode})");
									return;
								}
								if ((object)inventoryUseResult == null)
								{
									await Reject("State changed before payment");
									return;
								}
								c.ImageCommunicationRequests.Add((valueOrDefault2, num));
								if (!inventoryUseResult.Replayed)
								{
									c.ImageCommunicationUntil[valueOrDefault2] = utcNow.AddMilliseconds(definition.SummonMilliseconds);
									log.Write(ProtocolLogLevel.Info, "IMAGE-COMMUNICATION", $"character={valueOrDefault2} quest={imageCommunicationTarget.Quest} npc={imageCommunicationTarget.Npc} gold={num2}->{num2 - definition.Charge}; awaiting dialogue callback", c.ConnectionId);
									await Send(inventoryUseResult.Response);
								}
								return;
							}
						}
					}
				}
			}
		}
		await Reject("Rejected body, ownership or scene");
		Task Reject(string reason)
		{
			log.Write(ProtocolLogLevel.Warn, "IMAGE-COMMUNICATION", reason, c.ConnectionId);
			return Send(ImageCommunicationCn115.Failure());
		}
		Task Send(byte[] body)
		{
			byte[] array = new byte[(body.Length + 7) / 8 * 8];
			body.CopyTo(array, 0);
			return c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 image communication", ct);
		}
	}
}
