using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PrimerTransformHandler(ICharacterStore characters, Cn115PrimerTransform service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public Cn115Storage? Storage { get; set; }

	public byte Category => 1;

	public ushort OpCode => 2381;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		PrimerTransformCn115.Request request = null;
		byte[] response;
		string? notice = null;
		bool mailed = false;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			request = PrimerTransformCn115.Parse(array);
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Oath/crystal transform requires town");
			}
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110ArmoryWireReplayR322.Primer(valueOrDefault, valueOrDefault2, value, array);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			string phases = "";
			var phaseTimer = System.Diagnostics.Stopwatch.StartNew();
			response = service.Transform(character, operationKey, array, out mailed, (name, elapsed) =>
			{
				if (phases.Length > 0) phases += ",";
				phases += $"{name}={elapsed.TotalMilliseconds:F1}";
			}).Response;
			if (mailed)
			{
				connection.MailPollAt = 0L;
				notice = "部分换下的原誓约/星蕴石或调适返还灵魂已寄至邮箱，请查收。";
			}
			log.Write(ProtocolLogLevel.Info, "PRIMER-TRANSFORM", $"Committed owned oath/crystal exchange; req={Describe(request)}; mailed={mailed}; elapsed={phaseTimer.Elapsed.TotalMilliseconds:F1}ms phases=[{phases}]; payment checked against the character vault option", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "PRIMER-TRANSFORM", $"Not applied: {ex.Message}; req={Describe(request)}", connection.ConnectionId);
			response = PrimerTransformCn115.Result(success: false, options.ArmoryCreationFailureCode, request, options.ArmoryTransformResultValue);
			notice = FormatFailureNotice(ex);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Error, "PRIMER-TRANSFORM", $"Unexpected failure: {ex}; req={Describe(request)}", connection.ConnectionId);
			response = PrimerTransformCn115.Result(success: false, options.ArmoryCreationFailureCode, request, options.ArmoryTransformResultValue);
			notice = "誓约/星蕴石变换未完成：服务端处理异常，请稍后重试。";
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		// Acknowledge opcode 2381 before publishing dependent snapshots, matching opcode 2260.
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 oath/crystal transform result", ct);
		if (notice != null && connection.Session.Owns(stamp))
		{
			await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, notice), "CN115 oath/crystal transform failure notice", ct);
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.SendBagsAsync(connection, character, ct);
		if (service.BulkPayments?.SelectedStorage(character) is {} selected && connection.Session.Owns(stamp))
			await selected.SendAsync(connection, character, ct);
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.Armory.SendAsync(connection, character, ct);
		if (connection.Session.Owns(stamp))
		{
			await inventory.RefreshAsync(connection, character, ct);
		}
	}

	private static string FormatFailureNotice(Exception ex)
	{
		if (ex.Data[typeof(Cn115PrimerTransform)] is Cn115PrimerTransform.MissingSource missing)
		{
			return missing.BagTotal > missing.BagAvailable
				? $"誓约/星蕴石变换未完成：背包中有同名道具但不可用（锁定/封印/过期/已占用），槽位{missing.Slot}，ID {missing.Item}。"
				: missing.ArmoryStock == 0 && missing.WornCount > 0
					? $"誓约/星蕴石变换未完成：目标道具数量不足（槽位{missing.Slot}，ID {missing.Item}，装备库剩余0，身上已穿戴{missing.WornCount}），请再补充1个入库或放背包。"
					: $"誓约/星蕴石变换未完成：装备库与背包中目标道具数量不足（槽位{missing.Slot}，ID {missing.Item}，装备库剩余{missing.ArmoryStock}，本次已占用{missing.ArmoryUsed}）。";
		}
		if (ex.Data[typeof(Cn115EquipmentGold)] is Cn115EquipmentGold.Shortage shortage)
		{
			return shortage.IncludesVault
				? $"金币不足，需要{shortage.Required:N0}金币（背包与账号金库合计不足）。"
				: $"金币不足，需要{shortage.Required:N0}金币。";
		}
		return ex.Message switch
		{
			"Oath/crystal transform requires town" => "誓约/星蕴石变换未完成：请在城镇中进行操作。",
			"No room to preserve the previous oath/crystal" => "誓约/星蕴石变换未完成：装备栏空位不足，无法保留换下的原誓约/星蕴石，请先清理背包。",
			"Insufficient shared equipment material" or "Insufficient bag equipment material" => "誓约/星蕴石变换未完成：所需变换材料不足。",
			"Crystal rarity does not fit the current CN slot" => "誓约/星蕴石变换未完成：所选星蕴石品级无法装备到目标槽位。",
			"Character cannot equip the selected oath/crystal" => "誓约/星蕴石变换未完成：当前角色不满足所选誓约/星蕴石的穿戴条件。",
			"Invalid oath exchange character/window" => "誓约/星蕴石变换未完成：需要角色达到115级并在有效界面中操作。",
			"Oath/crystal ownership or payment changed" => "誓约/星蕴石变换未完成：道具或货币状态已发生变化，请重试。",
			_ => "誓约/星蕴石变换未完成：请求校验未通过，请重试。",
		};
	}

	private static string Describe(PrimerTransformCn115.Request? request)
	{
		if (request == null)
		{
			return "unparsed";
		}
		List<string> rows = new List<string>(12);
		if (!request.Oath.Empty)
		{
			rows.Add($"49->{request.Oath.Item}@{request.Oath.Space}:{request.Oath.Slot}");
		}
		for (int i = 0; i < request.Crystals.Length; i++)
		{
			PrimerTransformCn115.Entry crystal = request.Crystals[i];
			if (!crystal.Empty)
			{
				rows.Add($"{PrimerTransformCn115.CrystalSlot(i)}->{crystal.Item}@{crystal.Space}:{crystal.Slot}");
			}
		}
		return $"group={request.MaterialGroup} single={request.SingleWindow} caller={request.Caller} rows=[{string.Join(',', rows)}]";
	}
}
