using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;
































public sealed class Cn115CompletedQuestProjection
{
	/// <summary>op342：已完成任务列表（category 0）。</summary>
	public const ushort OpCode = 342;

	private readonly ICharacterProgressStore progress;

	private readonly PvfQuestChain? chain;

	private readonly IProtocolLog? log;

	private readonly ConditionalWeakTable<GameConnectionState, Revision> sent = new ConditionalWeakTable<GameConnectionState, Revision>();

	public Cn115CompletedQuestProjection(ICharacterProgressStore progress, PvfQuestChain? chain = null, IProtocolLog? log = null)
	{
		this.progress = progress ?? throw new ArgumentNullException(nameof(progress));
		this.chain = chain;
		this.log = log;
	}

	



	public Projection Project(long account, CharacterRecord character)
	{
		if (character.AccountId != account)
		{
			throw new InvalidDataException("Completed quest projection account does not own the character");
		}
		int[] ordered = progress.CompletedQuests(account, character.Id)
			.Where(id => id > 0 && id < 65535)
			.Select(id => (int)id)
			.Distinct()
			.Order()
			.ToArray();
		int story = 0;
		if (chain != null)
		{
			foreach (int quest in ordered)
			{
				ushort id = (ushort)quest;
				if (chain.Supports(id) && chain.IsStory(id))
				{
					story++;
				}
			}
		}
		return new Projection(character.Id, ordered, story, Fingerprint(ordered));
	}

	/// <summary>投影 → op342 明文体重（<c>u32 count + count×u32</c>，未压缩）。</summary>
	public static byte[] Body(Projection projection)
	{
		ArgumentNullException.ThrowIfNull(projection);
		return QuestCompletionCn115.BuildCompleted(projection.Quests.Select(quest => (uint)quest).ToArray());
	}

	/// <summary>投影 → 可直接发送的 op342 帧（zlib → 补 8 字节 → 加密 → 封包）。</summary>
	public static byte[] Frame(GameConnectionState connection, Projection projection)
	{
		ArgumentNullException.ThrowIfNull(connection);
		byte[] body = Body(projection);
		byte[] compressed;
		using (MemoryStream buffer = new MemoryStream())
		{
			using (ZLibStream zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
			{
				zlib.Write(body);
			}
			compressed = buffer.ToArray();
		}
		byte[] padded = new byte[(compressed.Length + 7) / 8 * 8];
		compressed.CopyTo(padded, 0);
		byte[] material = connection.Cn115KeyMaterial;
		if (material == null || material.Length != 334)
		{
			throw new InvalidDataException("Completed quest frame requires the CN115 key material");
		}
		return GamePacketCn115.Seal(0, OpCode, Cn115PacketCipher.Transform(material, OpCode, padded, encrypt: true), compressed: true);
	}

	/// <summary>
	/// 指纹变了才发。返回是否真的发出了帧（false = 同连接同指纹，已经发过）。
	/// 连接断开会由 <see cref="ConditionalWeakTable{TKey, TValue}"/> 自动回收，不需要手工清理。
	/// </summary>
	public async Task<bool> SendIfChangedAsync(GameConnectionState connection, Projection projection, CancellationToken ct)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(projection);
		if (connection.Disconnected.IsCancellationRequested)
		{
			return false;
		}
		// 只要求「已选角」即可（op342 在初始化链里发，那时状态可能已经是 TownInitializing/InTown，
		// 卡死 CharacterSelected 会把合法的重推挡掉）；密钥材料是否可用由 Frame 抛。
		if (!connection.Session.SelectedCharacterId.HasValue)
		{
			return false;
		}
		Revision previous = sent.GetOrCreateValue(connection);
		if (previous.Value != null && string.Equals(previous.Value, projection.Revision, StringComparison.Ordinal))
		{
			return false;
		}
		byte[] frame = Frame(connection, projection);
		await connection.Sink.SendAsync(frame, "CN115 completed quest projection", ct).ConfigureAwait(false);
		previous.Value = projection.Revision;
		log?.Write(ProtocolLogLevel.Info, "QUESTPROJECTION", $"sent character={projection.Character} quests={projection.Quests.Length} revision={projection.Revision[..12]}");
		return true;
	}

	/// <summary>强制重推（忽略指纹去重，GM/测试用）。</summary>
	public async Task SendAsync(GameConnectionState connection, Projection projection, CancellationToken ct)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(projection);
		await connection.Sink.SendAsync(Frame(connection, projection), "CN115 completed quest projection (forced)", ct).ConfigureAwait(false);
		sent.GetOrCreateValue(connection).Value = projection.Revision;
	}

	/// <summary>内容指纹：id 升序的 SHA-256（十六进制大写），只随完成集变化而变化。</summary>
	public static string Fingerprint(IReadOnlyList<int> ordered)
	{
		ArgumentNullException.ThrowIfNull(ordered);
		byte[] bytes = new byte[ordered.Count * 4];
		for (int i = 0; i < ordered.Count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), ordered[i]);
		}
		return Convert.ToHexString(SHA256.HashData(bytes));
	}

	private sealed class Revision
	{
		public string? Value;
	}

	/// <summary>一份投影：<see cref="Quests"/> 已排序去重，<see cref="StoryCount"/> 依赖 <see cref="PvfQuestChain"/>（未挂链条时为 0）。</summary>
	public sealed record Projection(long Character, int[] Quests, int StoryCount, string Revision)
	{
		public int SideCount => Quests.Length - StoryCount;

		public bool Changed(Projection? previous)
		{
			return previous == null || !string.Equals(previous.Revision, Revision, StringComparison.Ordinal);
		}

		/// <summary>便于日志/诊断的一行摘要。</summary>
		public string Describe()
		{
			StringBuilder builder = new StringBuilder();
			builder.Append("character=").Append(Character);
			builder.Append(" quests=").Append(Quests.Length);
			builder.Append(" story=").Append(StoryCount);
			builder.Append(" side=").Append(SideCount);
			builder.Append(" revision=").Append(Revision, 0, Math.Min(12, Revision.Length));
			return builder.ToString();
		}
	}
}
