using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MailHandler(ushort opcode, Cn115Mail mail, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public Cn115CashBalanceHandler? CurrencyBalances { get; set; }

	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (opcode is not (95 or 96) || connection.Session.State != SessionState.CharacterSelected
			|| frame.Length < 29 || frame.Length > 821 || (frame.Length - 13) % 8 != 0
			|| frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != opcode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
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
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		Cn115TitleSync.SelectionToken selection = Cn115TitleSync.CaptureSelection(connection);
		string? operationToken = connection.Session.Token;
		bool Current() => !ct.IsCancellationRequested
			&& connection.Session.State == SessionState.CharacterSelected
			&& Cn115TitleSync.IsCurrentSelection(connection, account, id, selection)
			&& ReferenceEquals(connection.Cn115KeyMaterial, keys)
			&& ReferenceEquals(connection.Session.Token, operationToken);
		using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		void EnsureClaimCurrent()
		{
			lifetime.Token.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Mail claim selection changed before commit");
		}
		CharacterRecord characterRecord = characters.Find(account, id);
		if ((object)characterRecord == null || !Current())
		{
			return;
		}
		bool committed = false;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 96)
			{
				bool isOpenRequest = array.Length == 16 && ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) < 0;
				if (isOpenRequest)
				{
					await Send(SystemMailCn115.ListCategory, SystemMailCn115.ListOpcode, mail.BuildList(account, id));
					await Send(1, 96, SystemMailCn115.Open());
					return;
				}
				// 客户端用 96 携带邮件 id 来领取：不再静默丢弃，落到下面的领取路径。
			}
			long[] ids;
			try
			{
				ids = SystemMailCn115.ReadClaim(array);
			}
			catch (System.IO.InvalidDataException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "MAIL", $"领取体被拒 op={opcode} len={array.Length}: {ex.Message}", connection.ConnectionId);
				await Send(1, opcode, SystemMailCn115.Failure(4));
				return;
			}
			if (!Current()) return;
			if (!mail.Claim(account, id, ids, EnsureClaimCurrent))
			{
				log.Write(ProtocolLogLevel.Warn, "MAIL", "Claim rejected: ownership, expiry or capacity", connection.ConnectionId);
				HashSet<long> hashSet = (from m in mail.List(account, id)
					where m.Status != 2 && (m.Status == 1 || m.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
					select m.Id).ToHashSet();
				await Send(1, 95, SystemMailCn115.Failure((ushort)(ids.All(hashSet.Contains) ? 4 : 21)));
				await Send(SystemMailCn115.ListCategory, SystemMailCn115.ListOpcode, mail.BuildList(account, id));
				return;
			}
			// ClaimMail has committed the attachment and token receipt in one transaction.
			committed = true;
			TitleGrantReportCn115 titleGrant = new(0, 0, 0, 0, 0, 0);
			try
			{
				// Reconcile persisted inventory before transport. Claim replay is also a
				// recovery route when the first connection lost its acknowledgement.
				titleGrant = Cn115TitleCollectWiring.Achievements()?.ReportAfterInventoryChange(
					account, id, connection.ConnectionId) ?? titleGrant;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"origin=mail-claim character={id} committed=1 reconciliation failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			}
			Cn115TitleCollectWiring.StageCommittedEntries(connection, account, id, titleGrant, selection, Current, log);
			if (!Current()) return;
			if (CurrencyBalances is not null)
				await CurrencyBalances.SendAsync(connection, account, lifetime.Token);
			if (!Current()) return;
			await inventory.SendBagsAsync(connection, characterRecord, lifetime.Token, Current);
			if (!Current()) return;
			await Send(1, 95, SystemMailCn115.Claim(ids));
			await Send(0, 98, SystemMailCn115.Remove(ids));
			if (!Current()) return;
			await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(
				connection, account, id, titleGrant, log, lifetime.Token, selection, Current);
			log.Write(ProtocolLogLevel.Info, "MAIL", $"Claimed character={id} count={ids.Length}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
		{
			// A departed selection must not receive remaining packets for this claim.
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "MAIL", $"committed={(committed ? 1 : 0)} {ex.Message}", connection.ConnectionId);
			if (opcode == 95 && !committed)
			{
				await Send(1, 95, SystemMailCn115.Failure(19));
			}
		}
		Task Send(byte category, ushort op, byte[] body)
		{
			return Current()
				? connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)), "CN115 mail", lifetime.Token)
				: Task.CompletedTask;
		}
	}
}
