using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalAdventureGroupModule(ILocalAdventureGroupCatalog groups, ILocalAdventureGroupStore? store, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop, ILocalAssetsStore? assets, LocalPvfItemTemplates? items, ILocalProgressionCatalog? progression, ILocalEntryStore? entries, IAdventureChallengeCatalog? challenges, ILocalAdventureCollectionCatalog? collection, ILocalWeeklyEliteCatalog? weeklyElite, ILocalAdventureChallengeConditionCatalog? conditions, ILocalAradConquestCatalog? conquest, ILocalAradMercenaryCatalog? mercenary)
{
	private sealed class Handler(ILocalAdventureGroupCatalog groups, ILocalAdventureGroupStore? store, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop, ILocalAssetsStore? assetsStore, LocalPvfItemTemplates? items, ILocalProgressionCatalog? progression, ILocalEntryStore? entries, IAdventureChallengeCatalog? challenges, ILocalAdventureCollectionCatalog? collection, ILocalWeeklyEliteCatalog? weeklyElite, ILocalAdventureChallengeConditionCatalog? conditions, ILocalAradConquestCatalog? conquest, ILocalAradMercenaryCatalog? mercenary, ushort opcode) : IFrameHandler
	{
		public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
		{
			ushort num = packet.Opcode;
			if ((uint)(num - 1929) <= 1u)
			{
				await context.RecordResultAsync("AdventureProbe" + packet.Opcode, Convert.ToHexString(packet.Body));
				return new RouteResult("AdventureProbe", packet.Body.Length.ToString());
			}
			try
			{
				return await HandleCoreAsync(packet, context, token);
			}
			catch (LocalEntryLeaseException ex)
			{
				LocalAccountSnapshot localAccountSnapshot = context.Session.Snapshot.Get<LocalAccountSnapshot>();
				await context.RecordResultAsync("LocalAdventureLeaseLost", $"{packet.Opcode}: {ex.Message} acct.Epoch={localAccountSnapshot?.Epoch} acct.Owner={localAccountSnapshot?.OwnerGuid} acct.Char={localAccountSnapshot?.Selected?.Id} acct.Rev={localAccountSnapshot?.Selected?.Revision}");
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence, new byte[3] { 0, 15, 1 }), token);
				return new RouteResult("LocalAdventureLeaseLost");
			}
		}

		public async ValueTask<RouteResult> HandleCoreAsync(WirePacket packet, RouteContext context, CancellationToken token)
		{
			byte[] request = packet.Body.ToArray();
			LocalAccountSnapshot account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
			LocalCharacter character = account?.Selected;
			ushort userId = (ushort)(((object)character == null || character.Id <= 0) ? 1 : character.Id);
			LocalAdventureGroupState state = null;
			if (store != null && (object)account != null)
			{
				try
				{
					state = await store.ReadAdventureGroupAsync(account.Account, token);
				}
				catch (LocalEntryPersistenceException)
				{
					state = null;
				}
			}
			LocalAdventureGroupSummary summary = (((object)character == null) ? LocalAdventureGroupSummary.Empty : groups.Calculate(new _003C_003Ez__ReadOnlySingleElementList<byte>(character.Level)));
			ushort num = opcode;
			if ((num == 1430 || num == 1436) ? true : false)
			{
				byte[] nick = await RenameAsync(request, opcode == 1430, account, store, token);
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, nick), token);
				if (opcode == 1430 && nick.Length != 0 && nick[0] == 1 && (object)account != null && store != null)
				{
					LocalAdventureGroupState state2 = await store.ReadAdventureGroupAsync(account.Account, token);
					await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, account, state2, groups, adventure, shop, challenges, token, conditions);
				}
				Func<string, string?, ValueTask> recordResultAsync = context.RecordResultAsync;
				int requestOpcode = opcode;
				string requestHex = Convert.ToHexString(request);
				string replyHex = Convert.ToHexString(nick);
				string groupNow = ((store == null || (object)account == null) ? "-" : (await store.ReadAdventureGroupAsync(account.Account, token)).GroupName);
				await recordResultAsync("LocalAdventureNickname", JsonSerializer.Serialize(new
				{
					RequestOpcode = requestOpcode,
					RequestHex = requestHex,
					ReplyHex = replyHex,
					GroupNow = groupNow
				}));
				return new RouteResult("LocalAdventureNickname");
			}
			if (opcode == 1468)
			{
				if ((object)account == null || request.Length < 2 || ((ReadOnlySpan<byte>)request.AsSpan(2)).IndexOfAnyExcept((byte)0) >= 0)
				{
					await SendFailureAsync(opcode, 3);
					return new RouteResult("LocalAdventureRegisterQueryRejected");
				}
				byte job = request[0];
				byte packed = request[1];
				ImmutableArray<LocalCharacter> immutableArray = (account.Characters.IsDefault ? ImmutableArray<LocalCharacter>.Empty : account.Characters);
				LocalCharacter[] candidates = immutableArray.Where((LocalCharacter c) => Eligible(c, job, packed) && (collection == null || collection.IsKnownKey(c.Job, (byte)(c.Gameplay.Progression.GrowType & 0xF)))).Take(255).ToArray();
				byte groupTag = GroupTag(account.Selected ?? candidates.FirstOrDefault());
				if (groupTag == 0)
				{
					groupTag = 1;
				}
				// 旧版 @4 恒 0，所以这里不再需要读 MasteryExperience/CharacterExperience
				// （之前每次 1468 都多读一次 ReadAradAsync，纯开销）。
				byte[] array = new byte[4 + candidates.Length * 52];
				array[0] = 1;
				array[1] = 1;
				array[2] = groupTag;
				array[3] = (byte)candidates.Length;
				for (int num2 = 0; num2 < candidates.Length; num2++)
				{
					LocalCharacter localCharacter = candidates[num2];
					Span<byte> target = array.AsSpan(4 + num2 * 52, 52);
					// 旧服务器（old2026 LocalAdventureGroupModule.cs:116-125）原版布局：
					// @0=职业 @1=分支 @4=0 @8=角色等级 @12=登记令牌 @20=名字(30B) @50=觉醒(u16)。
					// 之前把 @0/@1 清零、@4 写熟练度是错误结论（会导致角色卡"设置"后客户端不认）。
					target[0] = localCharacter.Job;
					target[1] = LocalAdventureGroupPackets.GrowCode(localCharacter.Gameplay.Progression.GrowType);
					LocalAdventureGroupPackets.W32(target, 4, 0u);
					LocalAdventureGroupPackets.W32(target, 8, localCharacter.Level);
					LocalAdventureGroupPackets.W32(target, 12, RegistrationToken(account, localCharacter));
					byte[] array2 = LocalAdventureGroupPackets.NamePrefix(localCharacter.Name, 29);
					if (array2.Length != 0)
					{
						array2.CopyTo(target.Slice(20));
					}
					LocalAdventureGroupPackets.W16(target, 50, LocalAdventureGroupPackets.Awakening(localCharacter.Gameplay.Progression.GrowType));
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, array), token);
				await context.RecordResultAsync("LocalAdventureRegisterQuery", JsonSerializer.Serialize(new
				{
					Candidates = candidates.Length,
					Candidate0Hex = ((candidates.Length == 0) ? null : Convert.ToHexString(array.AsSpan(4, 52))),
					Mastery = ((candidates.Length == 0) ? (-1) : ((int)BitConverter.ToUInt32(array, 8))),
					Level = ((candidates.Length == 0) ? (-1) : ((int)BitConverter.ToUInt32(array, 12))),
					GroupTag = groupTag,
					Job = job,
					Packed = packed,
					RequestHex = Convert.ToHexString(request)
				}));
				return new RouteResult("LocalAdventureRegisterQuery");
			}
			if (opcode == 1469)
			{
				// 诊断降噪：原来的无条件 LocalAdventureRegisterRaw 已去掉，只在失败路径带 hex（见下方两处失败日志）。
				// 解除判定（旧服务器 old2026 LocalAdventureGroupModule.cs:136 原版）：
				// 3 字节老格式，或 7 字节以上且 u32@1（token/角色 id）为 0。
				// 之前那两条"token 不匹配任何角色 → 解除""token 对应角色已在 Representatives → 解除"是发明逻辑，已删除。
				if ((object)account != null && store != null && request.Length >= 3 && (request.Length == 3 || (request.Length >= 7 && BitConverter.ToUInt32(request, 1) == 0)))
				{
					byte cancelJob = ((request.Length >= 7) ? request[5] : request[1]);
					byte cancelPacked = ((request.Length >= 7) ? request[6] : request[2]);
					try
					{
						LocalAdventureRepresentative removed = (await store.ReadAdventureGroupAsync(account.Account, token)).Representatives.FirstOrDefault((LocalAdventureRepresentative localAdventureRepresentative) => localAdventureRepresentative.Job == cancelJob && LocalAdventureGroupPackets.GrowCode(localAdventureRepresentative.PackedGrow) == LocalAdventureGroupPackets.GrowCode(cancelPacked));
						LocalCharacter removedCharacter = (((object)removed == null) ? null : account.Characters.FirstOrDefault((LocalCharacter localCharacter6) => localCharacter6.Id == removed.CharacterId));
						LocalAdventureGroupState afterCancel = await store.UnregisterRepresentativeAsync(account.Account, cancelJob, LocalAdventureGroupPackets.GrowCode(cancelPacked), token);
						LocalCharacter localCharacter2 = account.Selected ?? account.Characters.FirstOrDefault();
						byte cancelGroup = (byte)(((object)localCharacter2 != null) ? CollectionGroup(localCharacter2) : 0);
						byte[] array3 = new byte[((object)removedCharacter == null) ? 12 : 64];
						array3[0] = 1;
						BitConverter.TryWriteBytes(array3.AsSpan(1), 3u);
						array3[5] = cancelGroup;
						array3[6] = (byte)Math.Min(255, afterCancel.Representatives.Count((LocalAdventureRepresentative r) => r.GroupTag == cancelGroup));
						// 旧服务器（old2026:145）：@7 恒 0，不是"组是否已满"。
						array3[7] = 0;
						BitConverter.TryWriteBytes(array3.AsSpan(8), ((object)removedCharacter != null) ? 52u : 0u);
						if ((object)removedCharacter != null)
						{
							Span<byte> target2 = array3.AsSpan(12, 52);
							byte growType = removedCharacter.Gameplay.Progression.GrowType;
							target2[0] = removedCharacter.Job;
							target2[1] = LocalAdventureGroupPackets.GrowCode(growType);
							byte[] array4 = LocalAdventureGroupPackets.NamePrefix(removedCharacter.Name, 29);
							if (array4.Length != 0)
							{
								array4.CopyTo(target2.Slice(12));
							}
							// 旧服务器（old2026:164）：@42 恒 1（常量），不是组 id。
						target2[42] = 1;
							LocalAdventureGroupPackets.W16(target2, 44, LocalAdventureGroupPackets.Awakening(growType));
							LocalAdventureGroupPackets.W32(target2, 48, removedCharacter.Level);
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, array3), token);
						await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, account, afterCancel, groups, adventure, shop, challenges, token, conditions);
						if ((object)removed == null)
						{
							// 命中"解除"但登记表里没有对应条目：照样回成功 + 推全量（否则玩家点了像没反应）。
							await context.RecordResultAsync("LocalAdventureRegisterCancelNoop", JsonSerializer.Serialize(new
							{
								Hex = Convert.ToHexString(request),
								Job = cancelJob,
								Packed = cancelPacked,
								Remaining = afterCancel.Representatives.Length
							}));
						}
						else
						{
							await context.RecordResultAsync("LocalAdventureRegisterCancel", Convert.ToHexString(request));
						}
					}
					catch (LocalEntryPersistenceException ex2)
					{
						await context.RecordResultAsync("LocalAdventureRegisterCancelFailed", ex2.Message + "; hex=" + Convert.ToHexString(request));
					}
					return new RouteResult("LocalAdventureRegisterCancel");
				}
				if ((object)account == null || store == null || request.Length < 7 || ((ReadOnlySpan<byte>)request.AsSpan(7)).IndexOfAnyExcept((byte)0) >= 0)
				{
					await SendFailureAsync(opcode, 3);
					return new RouteResult("LocalAdventureRegisterCommitRejected");
				}
				byte b = request[0];
				uint tokenId = BitConverter.ToUInt32(request, 1);
				byte job2 = request[5];
				byte packed2 = request[6];
				LocalCharacter chosen = account.Characters.FirstOrDefault((LocalCharacter c) => Eligible(c, job2, packed2) && RegistrationToken(account, c) == tokenId);
				if ((object)chosen == null || b != GroupTag(account.Selected ?? chosen) || (collection != null && !collection.IsKnownKey(job2, LocalAdventureGroupPackets.GrowCode(chosen.Gameplay.Progression.GrowType))))
				{
					await context.RecordResultAsync("LocalAdventureRegisterCommitRejectedDetail", JsonSerializer.Serialize(new
					{
						RequestHex = Convert.ToHexString(request),
						Length = request.Length,
						Flag = b,
						Token = tokenId,
						Job = job2,
						Packed = packed2,
						Candidates = account.Characters.Length
					}));
					await SendFailureAsync(opcode, 19);
					return new RouteResult("LocalAdventureRegisterCommitRejected");
				}
				try
				{
					byte groupIndex = CollectionGroup(chosen);
					LocalAdventureGroupState afterCancel = await store.RegisterRepresentativeAsync(account.Account, new LocalAdventureRepresentative(groupIndex, job2, LocalAdventureGroupPackets.GrowCode(chosen.Gameplay.Progression.GrowType), chosen.Id), token);
					int num3 = 1;
					byte[] array5 = new byte[12 + 52 * num3];
					array5[0] = 1;
					BitConverter.TryWriteBytes(array5.AsSpan(1), 3u);
					array5[5] = groupIndex;
					array5[6] = (byte)Math.Min(255, afterCancel.Representatives.Count((LocalAdventureRepresentative r) => r.GroupTag == groupIndex));
					// 旧服务器（old2026:205）：@7 恒 0。
					array5[7] = 0;
					BitConverter.TryWriteBytes(array5.AsSpan(8), 52u);
					Span<byte> target3 = array5.AsSpan(12, 52);
					byte growType2 = chosen.Gameplay.Progression.GrowType;
					target3[0] = job2;
					target3[1] = LocalAdventureGroupPackets.GrowCode(growType2);
					LocalAdventureGroupPackets.W32(target3, 4, 0u);
					byte[] array6 = LocalAdventureGroupPackets.NamePrefix(chosen.Name, 29);
					if (array6.Length != 0)
					{
						array6.CopyTo(target3.Slice(12));
					}
					// 旧服务器（old2026:213）：@42 恒 1（常量）。
					target3[42] = 1;
					LocalAdventureGroupPackets.W16(target3, 44, LocalAdventureGroupPackets.Awakening(growType2));
					LocalAdventureGroupPackets.W32(target3, 48, chosen.Level);
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, array5), token);
					await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, account, afterCancel, groups, adventure, shop, challenges, token, conditions);
				}
				catch (LocalEntryPersistenceException)
				{
					await SendFailureAsync(opcode, 22);
				}
				await context.RecordResultAsync("LocalAdventureRegisterCommit", Convert.ToHexString(request));
				return new RouteResult("LocalAdventureRegisterCommit");
			}
			num = opcode;
			if ((uint)(num - 1015) <= 2u)
			{
				int num4 = ((opcode == 1016) ? 8 : ((opcode != 1017) ? 1 : 5));
				if ((object)account == null || store == null || (object)state == null || request.Length < num4 || request[0] == 0 || ((ReadOnlySpan<byte>)request.AsSpan(num4)).IndexOfAnyExcept((byte)0) >= 0)
				{
					await SendCollectionFailureAsync(3);
					return new RouteResult("LocalAdventureCollectionRejected");
				}
				byte box = request[0];
				LocalPvfCollectionBoxCatalog localPvfCollectionBoxCatalog;
				try
				{
					localPvfCollectionBoxCatalog = items?.CollectionBoxCatalog();
				}
				catch (IOException)
				{
					localPvfCollectionBoxCatalog = null;
				}
				if (localPvfCollectionBoxCatalog == null || !localPvfCollectionBoxCatalog.Contains(box))
				{
					await SendCollectionFailureAsync(3);
					return new RouteResult("LocalAdventureCollectionRejected");
				}
				if (opcode == 1015)
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[2] { box, box }), token);
					await context.RecordResultAsync("LocalAdventureCollectionQuery", JsonSerializer.Serialize(new { box }));
					return new RouteResult("LocalAdventureCollectionQuery");
				}
				if (opcode == 1016 && assetsStore != null)
				{
					if (request[1] != 0)
					{
						await SendCollectionFailureAsync(3);
						return new RouteResult("LocalAdventureCollectionRejected");
					}
					ushort bagSlot = BitConverter.ToUInt16(request, 2);
					int num5 = BitConverter.ToInt32(request, 4);
					if (num5 <= 0)
					{
						await SendCollectionFailureAsync(3);
						return new RouteResult("LocalAdventureCollectionRejected");
					}
					uint itemId = (uint)num5;
					int configuredSlot = localPvfCollectionBoxCatalog.SlotFor(box, itemId);
					if (configuredSlot < 0 || state.CollectionItems.Any((LocalAdventureCollectionItem i) => i.Box == box && (i.Slot == configuredSlot || i.Item.Template.TemplateId == itemId)))
					{
						await SendCollectionFailureAsync(19);
						return new RouteResult("LocalAdventureCollectionRejected");
					}
					try
					{
						LocalAssetsSnapshot localAssetsSnapshot = await assetsStore.ReadAssetsAsync(account, token);
						LocalItemAsset row = localAssetsSnapshot.Items.FirstOrDefault((LocalItemAsset i) => i.Location == 0 && i.Slot == bagSlot && i.Template.TemplateId == itemId && i.Count != 0);
						if ((object)row == null)
						{
							await SendCollectionFailureAsync(3);
							return new RouteResult("LocalAdventureCollectionRejected");
						}
						LocalAssetsSnapshot next = LocalAssetMutations.PlanChange(account, localAssetsSnapshot, ImmutableCollectionsMarshal.AsImmutableArray(new LocalAssetDebit[1]
						{
							new LocalAssetDebit(row.InstanceId, 1u)
						}), ImmutableArray<LocalAssetGrant>.Empty, new LocalWalletChange(0L, 0L, 0L));
						IPreparedLocalAssetsWrite write = await assetsStore.PrepareAdventurePurchaseAsync(account, localAssetsSnapshot, next, null, token);
						ushort slot = (ushort)configuredSlot;
						LocalAdventureCollectionItem item = new LocalAdventureCollectionItem(box, slot, row with
						{
							Count = 1u
						});
						await store.SaveCollectionItemAsync(account.Account, item, token);
						try
						{
							write.Commit();
						}
						catch
						{
							await store.RemoveCollectionItemAsync(account.Account, box, itemId, token);
							throw;
						}
						await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(write.ProposedAccount, write.ProposedAssets), token);
						LocalAssetsSnapshot proposedAssets = write.ProposedAssets;
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, LocalAssetsModule.BagPacket(proposedAssets)), token);
						LocalAdventureGroupState state3 = await store.ReadAdventureGroupAsync(account.Account, token);
						await SendCollectionStateAsync(context, packet.Sequence, state3, box, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						await context.RecordResultAsync("LocalAdventureCollectionPlace", JsonSerializer.Serialize(new
						{
							box = box,
							itemId = itemId,
							slot = slot,
							bagSlot = bagSlot,
							ClientUI = "NOT_OBSERVED"
						}));
						return new RouteResult("LocalAdventureCollectionPlace");
					}
					catch (Exception ex5) when ((ex5 is InvalidDataException || ex5 is LocalEntryPersistenceException || ex5 is LocalEntryLeaseException) ? true : false)
					{
						await SendCollectionFailureAsync(204);
						await context.RecordResultAsync("LocalAdventureCollectionPlaceFailed", ex5.Message);
						return new RouteResult("LocalAdventureCollectionPlaceRejected", ex5.Message);
					}
				}
				if (opcode == 1017 && assetsStore != null)
				{
					int num6 = BitConverter.ToInt32(request, 1);
					if (num6 <= 0)
					{
						await SendCollectionFailureAsync(3);
						return new RouteResult("LocalAdventureCollectionRejected");
					}
					uint itemId2 = (uint)num6;
					LocalAdventureCollectionItem held = state.CollectionItems.FirstOrDefault((LocalAdventureCollectionItem i) => i.Box == box && i.Item.Template.TemplateId == itemId2);
					if ((object)held == null)
					{
						await SendCollectionFailureAsync(19);
						return new RouteResult("LocalAdventureCollectionRejected");
					}
					try
					{
						LocalAssetsSnapshot before = await assetsStore.ReadAssetsAsync(account, token);
						LocalAssetGrant localAssetGrant = new LocalAssetGrant(held.Item.Template, 1u, held.Item.Attributes, held.Item.Raw119, held.Item.Detail, held.Item.InstanceId);
						LocalAssetsSnapshot next2 = LocalAssetMutations.PlanChange(account, before, ImmutableArray<LocalAssetDebit>.Empty, ImmutableCollectionsMarshal.AsImmutableArray(new LocalAssetGrant[1] { localAssetGrant }), new LocalWalletChange(0L, 0L, 0L));
						IPreparedLocalAssetsWrite write = await assetsStore.PrepareAdventurePurchaseAsync(account, before, next2, null, token);
						write.Commit();
						await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(write.ProposedAccount, write.ProposedAssets), token);
						await store.RemoveCollectionItemAsync(account.Account, box, itemId2, token);
						LocalAssetsSnapshot proposedAssets2 = write.ProposedAssets;
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, LocalAssetsModule.BagPacket(proposedAssets2)), token);
						LocalAdventureGroupState state4 = await store.ReadAdventureGroupAsync(account.Account, token);
						await SendCollectionStateAsync(context, packet.Sequence, state4, box, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						return new RouteResult("LocalAdventureCollectionTake");
					}
					catch (Exception ex6) when ((ex6 is InvalidDataException || ex6 is LocalEntryPersistenceException || ex6 is LocalEntryLeaseException) ? true : false)
					{
						await SendCollectionFailureAsync(204);
						await context.RecordResultAsync("LocalAdventureCollectionTakeFailed", ex6.Message);
						return new RouteResult("LocalAdventureCollectionTakeRejected", ex6.Message);
					}
				}
				await SendCollectionFailureAsync(3);
				return new RouteResult("LocalAdventureCollectionRejected");
			}
			if (opcode == 781)
			{
				byte groupTag = (byte)((request.Length == 0) ? 1 : request[0]);
				ImmutableArray<LocalCharacter> immutableArray2 = (((object)account == null || account.Characters.IsDefault) ? ImmutableArray<LocalCharacter>.Empty : account.Characters);
				LocalCharacter[] candidates = immutableArray2.Where((LocalCharacter c) => c.Id != 0 && !string.IsNullOrEmpty(c.Name)).Take(255).ToArray();
				List<byte> list = new List<byte>(8 + candidates.Length * 40);
				list.Add(groupTag);
				list.Add((byte)candidates.Length);
				LocalCharacter[] array7 = candidates;
				foreach (LocalCharacter localCharacter3 in array7)
				{
					byte[] array8 = LocalAdventureGroupPackets.NamePrefix(localCharacter3.Name, 29);
					list.AddRange(BitConverter.GetBytes((uint)array8.Length));
					list.AddRange(array8);
					list.Add(0);
					list.AddRange(BitConverter.GetBytes((ushort)localCharacter3.Level));
					list.Add(localCharacter3.Job);
					list.Add(LocalAdventureGroupPackets.GrowCode(localCharacter3.Gameplay.Progression.GrowType));
					list.Add(LocalAdventureGroupPackets.Awakening(localCharacter3.Gameplay.Progression.GrowType));
					list.Add(0);
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 705, packet.Sequence, list.ToArray()), token);
				int[] savedColumns = (weeklyElite?.DefaultColumns ?? ImmutableArray<int>.Empty).Select((int id) => id).ToArray();
				if ((object)account != null && store != null)
				{
					try
					{
						LocalAradState localAradState = await store.ReadAradAsync(account.Account, token);
						if (!localAradState.WeeklyConfig.IsDefaultOrEmpty && localAradState.WeeklyConfig.Length == 5)
						{
							savedColumns = localAradState.WeeklyConfig.Select((Func<byte, int>)((byte result4) => result4)).ToArray();
						}
					}
					catch (LocalEntryPersistenceException)
					{
					}
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 708, packet.Sequence, LocalAdventureGroupPackets.ColumnConfig(savedColumns)), token);
				if ((object)account != null && store != null)
				{
					try
					{
						ImmutableDictionary<ushort, LocalWeeklyEliteGroup> immutableDictionary = await store.ReadWeeklyEliteAsync(account.Account, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1762, packet.Sequence, LocalAdventureGroupPackets.EliteGroups(immutableDictionary)), token);
					}
					catch (LocalEntryPersistenceException ex8)
					{
						await context.RecordResultAsync("LocalAdventureWeeklyEliteGroupsFailed", ex8.Message);
					}
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
				await context.RecordResultAsync("LocalAdventureWeeklyElite", JsonSerializer.Serialize(new
				{
					Characters = candidates.Length,
					GroupId = groupTag
				}));
				return new RouteResult("LocalAdventureWeeklyElite");
			}
			num = opcode;
			if (((uint)(num - 782) <= 1u || num == 1718 || num == 1810) ? true : false)
			{
				if (opcode == 1810)
				{
					if ((object)account == null || store == null || request.Length < 2)
					{
						await SendFailureAsync(opcode, 19);
						return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
					}
					ushort slot = BitConverter.ToUInt16(request, 0);
					try
					{
						ImmutableDictionary<ushort, LocalWeeklyEliteGroup> immutableDictionary2 = await store.ReadWeeklyEliteAsync(account.Account, token);
						List<LocalEliteActor> actors = new List<LocalEliteActor>(3);
						if (immutableDictionary2.TryGetValue(slot, out var value))
						{
							int[] slots = value.Slots;
							foreach (int slot2 in slots)
							{
								if (slot2 >= 0)
								{
									LocalCharacter localCharacter4 = account.Characters.FirstOrDefault((LocalCharacter c) => c.StorageSlot == slot2);
									if ((object)localCharacter4 != null && localCharacter4.Id != 0)
									{
										actors.Add(new LocalEliteActor(localCharacter4.Id, localCharacter4.Name, localCharacter4.Job, localCharacter4.Level, localCharacter4.Gameplay.Progression.GrowType, null, null, null, null, null, 0, 0));
									}
								}
							}
						}
						ushort owner = account.Selected?.Id ?? actors.FirstOrDefault()?.CharacterId ?? 0;
						if (actors.Count == 0 || owner == 0)
						{
							await SendFailureAsync(opcode, 19);
							return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1382, packet.Sequence, LocalEliteActorPackets.Actors(owner, actors)), token);
						byte[] array9 = LocalEliteActorPackets.Combos(actors);
						if (array9.Length != 0 && array9[0] != 0)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1385, packet.Sequence, array9), token);
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1887, packet.Sequence, request), token);
						await context.RecordResultAsync("LocalAdventureWeeklyEliteLoad", JsonSerializer.Serialize(new
						{
							Group = slot,
							Actors = actors.Count,
							Owner = owner
						}));
					}
					catch (LocalEntryPersistenceException ex9)
					{
						await context.RecordResultAsync("LocalAdventureWeeklyEliteLoadFailed", ex9.Message);
						await SendFailureAsync(opcode, 22);
					}
					catch (ProtocolException ex10)
					{
						await context.RecordResultAsync("LocalAdventureWeeklyEliteLoadRejected", ex10.Message);
						await SendFailureAsync(opcode, 19);
					}
					return new RouteResult("LocalAdventureWeeklyEliteLoad");
				}
				if (opcode == 782)
				{
					byte groupTag = (byte)((request.Length == 0) ? 1 : request[0]);
					int requestOpcode = ((request.Length > 2) ? request[2] : 0);
					List<LocalCharacter> picked = new List<LocalCharacter>(Math.Clamp(requestOpcode, 0, 255));
					int num8 = 3;
					for (int num9 = 0; num9 < requestOpcode; num9++)
					{
						if (num8 + 4 > request.Length)
						{
							break;
						}
						uint num10 = BitConverter.ToUInt32(request, num8);
						num8 += 4;
						bool flag = ((num10 > 29 || num10 == 0) ? true : false);
						if (flag || num8 + (int)num10 > request.Length)
						{
							break;
						}
						string name = Encoding.GetEncoding(54936).GetString(request, num8, (int)num10);
						num8 += (int)num10;
						LocalCharacter match = account?.Characters.FirstOrDefault((LocalCharacter c) => string.Equals(c.Name, name, StringComparison.Ordinal));
						if ((object)match != null && picked.All((LocalCharacter p) => p.Id != match.Id))
						{
							picked.Add(match);
						}
					}
					byte[] array10 = new byte[252];
					for (int num11 = 0; num11 < 224; num11 += 4)
					{
						BitConverter.TryWriteBytes(array10.AsSpan(num11), -100);
					}
					List<byte> list2 = new List<byte>(8 + picked.Count * 285)
					{
						groupTag,
						(byte)picked.Count
					};
					foreach (LocalCharacter item4 in picked)
					{
						byte[] array11 = LocalAdventureGroupPackets.NamePrefix(item4.Name, 29);
						list2.AddRange(BitConverter.GetBytes((uint)array11.Length));
						list2.AddRange(array11);
						list2.AddRange(array10);
					}
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 706, packet.Sequence, list2.ToArray()), token);
					await context.RecordResultAsync("LocalAdventureWeeklyEliteSelect", JsonSerializer.Serialize(new
					{
						Group = groupTag,
						Requested = requestOpcode,
						Accepted = picked.Count
					}));
				}
				else if (opcode == 1718)
				{
					if ((object)account == null || store == null || request.Length < 531 || request.Length > 546 || ((ReadOnlySpan<byte>)request.AsSpan(531)).IndexOfAnyExcept((byte)0) >= 0)
					{
						await SendFailureAsync(opcode, 19);
						return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
					}
					ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(13));
					if (weeklyElite != null && weeklyElite.Groups.Count > 0 && !weeklyElite.Groups.ContainsKey(slot))
					{
						await SendFailureAsync(opcode, 19);
						return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
					}
					int[] savedColumns = new int[3];
					int[][] array12 = new int[3][];
					for (int num12 = 0; num12 < 3; num12++)
					{
						List<int> list3 = new List<int>(30);
						for (int num13 = 0; num13 < 30; num13++)
						{
							int num14 = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(171 + 120 * num12 + num13 * 4));
							if (num14 <= 0)
							{
								break;
							}
							if (!list3.Contains(num14))
							{
								list3.Add(num14);
							}
						}
						array12[num12] = list3.ToArray();
					}
					HashSet<(byte, byte)> hashSet = new HashSet<(byte, byte)>();
					for (int num15 = 0; num15 < 3; num15++)
					{
						int value2 = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(39 + num15 * 4));
						savedColumns[num15] = value2;
						if (value2 >= 0)
						{
							LocalCharacter localCharacter5 = account.Characters.FirstOrDefault((LocalCharacter c) => c.StorageSlot == value2);
							if ((object)localCharacter5 == null || localCharacter5.Level < 100 || string.IsNullOrEmpty(localCharacter5.Name))
							{
								await SendFailureAsync(opcode, 19);
								return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
							}
							byte item2 = (byte)(localCharacter5.Gameplay.Progression.GrowType & 0xF);
							if (!hashSet.Add((localCharacter5.Job, item2)))
							{
								await SendFailureAsync(opcode, 19);
								return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
							}
						}
					}
					try
					{
						await store.WriteWeeklyEliteAsync(account.Account, slot, new LocalWeeklyEliteGroup(savedColumns, array12), token);
						ImmutableDictionary<ushort, LocalWeeklyEliteGroup> immutableDictionary3 = await store.ReadWeeklyEliteAsync(account.Account, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1762, packet.Sequence, LocalAdventureGroupPackets.EliteGroups(immutableDictionary3)), token);
						await context.RecordResultAsync("LocalAdventureWeeklyEliteSubmit", JsonSerializer.Serialize(new
						{
							Group = slot,
							Slots = savedColumns
						}));
					}
					catch (LocalEntryPersistenceException ex11)
					{
						await context.RecordResultAsync("LocalAdventureWeeklyEliteSubmitFailed", ex11.Message);
						await SendFailureAsync(opcode, 22);
						return new RouteResult("LocalAdventureWeeklyEliteSubmitRejected");
					}
				}
				else
				{
					int[] savedColumns = (weeklyElite?.DefaultColumns ?? ImmutableArray<int>.Empty).Select((int id) => id).ToArray();
					if ((object)account != null && store != null && request.Length >= 5)
					{
						byte[] submitted = request.AsSpan(0, 5).ToArray();
						if (submitted.All((byte b3) => b3 == byte.MaxValue || b3 <= 27) && submitted.Where((byte b3) => b3 != byte.MaxValue).Distinct().Count() == submitted.Count((byte b3) => b3 != byte.MaxValue))
						{
							try
							{
								await store.MutateAradAsync(account.Account, (LocalAradState configState) => configState with
								{
									WeeklyConfig = submitted.ToImmutableArray()
								}, token);
								savedColumns = ((IEnumerable<byte>)submitted).Select((Func<byte, int>)((byte result4) => result4)).ToArray();
							}
							catch (LocalEntryPersistenceException ex12)
							{
								await context.RecordResultAsync("LocalAdventureWeeklyConfigFailed", ex12.Message);
							}
						}
					}
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 708, packet.Sequence, LocalAdventureGroupPackets.ColumnConfig(savedColumns)), token);
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
				await context.RecordResultAsync("LocalAdventureWeeklyEliteOp", Convert.ToHexString(request));
				return new RouteResult("LocalAdventureWeeklyEliteOp");
			}
			if (Array.IndexOf(AradOpcodes, opcode) >= 0)
			{
				num = opcode;
				bool flag = ((num == 1795 || (uint)(num - 1798) <= 1u) ? true : false);
				if (flag && (object)account != null && store != null)
				{
					try
					{
						LocalAradState localAradState2 = await store.ReadAradAsync(account.Account, token);
						if (opcode == 1795)
						{
							if (request.Length < 8)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradAbilityRejected");
							}
							uint slot3 = BitConverter.ToUInt32(request, 0);
							uint want = BitConverter.ToUInt32(request, 4);
							if (slot3 > 4 || want > 40 || (slot3 == 4 && want != 0))
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradAbilityRejected");
							}
							ushort[] ranks = (localAradState2.AbilityRanks.IsDefaultOrEmpty ? new ushort[4] : localAradState2.AbilityRanks.ToArray());
							// 1878 只认 4 个档位：不足补齐、历史脏数据（5 个）截断，slot 4 走下面"全清"分支。
							if (ranks.Length != 4)
							{
								Array.Resize(ref ranks, 5);   // 旧版是 5 档（第 5 档=全清），短 2 字节客户端会越界读
							}
							uint num16 = localAradState2.AbilityPoints + (uint)(int)((IEnumerable<ushort>)ranks).Sum((Func<ushort, long>)((ushort r) => r));
							if (slot3 == 4)
							{
								Array.Clear(ranks, 0, ranks.Length);
							}
							else
							{
								if ((uint)((int)((IEnumerable<ushort>)ranks).Sum((Func<ushort, long>)((ushort r) => r)) - ranks[slot3] + (int)want) > num16)
								{
									await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
									return new RouteResult("LocalAdventureAradAbilityRejected");
								}
								ranks[slot3] = (ushort)want;
							}
							uint left = num16 - (uint)(int)((IEnumerable<ushort>)ranks).Sum((Func<ushort, long>)((ushort r) => r));
							await store.WriteAradAsync(account.Account, localAradState2 with
							{
								AbilityPoints = left,
								AbilityRanks = ranks.ToImmutableArray()
							}, token);
							byte[] array13 = new byte[5] { 1, 0, 0, 0, 0 };
							BitConverter.TryWriteBytes(array13.AsSpan(1), slot3);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, array13), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1878, packet.Sequence, LocalAradPackets.AbilityPoints(left, ranks)), token);
							await context.RecordResultAsync("LocalAdventureAradAbility", JsonSerializer.Serialize(new
							{
								Slot = slot3,
								Want = want,
								Left = left
							}));
							return new RouteResult("LocalAdventureAradAbility");
						}
						if (request.Length < 4)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradPresetRejected");
						}
						uint preset = BitConverter.ToUInt32(request, 0);
						if (preset > 9)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradPresetRejected");
						}
						byte[] array14 = new byte[73];
						BitConverter.TryWriteBytes(array14, (int)preset);
						if (opcode == 1799)
						{
							if (request.Length >= 8)
							{
								uint num17 = BitConverter.ToUInt32(request, 4);
								if (num17 != 0 && num17 <= 20 && 8 + num17 <= request.Length)
								{
									request.AsSpan(8, (int)num17).CopyTo(array14.AsSpan(4));
								}
							}
						}
						else
						{
							int num18 = Math.Min(69, request.Length - 4);
							if (num18 > 0)
							{
								request.AsSpan(4, num18).CopyTo(array14.AsSpan(4));
							}
						}
						ImmutableDictionary<int, string> presets = localAradState2.Presets.SetItem((int)preset, Convert.ToHexString(array14));
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
						{
							Presets = presets
						}, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1879, packet.Sequence, LocalAradPackets.Presets(presets)), token);
						await context.RecordResultAsync("LocalAdventureAradPreset", JsonSerializer.Serialize(new
						{
							Opcode = opcode,
							Preset = preset,
							Length = request.Length
						}));
						return new RouteResult("LocalAdventureAradPreset");
					}
					catch (LocalEntryPersistenceException ex13)
					{
						await context.RecordResultAsync("LocalAdventureAradStoreFailed", ex13.Message);
					}
				}
				if (opcode == 1805)
				{
					if ((object)account == null || store == null || assetsStore == null || items == null || mercenary == null || mercenary.DailyTokenItem == 0 || mercenary.DailyTokenCount <= 0)
					{
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
						return new RouteResult("LocalAdventureAradDailyClaim");
					}
					byte[] nick = new byte[5] { 1, 0, 0, 0, 0 };
					try
					{
						LocalAradState localAradState3 = await store.ReadAradAsync(account.Account, token);
						string today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
						if (string.Equals(localAradState3.DailyClaim, today, StringComparison.Ordinal))
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, nick), token);
							// 已领取也要推钱包，否则界面余额停在旧值（显示 0）
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence,
								LocalAradPackets.WalletPacket(localAradState3, Math.Max(0u, mercenary?.DailyTokenItem ?? 10316360))), token);
							await context.RecordResultAsync("LocalAdventureAradDailyClaim", "already-claimed");
							return new RouteResult("LocalAdventureAradDailyClaim");
						}
						LocalItemTemplate dailyTemplate = items.Get(mercenary.DailyTokenItem);
						if ((object)dailyTemplate == null)
						{
							try
							{
								items.PrepareGm(mercenary.DailyTokenItem);
								dailyTemplate = items.GetGm(mercenary.DailyTokenItem);
							}
							catch (InvalidDataException)
							{
								dailyTemplate = null;
							}
						}
						if ((object)dailyTemplate == null)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradDailyClaim");
						}
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
						{
							DailyClaim = today,
							Items = (localAradState6.Items ?? ImmutableDictionary<uint, int>.Empty).SetItem(mercenary.DailyTokenItem, Math.Max(0, (localAradState6.Items ?? ImmutableDictionary<uint, int>.Empty).GetValueOrDefault(mercenary.DailyTokenItem)) + mercenary.DailyTokenCount)
						}, token);
						// 旧版（old2026:801-816）：领取时**同时**发 1 份实物到背包；失败要把 DailyClaim 回滚。
						LocalAssetsSnapshot dailyBefore = null;
						try
						{
							LocalAssetGrant dailyGrant = LocalGiftBoxRules.Grant(dailyTemplate, (uint)mercenary.DailyTokenCount, DateTimeOffset.UtcNow);
							dailyBefore = await assetsStore.ReadAssetsAsync(account, token);
							LocalAssetsSnapshot dailyNext = LocalAssetMutations.PlanChange(account, dailyBefore, ImmutableArray<LocalAssetDebit>.Empty, ImmutableArray.Create(dailyGrant), new LocalWalletChange(0L, 0L, 0L));
							IPreparedLocalAssetsWrite dailyPrepared = await assetsStore.PrepareAdventurePurchaseAsync(account, dailyBefore, dailyNext, null, token);
							dailyPrepared.Commit();
							await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(dailyPrepared.ProposedAccount, dailyPrepared.ProposedAssets), token);
						}
						catch (Exception ex15) when (ex15.Message.Length > 0)
						{
							await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
							{
								DailyClaim = null
							}, token);
							await context.RecordResultAsync("LocalAdventureAradSeedLeaseDetail", $"before.Epoch={dailyBefore?.Epoch} before.Rev={dailyBefore?.Revision} acct.Epoch={account.Epoch} acct.Rev={account.Selected?.Revision}");
							throw;
						}
						// 领取后立刻推背包包 + 钱包包，否则界面上的硬币一直是 0。
						LocalAradState dailyState = await store.ReadAradAsync(account.Account, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence,
							LocalAssetsModule.BagPacket(await assetsStore.ReadAssetsAsync(account, token))), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence,
							LocalAradPackets.WalletPacket(dailyState, Math.Max(0u, mercenary?.DailyTokenItem ?? 10316360))), token);
						// 领取成功要把 1883 的「今日已领取」位刷成 1，否则客户端按钮一直亮着。
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1883, packet.Sequence,
							LocalAradPackets.RecruitmentAccount(dailyState)), token);
						BitConverter.TryWriteBytes(nick.AsSpan(1), (uint)mercenary.DailyTokenCount);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, nick), token);
						await context.RecordResultAsync("LocalAdventureAradDailyClaim", JsonSerializer.Serialize(new
						{
							Item = mercenary.DailyTokenItem,
							Count = mercenary.DailyTokenCount,
							Day = today
						}));
						return new RouteResult("LocalAdventureAradDailyClaim");
					}
					catch (Exception ex16) when ((ex16 is InvalidDataException || ex16 is LocalEntryPersistenceException) ? true : false)
					{
						await context.RecordResultAsync("LocalAdventureAradDailyClaimFailed", ex16.Message);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 22, 0 }), token);
						return new RouteResult("LocalAdventureAradDailyClaim");
					}
				}
				if (opcode == 1801 && (object)account != null && store != null)
				{
					try
					{
						if (request.Length < 4)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradRecruitRejected");
						}
						uint preset = BitConverter.ToUInt32(request, 0);
						if (preset > 2)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradRecruitRejected");
						}
						LocalAradState recruitState = await store.ReadAradAsync(account.Account, token);
						LocalAradState previous = recruitState;
						bool freeFirst = preset == 1 && !recruitState.FirstGemBoxUsed;
						string text;
						if (preset != 0)
						{
							text = ((preset == 1 && !freeFirst) ? "ruby_10" : null);
						}
						else
						{
							text = "ruby_1";
						}
						int rubyCost = 0;
						ImmutableArray<uint> rubyItems = default;
						if (text != null)
						{
							rubyCost = ((mercenary != null && mercenary.Picks.TryGetValue(text, out LocalAradPick value3)) ? value3.Cost : 0);
							if (mercenary != null && mercenary.PickItems.TryGetValue(text, out var value4))
							{
								rubyItems = value4;
							}
							if (rubyCost <= 0 || rubyItems.IsDefaultOrEmpty)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 15, 1 }), token);
								return new RouteResult("LocalAdventureAradRecruitRejected");
							}
							if (rubyCost > 0 && (uint)rubyItems.Sum((uint id) => Math.Max(0, (recruitState.Items ?? ImmutableDictionary<uint, int>.Empty).GetValueOrDefault(id))) < rubyCost)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 15, 1 }), token);
								return new RouteResult("LocalAdventureAradRecruitRejected");
							}
						}
						int requestOpcode = ((preset == 0) ? 1 : 11);
						long goldCost = ((preset == 2) ? 100000 : 0);
						if (preset == 2 && mercenary != null && recruitState.GoldPickCount >= (uint)Math.Max(1, mercenary.WeeklyGoldPicks))
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradRecruitRejected");
						}
						ImmutableArray<LocalAradMercenary> immutableArray3 = (recruitState.Mercenaries.IsDefault ? ImmutableArray<LocalAradMercenary>.Empty : recruitState.Mercenaries);
						ImmutableArray<int> immutableArray4 = mercenary?.DuplicateCapsules ?? ImmutableArray.Create(0, 0, 0, 0);
						List<LocalAradMercenary> list4 = new List<LocalAradMercenary>(requestOpcode);
						uint num19 = 0u;
						List<byte> recruitReply = new List<byte>(5 + requestOpcode * 17) { 1 };
						recruitReply.AddRange(BitConverter.GetBytes((uint)requestOpcode));
						uint num20 = ((!immutableArray3.IsDefaultOrEmpty) ? immutableArray3.Max((LocalAradMercenary localAradMercenary2) => localAradMercenary2.Id) : 0u);
						for (int num21 = 0; num21 < requestOpcode; num21++)
						{
							(byte, byte)[] array15 = collection?.Slots.Values.SelectMany((ImmutableArray<(byte Job, byte Branch)> immutableArray7) => immutableArray7).ToArray();
							uint job3;
							byte grow;
							if (array15 != null && array15.Length > 0)
							{
								(byte, byte) tuple = array15[Random.Shared.Next(array15.Length)];
								job3 = tuple.Item1;
								grow = tuple.Item2;
							}
							else
							{
								job3 = (uint)Random.Shared.Next(0, 16);
								grow = (byte)Random.Shared.Next(1, 5);
							}
							byte b2 = 1;
							byte grade = mercenary?.RollGrade(Random.Shared) ?? ((byte)Random.Shared.Next(0, 3));
							recruitReply.AddRange(BitConverter.GetBytes((uint)((int)num20 + num21 + 1)));
							recruitReply.AddRange(BitConverter.GetBytes((uint)grade));
							recruitReply.AddRange(BitConverter.GetBytes(job3));
							recruitReply.AddRange(BitConverter.GetBytes((uint)grow));
							recruitReply.Add(0);
							if (immutableArray3.Any((LocalAradMercenary localAradMercenary2) => localAradMercenary2.Grade == grade && localAradMercenary2.Job == job3 && localAradMercenary2.Grow == grow) || list4.Any((LocalAradMercenary localAradMercenary2) => localAradMercenary2.Grade == grade && localAradMercenary2.Job == job3 && localAradMercenary2.Grow == grow))
							{
								int index = Math.Clamp(grade, 0, Math.Max(0, immutableArray4.Length - 1));
								if (immutableArray4.Length > 0 && immutableArray4[index] > 0)
								{
									num19 += (uint)immutableArray4[index];
								}
								recruitReply[recruitReply.Count - 1] = 1;
							}
							else
							{
								ImmutableArray<int> immutableArray5 = mercenary?.Antievil ?? ImmutableArray.Create(0, 0, 0, 0);
								int num22 = ((immutableArray5.Length > 0) ? immutableArray5[Math.Clamp(grade, 0, immutableArray5.Length - 1)] : 0);
								int num23 = (mercenary?.LevelAntievil ?? 0) * Math.Max(0, b2 - 1);
								uint power = (uint)Math.Max(1, num22 + num23);
								list4.Add(new LocalAradMercenary((uint)((int)num20 + num21 + 1), grade, (byte)job3, grow, b2, power, "佣兵" + (uint)((int)num20 + num21 + 1)));
							}
						}
						recruitState = recruitState with
						{
							Mercenaries = immutableArray3.AddRange(list4),
							GrowthCapsules = recruitState.GrowthCapsules + num19,
							FirstGemBoxUsed = (recruitState.FirstGemBoxUsed | freeFirst),
							GoldPickCount = ((preset == 2) ? (recruitState.GoldPickCount + 1) : recruitState.GoldPickCount)
						};
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) =>
						{
							ImmutableDictionary<uint, int> immutableDictionary4 = localAradState6.Items ?? ImmutableDictionary<uint, int>.Empty;
							return (rubyCost > 0 && rubyItems.Length > 0 && !LocalAradPackets.WalletTake(ref immutableDictionary4, rubyItems, (uint)rubyCost)) ? localAradState6 : localAradState6 with
							{
								Mercenaries = recruitState.Mercenaries,
								GrowthCapsules = recruitState.GrowthCapsules,
								FirstGemBoxUsed = recruitState.FirstGemBoxUsed,
								GoldPickCount = recruitState.GoldPickCount,
								Items = immutableDictionary4
							};
						}, token);
						if (goldCost > 0)
						{
							if (assetsStore == null)
							{
								await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
								{
									Mercenaries = previous.Mercenaries,
									GrowthCapsules = previous.GrowthCapsules,
									FirstGemBoxUsed = previous.FirstGemBoxUsed,
									GoldPickCount = previous.GoldPickCount
								}, token);
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradRecruitRejected");
							}
							try
							{
								LocalAssetsSnapshot before2 = await assetsStore.ReadAssetsAsync(account, token);
								LocalAssetsSnapshot next4 = LocalAssetMutations.PlanChange(account, before2, ImmutableArray<LocalAssetDebit>.Empty, ImmutableArray<LocalAssetGrant>.Empty, new LocalWalletChange(-goldCost, 0L, 0L));
								IPreparedLocalAssetsWrite preparedLocalAssetsWrite2 = await assetsStore.PrepareAdventurePurchaseAsync(account, before2, next4, null, token);
								preparedLocalAssetsWrite2.Commit();
								await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(preparedLocalAssetsWrite2.ProposedAccount, preparedLocalAssetsWrite2.ProposedAssets), token);
							}
							catch (Exception ex17) when ((ex17 is InvalidDataException || ex17 is LocalEntryPersistenceException) ? true : false)
							{
								await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
								{
									Mercenaries = previous.Mercenaries,
									GrowthCapsules = previous.GrowthCapsules,
									FirstGemBoxUsed = previous.FirstGemBoxUsed,
									GoldPickCount = previous.GoldPickCount
								}, token);
								await context.RecordResultAsync("LocalAdventureAradRecruitCostFailed", ex17.Message);
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 15, 1 }), token);
								return new RouteResult("LocalAdventureAradRecruitRejected");
							}
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, recruitReply.ToArray()), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1880, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.CharacterUnits(account, recruitState, adventure))), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1882, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(recruitState, mercenary)))), token);
						if (assetsStore != null)
						{
							Func<byte[], CancellationToken, ValueTask> sendAsync = context.SendAsync;
							ushort slot = packet.Sequence;
							await sendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, slot, LocalAssetsModule.BagPacket(await assetsStore.ReadAssetsAsync(account, token))), token);
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1883, packet.Sequence, LocalAradPackets.RecruitmentAccount(recruitState)), token);
						await context.RecordResultAsync("LocalAdventureAradRecruit", JsonSerializer.Serialize(new
						{
							Kind = preset,
							Count = requestOpcode,
							FreeFirst = freeFirst,
							GoldCost = goldCost,
							GoldPicks = recruitState.GoldPickCount,
							Capsules = recruitState.GrowthCapsules
						}));
						return new RouteResult("LocalAdventureAradRecruit");
					}
					catch (LocalEntryPersistenceException ex18)
					{
						await context.RecordResultAsync("LocalAdventureAradRecruitFailed", ex18.Message);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 22, 0 }), token);
						return new RouteResult("LocalAdventureAradRecruitRejected");
					}
				}
				num = opcode;
				flag = (uint)(num - 1833) <= 2u;
				if (flag && (object)account != null && store != null)
				{
					try
					{
						if (request.Length < 8)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradConquestRejected");
						}
						uint zone = BitConverter.ToUInt32(request, 0);
						uint dungeon = BitConverter.ToUInt32(request, 4);
						LocalAradState conquestState = await store.ReadAradAsync(account.Account, token);
						ImmutableDictionary<uint, string> runs = conquestState.ConquestRuns ?? ImmutableDictionary<uint, string>.Empty;
						// 讨伐休息阶梯（秒），PVF [conquest rest]；catalog 缺失或异常时用默认 5 档。
						ImmutableArray<int> restWait = ((object)conquest == null) ? ImmutableArray<int>.Empty : conquest.ConquestWait;
						if (restWait.IsDefaultOrEmpty || restWait.Length < 5)
						{
							restWait = DefaultConquestWait;
						}
						// 周次数：weekOrdinal 是「惰性周重置」的哨兵（存在 ConquestClaims 的 0 号键）。
						int weekOrdinal = LocalAradPackets.WeekOrdinal();
						// 地牢 → 分组（limit 行）id；PVF 没解析出分组时返回 0，等于不做次数限制/不计数。
						int LimitKeyFor(uint dungeonId)
						{
							if ((object)conquest == null)
							{
								return 0;
							}
							if (!conquest.ConquestGroups.TryGetValue((int)dungeonId, out var group) || group <= 0)
							{
								return 0;
							}
							// 本 PVF 没有 [conquest limit]，EntranceLimits 会回退成 dungeon_enterance.etc（key 是地牢 id），
							// 那种表的 key 数量和语义都与"分组 id"不同：只认恰好 4 条且能对上分组的表，否则不计数、不拦截。
							if (conquest.EntranceLimits.Count != 4 || !conquest.EntranceLimits.ContainsKey(group) || !conquest.ConquestGroups.Values.Contains(group))
							{
								return 0;
							}
							return group;
						}
						if (opcode == 1835)
						{
							if (!runs.TryGetValue(dungeon, out string runText))
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							string[] array16 = (runText ?? string.Empty).Split(',');
							if (array16.Length < 3 || !long.TryParse(array16[2], out var result) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() < result)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							if (!int.TryParse(array16[0], out var storedZone) || storedZone != (int)zone)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 3, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestZoneMismatch");
							}
							LocalAradConquestStage localAradConquestStage = (conquest?.Zones.FirstOrDefault((LocalAradConquestZone localAradConquestZone2) => localAradConquestZone2.Id == (int)zone))?.Stages.FirstOrDefault((LocalAradConquestStage localAradConquestStage3) => localAradConquestStage3.DungeonId == (int)dungeon);
							if ((object)localAradConquestStage == null || assetsStore == null || items == null)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							IReadOnlyList<LocalConquestReward> readOnlyList = LocalAradConquestRewards.Calculate(localAradConquestStage.Fields.ToArray(), 0);
							List<LocalAssetGrant> grants = new List<LocalAssetGrant>(readOnlyList.Count);
							foreach (LocalConquestReward item5 in readOnlyList)
							{
								if (item5.ItemId != 0 && item5.ItemId <= uint.MaxValue && item5.Count != 0)
								{
									LocalItemTemplate localItemTemplate = items.Get(item5.ItemId);
									if ((object)localItemTemplate == null)
									{
										try
										{
											items.PrepareGm(item5.ItemId);
											localItemTemplate = items.GetGm(item5.ItemId);
										}
										catch (InvalidDataException)
										{
											localItemTemplate = null;
										}
									}
									if ((object)localItemTemplate != null)
									{
										grants.Add(LocalGiftBoxRules.Grant(localItemTemplate, item5.Count, DateTimeOffset.UtcNow));
									}
								}
							}
							bool freeFirst = false;
							LocalAradState? claimedState = null;
							try
							{
								ImmutableDictionary<uint, string> claimedRuns = runs.Remove(dungeon);
								int claimedLimitKey = LimitKeyFor(dungeon);
								claimedState = await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) =>
								{
									// 参考实现在领奖时把该分组本周次数 +1（Client100CharacterService.cs:19300）。
									ImmutableDictionary<uint, int> claimedClaims = LocalAradPackets.NormalizeConquestClaims(localAradState6.ConquestClaims, weekOrdinal);
									if (claimedLimitKey != 0)
									{
										claimedClaims = claimedClaims.SetItem((uint)claimedLimitKey, claimedClaims.GetValueOrDefault((uint)claimedLimitKey) + 1);
									}
									// 冷却只在 1834（取消）写；1835（领奖）与参考一致，不写休息。
									return localAradState6 with
									{
										ConquestRuns = claimedRuns,
										ConquestClaims = claimedClaims
									};
								}, token);
								runs = claimedRuns;
								if (grants.Count > 0)
								{
									LocalAssetsSnapshot before3 = await assetsStore.ReadAssetsAsync(account, token);
									LocalAssetsSnapshot next5 = LocalAssetMutations.PlanChange(account, before3, ImmutableArray<LocalAssetDebit>.Empty, grants.ToImmutableArray(), new LocalWalletChange(0L, 0L, 0L));
									IPreparedLocalAssetsWrite preparedLocalAssetsWrite3 = await assetsStore.PrepareAdventurePurchaseAsync(account, before3, next5, null, token);
									preparedLocalAssetsWrite3.Commit();
									await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(preparedLocalAssetsWrite3.ProposedAccount, preparedLocalAssetsWrite3.ProposedAssets), token);
								}
								freeFirst = true;
							}
							catch (Exception ex20) when (!(ex20 is OperationCanceledException))
							{
								try
								{
									await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
									{
										ConquestRuns = runs.SetItem(dungeon, runText ?? string.Empty),
										ConquestClaims = conquestState.ConquestClaims
									}, token);
								}
								catch (LocalEntryPersistenceException)
								{
								}
								throw;
							}
							catch (Exception ex22) when ((ex22 is InvalidDataException || ex22 is LocalEntryPersistenceException) ? true : false)
							{
								await context.RecordResultAsync("LocalAdventureAradConquestClaimFailed", ex22.Message);
							}
							if (!freeFirst)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 22, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1969, packet.Sequence, LocalAradPackets.ConquestZones(conquest, runs, (claimedState ?? conquestState)?.DungeonClears)), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1970, packet.Sequence, LocalAradPackets.ConquestLimits(conquest, claimedState ?? conquestState)), token);
							// 本轮结束时该批成员的 ReadyAt 变了，补推单位行，否则客户端的冷却显示要等下次开面板才更新。
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1880, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.CharacterUnits(account, claimedState ?? conquestState, adventure))), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1882, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(claimedState ?? conquestState, mercenary)))), token);
							if (assetsStore != null)
							{
								Func<byte[], CancellationToken, ValueTask> sendAsync = context.SendAsync;
								ushort slot = packet.Sequence;
								await sendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, slot, LocalAssetsModule.BagPacket(await assetsStore.ReadAssetsAsync(account, token))), token);
							}
							await context.RecordResultAsync("LocalAdventureAradConquestClaim", JsonSerializer.Serialize(new
							{
								Zone = zone,
								Dungeon = dungeon,
								Items = grants.Count
							}));
							return new RouteResult("LocalAdventureAradConquestClaim");
						}
						if (opcode == 1834)
						{
							if (!runs.TryGetValue(dungeon, out string value5))
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 3, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							string[] array17 = (value5 ?? string.Empty).Split(',');
							if (array17.Length >= 3 && long.TryParse(array17[2], out var result2) && DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= result2)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
							if (array17.Length >= 3 && (!int.TryParse(array17[0], out var storedCancelZone) || storedCancelZone != (int)zone))
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 3, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestZoneMismatch");
							}
							// 取消也计入休息：基准是「取消时刻」，与参考实现一致。
							long cancelledAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
							string[] cancelledMembers = LocalAradPackets.ParseConquestMembers(value5);
							runs = runs.Remove(dungeon);
							LocalAradState cancelledState = await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
							{
								ConquestRuns = runs,
								ConquestRest = LocalAradPackets.AddConquestRest(localAradState6.ConquestRest, cancelledMembers, cancelledAt, restWait)
							}, token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1969, packet.Sequence, LocalAradPackets.ConquestZones(conquest, runs, cancelledState.DungeonClears)), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1970, packet.Sequence, LocalAradPackets.ConquestLimits(conquest, cancelledState)), token);
							// 取消后这批成员进入冷却，需要立刻把单位行的 ReadyAt 推下去。
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1880, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.CharacterUnits(account, cancelledState, adventure))), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1882, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(cancelledState, mercenary)))), token);
							await context.RecordResultAsync("LocalAdventureAradConquestCancel", JsonSerializer.Serialize(new
							{
								Zone = zone,
								Dungeon = dungeon
							}));
							return new RouteResult("LocalAdventureAradConquestCancel");
						}
						LocalAradConquestZone localAradConquestZone = conquest?.Zones.FirstOrDefault((LocalAradConquestZone localAradConquestZone2) => localAradConquestZone2.Id == (int)zone);
						LocalAradConquestStage localAradConquestStage2 = localAradConquestZone?.Stages.FirstOrDefault((LocalAradConquestStage localAradConquestStage3) => localAradConquestStage3.DungeonId == (int)dungeon);
						if ((object)localAradConquestZone == null || (object)localAradConquestStage2 == null || runs.ContainsKey(dungeon))
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradConquestRejected");
						}
						foreach (KeyValuePair<uint, string> item6 in runs)
						{
							string[] array18 = (item6.Value ?? string.Empty).Split(',');
							if (array18.Length != 0 && int.TryParse(array18[0], out var result3) && result3 != 0 && result3 != (int)zone)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
								return new RouteResult("LocalAdventureAradConquestRejected");
							}
						}
						if (localAradConquestZone.MaxPlayDungeon > 0 && runs.Count >= localAradConquestZone.MaxPlayDungeon)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
							return new RouteResult("LocalAdventureAradConquestRejected");
						}
						// 周次数上限：已领 + 该分组进行中轮次 >= limit → 246
						// （参考 Client100CharacterService.cs:19176 `claims + busy >= ConquestLimits[group]`）。
						int dispatchLimitKey = LimitKeyFor(dungeon);
						if (dispatchLimitKey != 0 && conquest.EntranceLimits.TryGetValue(dispatchLimitKey, out var dispatchLimit) && dispatchLimit > 0)
						{
							int dispatchClaims = LocalAradPackets.ConquestClaimCount(conquestState.ConquestClaims, dispatchLimitKey, weekOrdinal);
							int dispatchBusy = 0;
							foreach (KeyValuePair<uint, string> busyRun in runs)
							{
								if (LimitKeyFor(busyRun.Key) == dispatchLimitKey)
								{
									dispatchBusy++;
								}
							}
							if (dispatchClaims + dispatchBusy >= dispatchLimit)
							{
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3]
								{
									0,
									246 % 256,
									246 / 256
								}), token);
								await context.RecordResultAsync("LocalAdventureAradConquestLimitReached", JsonSerializer.Serialize(new
								{
									Zone = zone,
									Dungeon = dungeon,
									Group = dispatchLimitKey,
									Claimed = dispatchClaims,
									Running = dispatchBusy,
									Limit = dispatchLimit
								}));
								return new RouteResult("LocalAdventureAradConquestLimitReached");
							}
						}
						// 派遣请求 body（104B）= zone u32 @0 / dungeon u32 @4 / 8 个成员槽 @8，每槽
						// (mercenary u32, server u32, character u32)。只记录本账号真实拥有的成员，
						// 写进讨伐记录第 4 段起（"zone,start,ready,c5,m7,..."），供领奖/取消时算休息。
						List<string> dispatchedMembers = new List<string>(8);
						int memberLimit = request.Length - 8;
						for (int slotOffset = 0; slotOffset + 12 <= memberLimit && dispatchedMembers.Count < 8; slotOffset += 12)
						{
							int slotBase = 8 + slotOffset;
							uint slotMercenary = BitConverter.ToUInt32(request, slotBase);
							uint slotCharacter = BitConverter.ToUInt32(request, slotBase + 8);
							if ((slotMercenary == 0) == (slotCharacter == 0))
							{
								continue;
							}
							if (slotMercenary != 0)
							{
								if (conquestState.Mercenaries.Any((LocalAradMercenary candidate) => candidate.Id == slotMercenary))
								{
									dispatchedMembers.Add(LocalAradPackets.ConquestRestKey(0u, slotMercenary));
								}
								continue;
							}
							if (account.Characters.Any((LocalCharacter candidate) => candidate.Id == slotCharacter))
							{
								dispatchedMembers.Add(LocalAradPackets.ConquestRestKey(slotCharacter, 0u));
							}
						}
						if (dispatchedMembers.Count > 1)
						{
							dispatchedMembers = dispatchedMembers.Distinct().ToList();
						}
						if (dispatchedMembers.Count == 0)
						{
							// 旧版对 8 字节 body 是无条件成功的（不解析成员）。这里只记日志、不拒绝——
							// 否则只要客户端成员槽布局不是 8 + 12*i，所有派遣都会被 19 掉，整条讨伐链断掉。
							await context.RecordResultAsync("LocalAdventureAradConquestNoMembers", JsonSerializer.Serialize(new
							{
								Zone = zone,
								Dungeon = dungeon,
								Length = request.Length
							}));
						}
						// 同一成员不能同时出现在两场讨伐里（参考码 276）。
						for (int busyIndex = 0; busyIndex < dispatchedMembers.Count; busyIndex++)
						{
							string dispatchMember = dispatchedMembers[busyIndex];
							foreach (KeyValuePair<uint, string> otherRun in runs)
							{
								if (Array.IndexOf(LocalAradPackets.ParseConquestMembers(otherRun.Value), dispatchMember) < 0)
								{
									continue;
								}
								await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3]
								{
									0,
									276 % 256,
									276 / 256
								}), token);
								await context.RecordResultAsync("LocalAdventureAradConquestMemberBusy", JsonSerializer.Serialize(new
								{
									Zone = zone,
									Dungeon = dungeon,
									Member = dispatchMember,
									BusyDungeon = otherRun.Key
								}));
								return new RouteResult("LocalAdventureAradConquestMemberBusy");
							}
						}
						long dispatchAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
						// 任一参战成员仍在休息 → 拒绝（参考错误码 296）。
						for (int restIndex = 0; restIndex < dispatchedMembers.Count; restIndex++)
						{
							if (LocalAradPackets.ConquestRestUntil(conquestState, dispatchedMembers[restIndex], dispatchAt) == 0)
							{
								continue;
							}
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3]
							{
								0,
								296 % 256,
								296 / 256
							}), token);
							await context.RecordResultAsync("LocalAdventureAradConquestResting", JsonSerializer.Serialize(new
							{
								Zone = zone,
								Dungeon = dungeon,
								Member = dispatchedMembers[restIndex]
							}));
							return new RouteResult("LocalAdventureAradConquestResting");
						}
						long num24 = dispatchAt;
						long goldCost = num24 + Math.Max(60, localAradConquestStage2.DurationSeconds);
						runs = runs.SetItem(dungeon, LocalAradPackets.ConquestRun(zone, num24, goldCost, dispatchedMembers));
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
						{
							ConquestRuns = runs
						}, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1969, packet.Sequence, LocalAradPackets.ConquestZones(conquest, runs, conquestState.DungeonClears)), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1970, packet.Sequence, LocalAradPackets.ConquestLimits(conquest, conquestState)), token);
						await context.RecordResultAsync("LocalAdventureAradConquestDispatch", JsonSerializer.Serialize(new
						{
							Zone = zone,
							Dungeon = dungeon,
							ReadyAt = goldCost,
							Members = dispatchedMembers.Count
						}));
						return new RouteResult("LocalAdventureAradConquestDispatch");
					}
					catch (LocalEntryPersistenceException ex23)
					{
						await context.RecordResultAsync("LocalAdventureAradConquestFailed", ex23.Message);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 22, 0 }), token);
						return new RouteResult("LocalAdventureAradConquestRejected");
					}
				}
				if (opcode == 1802 && (object)account != null && store != null && mercenary != null)
				{
					// 1802 = 成长胶囊使用：server u8 @0 / character u32 @1 / mercenary u32 @5 / count u32 @9。
					// 诊断（B3）：旧版把 1802 当"纯刷新"、把 1836 当"用胶囊"，与我们相反；先记录客户端实际发的包再决定。
					await context.RecordResultAsync("AradCapsuleUse1802", JsonSerializer.Serialize(new
					{
						Char = ((request.Length >= 5) ? ((int)BitConverter.ToUInt32(request, 1)) : (-1)),
						Merc = ((request.Length >= 9) ? ((int)BitConverter.ToUInt32(request, 5)) : (-1)),
						Count = ((request.Length >= 13) ? ((int)BitConverter.ToUInt32(request, 9)) : (-1)),
						BodyLen = request.Length,
						Hex = Convert.ToHexString(request.AsSpan(0, Math.Min(32, request.Length)))
					}));
					try
					{
						if (request.Length < 9)
						{
							return await RejectCapsuleAsync(13);
						}
						uint capsuleCharacter = BitConverter.ToUInt32(request, 1);
						uint capsuleMercenary = BitConverter.ToUInt32(request, 5);
						uint capsuleCount = ((request.Length < 13) ? 1u : BitConverter.ToUInt32(request, 9));
						if (capsuleCount == 0)
						{
							capsuleCount = 1;
						}
						if ((capsuleCharacter == 0) == (capsuleMercenary == 0))
						{
							return await RejectCapsuleAsync(13);
						}
						LocalAradState capsuleState = await store.ReadAradAsync(account.Account, token);
						if (capsuleCount > capsuleState.GrowthCapsules)
						{
							return await RejectCapsuleAsync(271);
						}
						if (capsuleMercenary != 0)
						{
							ImmutableArray<LocalAradMercenary> capsuleMercs = (capsuleState.Mercenaries.IsDefault ? ImmutableArray<LocalAradMercenary>.Empty : capsuleState.Mercenaries);
							LocalAradMercenary capsuleMerc = capsuleMercs.FirstOrDefault((LocalAradMercenary candidate) => candidate.Id == capsuleMercenary);
							if ((object)capsuleMerc == null)
							{
								return await RejectCapsuleAsync(13);
							}
							int[] capsuleThresholds = LocalAradPackets.ExperienceThresholds[Math.Clamp(capsuleMerc.Grade, 0, LocalAradPackets.ExperienceThresholds.Length - 1)];
							uint capsuleCeiling = (uint)capsuleThresholds[^1];
							uint capsuleExperience = (uint)Math.Max(0, capsuleMerc.Experience);
							// 老存档（加经验字段之前）Experience 恒为 0：按当前等级反推经验基线，
							// 否则 40 级佣兵用 1 颗胶囊会被算成 4 级。
							if (capsuleExperience == 0 && capsuleMerc.Level > 1)
							{
								int baselineIndex = Math.Min(capsuleMerc.Level - 2, capsuleThresholds.Length - 1);
								if (baselineIndex >= 0)
								{
									capsuleExperience = (uint)capsuleThresholds[baselineIndex];
								}
							}
							if (capsuleExperience >= capsuleCeiling)
							{
								return await RejectCapsuleAsync(277);
							}
							uint capsuleBudget = (capsuleCeiling - capsuleExperience + CapsuleExperience - 1) / CapsuleExperience;
							if (capsuleCount > capsuleBudget)
							{
								return await RejectCapsuleAsync(277);
							}
							uint capsuleTargetExp = Math.Min(capsuleCeiling, capsuleExperience + capsuleCount * CapsuleExperience);
							byte capsuleLevel = (byte)Math.Min(50, LocalAradPackets.LevelFor(capsuleTargetExp, capsuleMerc.Grade));
							if (capsuleLevel < capsuleMerc.Level)
							{
								capsuleLevel = capsuleMerc.Level;   // 经验只增，等级不允许回退
							}
							// 用胶囊只加经验，不发等级奖励币：奖励统一由 1836「领取熟练度等级奖励」发放，
							// 否则同一档会在用胶囊时和领取时各发一次（参考实现只在 1836 发）。
							int capsuleCoins = 0;
							ImmutableArray<LocalAradMercenary> capsuleAfterMercs = capsuleMercs.Replace(capsuleMerc, capsuleMerc with
							{
								Experience = (int)capsuleTargetExp,
								Level = capsuleLevel
							});
							await store.MutateAradAsync(account.Account, (LocalAradState capsuleMutation) =>
							{
								ImmutableDictionary<uint, int> capsuleItems = capsuleMutation.Items ?? ImmutableDictionary<uint, int>.Empty;
								if (capsuleCoins > 0)
								{
									capsuleItems = capsuleItems.SetItem(mercenary.DailyTokenItem, Math.Max(0, capsuleItems.GetValueOrDefault(mercenary.DailyTokenItem)) + capsuleCoins);
								}
								return capsuleMutation with
								{
									Mercenaries = capsuleAfterMercs,
									GrowthCapsules = (capsuleMutation.GrowthCapsules >= capsuleCount) ? (capsuleMutation.GrowthCapsules - capsuleCount) : 0u,
									Items = capsuleItems
								};
							}, token);
							await context.RecordResultAsync("LocalAdventureAradCapsuleUsed", JsonSerializer.Serialize(new
							{
								Mercenary = capsuleMercenary,
								Used = capsuleCount,
								Experience = capsuleTargetExp,
								Level = capsuleLevel,
								Coins = capsuleCoins
							}));
						}
						else
						{
							// 角色分支：胶囊经验写入 CharacterExperience（冒险团熟练度来源），等级由经验表反推。
							LocalCharacter capsuleTarget = account.Characters.FirstOrDefault((LocalCharacter candidate) => candidate.Id == capsuleCharacter);
							if ((object)capsuleTarget == null || capsuleTarget.Id == 0 || capsuleTarget.Job > 15 || string.IsNullOrEmpty(capsuleTarget.Name))
							{
								return await RejectCapsuleAsync(13);
							}
							ImmutableDictionary<uint, ulong> capsuleExperienceTable = capsuleState.CharacterExperience ?? ImmutableDictionary<uint, ulong>.Empty;
							ulong capsuleCurrentExp = capsuleExperienceTable.GetValueOrDefault(capsuleTarget.Id);
							int capsuleMaximumLevel = Math.Max(1, (int)adventure.MaximumLevel);
							ulong capsuleCap = adventure.ThresholdAfter((byte)Math.Max(0, capsuleMaximumLevel - 1));
							if (capsuleCap == 0UL)
							{
								capsuleCap = ulong.MaxValue;
							}
							if (capsuleCurrentExp >= capsuleCap)
							{
								return await RejectCapsuleAsync(277);
							}
							// 按「实际吃得下的量」扣胶囊，避免接近上限时整批被吞（对齐佣兵分支的预算判断）。
							ulong capsuleBudget = ((capsuleCap > capsuleCurrentExp) ? (capsuleCap - capsuleCurrentExp) : 0UL);
							ulong capsuleNeed = ((ulong)capsuleCount * (ulong)CapsuleExperience);
							ulong capsuleRawUse = ((capsuleBudget >= capsuleNeed) ? ((ulong)capsuleCount) : ((capsuleBudget + (ulong)CapsuleExperience - 1UL) / (ulong)CapsuleExperience));
							uint capsuleUsable = (uint)Math.Min((ulong)capsuleCount, capsuleRawUse);
							if (capsuleUsable == 0)
							{
								return await RejectCapsuleAsync(277);
							}
							ulong capsuleAfterExp = Math.Min(capsuleCap, capsuleCurrentExp + capsuleUsable * (ulong)CapsuleExperience);
							if (capsuleAfterExp <= capsuleCurrentExp)
							{
								return await RejectCapsuleAsync(277);
							}
							byte capsuleBeforeLevel = (byte)Math.Clamp(LocalAradPackets.AdventureLevelFor(adventure, capsuleCurrentExp), 1, 50);
							byte capsuleAfterLevel = (byte)Math.Clamp(LocalAradPackets.AdventureLevelFor(adventure, capsuleAfterExp), 1, 50);
							if (capsuleAfterLevel < capsuleBeforeLevel)
							{
								capsuleAfterLevel = capsuleBeforeLevel;   // 经验只增，等级不允许回退
							}
							ImmutableDictionary<uint, ulong> capsuleAfterTable = capsuleExperienceTable.SetItem(capsuleTarget.Id, capsuleAfterExp);
							await store.MutateAradAsync(account.Account, (LocalAradState capsuleMutation) => capsuleMutation with
							{
								CharacterExperience = capsuleAfterTable,
								GrowthCapsules = (capsuleMutation.GrowthCapsules >= capsuleUsable) ? (capsuleMutation.GrowthCapsules - capsuleUsable) : 0u
							}, token);
							await context.RecordResultAsync("LocalAdventureAradCapsuleUsed", JsonSerializer.Serialize(new
							{
								Character = capsuleTarget.Id,
								Used = capsuleUsable,
								Requested = capsuleCount,
								Experience = capsuleAfterExp,
								Level = capsuleAfterLevel
							}));
						}
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						LocalAradState capsuleAfterState = await store.ReadAradAsync(account.Account, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1880, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.CharacterUnits(account, capsuleAfterState, adventure))), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1882, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(capsuleAfterState, mercenary)))), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1883, packet.Sequence, LocalAradPackets.RecruitmentAccount(capsuleAfterState)), token);
						if (assetsStore != null)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, LocalAradPackets.WalletPacket(capsuleAfterState, Math.Max(0u, mercenary.DailyTokenItem))), token);
						}
						return new RouteResult("LocalAdventureAradCapsuleUsed");
					}
					catch (LocalEntryPersistenceException ex24)
					{
						await context.RecordResultAsync("LocalAdventureAradCapsuleFailed", ex24.Message);
						return await RejectCapsuleAsync(273);
					}
				}
				if (opcode == 1836 && (object)account != null && store != null && mercenary != null)
				{
					// 1836 = 领取熟练度等级奖励：server u8 @0 / character u32 @1 / mercenary u32 @5。
					// 诊断（B3）：与 1802 一起确认这两个 opcode 的真实语义（Granted 由后续流程决定，这里先记入口）。
					await context.RecordResultAsync("AradReward1836", JsonSerializer.Serialize(new
					{
						Phase = "entry",
						Granted = -1,   // 入口还不知道发多少，发奖成功后再记一条 Phase=granted
						Char = ((request.Length >= 5) ? ((int)BitConverter.ToUInt32(request, 1)) : (-1)),
						Merc = ((request.Length >= 9) ? ((int)BitConverter.ToUInt32(request, 5)) : (-1)),
						Count = ((request.Length >= 13) ? ((int)BitConverter.ToUInt32(request, 9)) : (-1)),
						BodyLen = request.Length,
						Hex = Convert.ToHexString(request.AsSpan(0, Math.Min(32, request.Length)))
					}));
					async ValueTask<RouteResult> RejectRewardAsync(ushort code)
					{
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3]
						{
							0,
							(byte)(code & 0xFF),
							(byte)(code >> 8)
						}), token);
						return new RouteResult("LocalAdventureAradRewardRejected");
					}
					try
					{
						if (request.Length < 9)
						{
							return await RejectRewardAsync(13);
						}
						uint claimCharacter = BitConverter.ToUInt32(request, 1);
						uint claimMercenary = BitConverter.ToUInt32(request, 5);
						if ((claimCharacter == 0) == (claimMercenary == 0))
						{
							return await RejectRewardAsync(13);
						}
						LocalAradState claimState = await store.ReadAradAsync(account.Account, token);
						uint claimTokenItem = ((mercenary.DailyTokenItem == 0) ? 10316360u : mercenary.DailyTokenItem);
						uint claimKey;
						uint claimCurrent;
						uint claimLevel;
						int claimColumn = 5;
						if (claimMercenary != 0)
						{
							ImmutableArray<LocalAradMercenary> claimMercs = (claimState.Mercenaries.IsDefault ? ImmutableArray<LocalAradMercenary>.Empty : claimState.Mercenaries);
							LocalAradMercenary claimMerc = claimMercs.FirstOrDefault((LocalAradMercenary candidate) => candidate.Id == claimMercenary);
							if ((object)claimMerc == null)
							{
								return await RejectRewardAsync(13);
							}
							claimKey = claimMercenary;
							claimCurrent = (uint)Math.Max(0, (claimState.MercenaryRewardLevels ?? ImmutableDictionary<uint, int>.Empty).GetValueOrDefault(claimMercenary));
							claimLevel = claimMerc.Level;
							claimColumn = 1 + Math.Clamp((int)claimMerc.Grade, 0, 3);
						}
						else
						{
							LocalCharacter claimTarget = account.Characters.FirstOrDefault((LocalCharacter candidate) => candidate.Id == claimCharacter);
							if ((object)claimTarget == null || claimTarget.Id == 0 || claimTarget.Job > 15 || string.IsNullOrEmpty(claimTarget.Name))
							{
								return await RejectRewardAsync(13);
							}
							claimKey = claimTarget.Id;
							claimCurrent = (uint)Math.Max(0, (claimState.CharacterRewardLevels ?? ImmutableDictionary<uint, int>.Empty).GetValueOrDefault(claimTarget.Id));
							claimLevel = (uint)LocalAradPackets.AdventureLevelFor(adventure, (claimState.CharacterExperience ?? ImmutableDictionary<uint, ulong>.Empty).GetValueOrDefault(claimTarget.Id));
						}
						// 档位表为扁平 6 元组：[阈值, 档0, 档1, 档2, 档3, 角色档]。
						// 佣兵列 = 1 + grade，角色列 = 5；只领取 阈值 > 已领档位 且 单位等级 >= 阈值 的档。
						long claimGain = 0L;
						uint claimReached = claimCurrent;
						ImmutableArray<int> claimRewards = mercenary.LevelRewards;
						// 诊断：确认 [level reward] 第 0 列到底是「等级阈值」还是「累计经验」。只记日志，不改逻辑。
						await context.RecordResultAsync("LocalAdventureAradRewardTable", JsonSerializer.Serialize(new
						{
							First6 = claimRewards.IsDefaultOrEmpty ? Array.Empty<int>() : claimRewards.Take(6).ToArray(),
							Level = claimLevel,
							Current = claimCurrent
						}));
						if (!claimRewards.IsDefaultOrEmpty)
						{
							for (int claimIndex = 0; claimIndex + 5 < claimRewards.Length; claimIndex += 6)
							{
								int claimMark = claimRewards[claimIndex];
								if (claimMark <= 0 || (uint)claimMark <= claimCurrent || claimLevel < (uint)claimMark)
								{
									continue;
								}
								claimGain += Math.Max(0, claimRewards[claimIndex + claimColumn]);
								if ((uint)claimMark > claimReached)
								{
									claimReached = (uint)claimMark;
								}
							}
						}
						if (claimGain <= 0L || claimReached <= claimCurrent)
						{
							await context.RecordResultAsync("LocalAdventureAradRewardEmpty", JsonSerializer.Serialize(new
							{
								Character = claimCharacter,
								Mercenary = claimMercenary,
								Level = claimLevel,
								Claimed = claimCurrent
							}));
							return await RejectRewardAsync(273);
						}
						int claimAmount = (int)Math.Min(claimGain, int.MaxValue);
						// 诊断（B3）：1836 实际发放额，和入口那条配对看（Phase=entry / granted）。
						await context.RecordResultAsync("AradReward1836", JsonSerializer.Serialize(new
						{
							Phase = "granted",
							Granted = claimAmount,
							Char = claimCharacter,
							Merc = claimMercenary,
							Count = ((request.Length >= 13) ? ((int)BitConverter.ToUInt32(request, 9)) : (-1)),
							BodyLen = request.Length,
							Level = claimLevel,
							Claimed = claimCurrent
						}));
						await store.MutateAradAsync(account.Account, (LocalAradState claimMutation) =>
						{
							ImmutableDictionary<uint, int> claimItems = claimMutation.Items ?? ImmutableDictionary<uint, int>.Empty;
							claimItems = claimItems.SetItem(claimTokenItem, Math.Max(0, claimItems.GetValueOrDefault(claimTokenItem)) + claimAmount);
							if (claimMercenary != 0)
							{
								ImmutableDictionary<uint, int> claimMercLevels = claimMutation.MercenaryRewardLevels ?? ImmutableDictionary<uint, int>.Empty;
								return claimMutation with
								{
									Items = claimItems,
									MercenaryRewardLevels = claimMercLevels.SetItem(claimMercenary, (int)claimReached)
								};
							}
							ImmutableDictionary<uint, int> claimCharLevels = claimMutation.CharacterRewardLevels ?? ImmutableDictionary<uint, int>.Empty;
							return claimMutation with
							{
								Items = claimItems,
								CharacterRewardLevels = claimCharLevels.SetItem(claimKey, (int)claimReached)
							};
						}, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
						LocalAradState claimAfterState = await store.ReadAradAsync(account.Account, token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1880, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.CharacterUnits(account, claimAfterState, adventure))), token);
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1882, packet.Sequence, LocalAradPackets.Units(1, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(claimAfterState, mercenary)))), token);
						if (assetsStore != null)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, LocalAradPackets.WalletPacket(claimAfterState, claimTokenItem)), token);
						}
						await context.RecordResultAsync("LocalAdventureAradRewardClaimed", JsonSerializer.Serialize(new
						{
							Character = claimCharacter,
							Mercenary = claimMercenary,
							Level = claimLevel,
							Claimed = claimReached,
							Amount = claimAmount
						}));
						return new RouteResult("LocalAdventureAradRewardClaimed");
					}
					catch (LocalEntryPersistenceException ex25)
					{
						await context.RecordResultAsync("LocalAdventureAradRewardFailed", ex25.Message);
						return await RejectRewardAsync(273);
					}
				}
				num = opcode;
				if ((num == 1801 || (uint)(num - 1833) <= 3u) ? true : false)
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 19, 0 }), token);
					await context.RecordResultAsync("LocalAdventureAradUnavailable", "op=" + opcode + " body=" + Convert.ToHexString(request));
					return new RouteResult("LocalAdventureAradUnavailable");
				}
				LocalAccountSnapshot aradAccount = account;
				LocalAdventureGroupState afterCancel = state ?? (((object)aradAccount == null) ? null : LocalAdventureGroupState.Empty(aradAccount.Account));
				byte groupTag = ((opcode != 1800) ? ((byte)1) : ((byte)0));
				LocalAradState localAradState5 = (((object)account == null || store == null) ? LocalAradState.Empty : (await store.ReadAradAsync(account.Account, token)));
				LocalAradState aradPersist = localAradState5;
				if (opcode == 1800 && (object)account != null && store != null && !aradPersist.Mercenaries.IsDefaultOrEmpty && aradPersist.Mercenaries.Any((LocalAradMercenary localAradMercenary2) => localAradMercenary2.Id > 1000000))
				{
					try
					{
						ImmutableArray<LocalAradMercenary> renumbered = aradPersist.Mercenaries.Select((LocalAradMercenary localAradMercenary2, int num32) => localAradMercenary2 with
						{
							Id = (uint)(num32 + 1)
						}).ToImmutableArray();
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
						{
							Mercenaries = renumbered
						}, token);
						aradPersist = aradPersist with
						{
							Mercenaries = renumbered
						};
						await context.RecordResultAsync("LocalAdventureAradMercIdsRenumbered", renumbered.Length.ToString());
					}
					catch (LocalEntryPersistenceException ex25)
					{
						await context.RecordResultAsync("LocalAdventureAradMercRenumberFailed", ex25.Message);
					}
				}
				if (opcode == 1800 && (object)account != null && store != null && collection != null && !aradPersist.Mercenaries.IsDefaultOrEmpty)
				{
					(byte Job, byte Branch)[] legalKeys = collection.Slots.Values.SelectMany((ImmutableArray<(byte Job, byte Branch)> immutableArray7) => immutableArray7).ToArray();
					if (legalKeys.Length != 0)
					{
						ImmutableArray<LocalAradMercenary> normalized = aradPersist.Mercenaries.Select((LocalAradMercenary localAradMercenary2, int num32) =>
						{
							byte branch = (byte)(localAradMercenary2.Grow & 0xF);
							bool flag2 = ((branch < 1 || branch > 5) ? true : false);
							if (flag2 || !legalKeys.Any(((byte Job, byte Branch) key) => key.Job == localAradMercenary2.Job && key.Branch == branch))
							{
								(byte, byte) tuple2 = legalKeys[num32 % legalKeys.Length];
								LocalAradMercenary localAradMercenary3 = localAradMercenary2 with { Job = tuple2.Item1, Grow = tuple2.Item2 };
								return localAradMercenary3;
							}
							return localAradMercenary2 with
							{
								Grow = branch
							};
						}).ToImmutableArray();
						if (!normalized.SequenceEqual(aradPersist.Mercenaries))
						{
							try
							{
								await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
								{
									Mercenaries = normalized
								}, token);
								aradPersist = aradPersist with
								{
									Mercenaries = normalized
								};
								await context.RecordResultAsync("LocalAdventureAradMercsNormalized", normalized.Length.ToString());
							}
							catch (LocalEntryPersistenceException ex26)
							{
								await context.RecordResultAsync("LocalAdventureAradMercsNormalizeFailed", ex26.Message);
							}
						}
					}
				}
				if (opcode == 1800 && (object)account != null && store != null && mercenary != null && mercenary.PickItems.TryGetValue("ruby_10", out var topUpIds) && !topUpIds.IsDefaultOrEmpty && !aradPersist.RubyTopUpSeeded)
				{
					try
					{
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) =>
						{
							ImmutableDictionary<uint, int> wallet = localAradState6.Items ?? ImmutableDictionary<uint, int>.Empty;
							if (localAradState6.RubyTopUpSeeded)
							{
								return localAradState6;
							}
							wallet = wallet.SetItem(topUpIds[0], 3000);
							return localAradState6 with
							{
								Items = wallet,
								RubyTopUpSeeded = true
							};
						}, token);
						aradPersist = aradPersist with
						{
							RubyTopUpSeeded = true
						};
						await context.RecordResultAsync("LocalAdventureAradRubyTopUp", "wallet->3000 once");
					}
					catch (LocalEntryPersistenceException ex27)
					{
						await context.RecordResultAsync("LocalAdventureAradRubyTopUpFailed", ex27.Message);
					}
				}
				if (opcode == 1800 && (object)account != null && store != null && !aradPersist.CapsuleSeeded)
				{
					try
					{
						await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) =>
						{
							if (localAradState6.CapsuleSeeded)
							{
								return localAradState6;
							}
							return localAradState6 with
							{
								GrowthCapsules = Math.Max(localAradState6.GrowthCapsules, 50u),
								CapsuleSeeded = true
							};
						}, token);
						aradPersist = aradPersist with
						{
							CapsuleSeeded = true
						};
						if (aradPersist.GrowthCapsules < 50u)
						{
							aradPersist = aradPersist with
							{
								GrowthCapsules = 50u
							};
						}
						await context.RecordResultAsync("LocalAdventureAradCapsuleSeed", "capsules->50 once");
					}
					catch (LocalEntryPersistenceException ex28)
					{
						await context.RecordResultAsync("LocalAdventureAradCapsuleSeedFailed", ex28.Message);
					}
				}
				if (opcode == 1800 && (object)account != null && store != null && items != null && assetsStore != null && mercenary != null && !aradPersist.RubiesSeeded)
				{
					try
					{
						ImmutableArray<uint> seedIds;
						if (mercenary.PickItems.TryGetValue("ruby_10", out var value6) && !value6.IsDefaultOrEmpty)
						{
							seedIds = value6;
						}
						else
						{
							seedIds = (mercenary.PickItems.TryGetValue("ruby_1", out var value7) ? value7 : default(ImmutableArray<uint>));
						}
						if (!seedIds.IsDefaultOrEmpty)
						{
							LocalItemTemplate localItemTemplate2 = items.Get(seedIds[0]);
							if ((object)localItemTemplate2 == null)
							{
								try
								{
									items.PrepareGm(seedIds[0]);
									localItemTemplate2 = items.GetGm(seedIds[0]);
								}
								catch (InvalidDataException)
								{
									localItemTemplate2 = null;
								}
							}
							if ((object)localItemTemplate2 != null)
							{
								LocalAssetGrant dailyGrant = LocalGiftBoxRules.Grant(localItemTemplate2, 200u, DateTimeOffset.UtcNow);
								LocalAssetsSnapshot before4 = await assetsStore.ReadAssetsAsync(account, token);
								LocalAssetsSnapshot next6 = LocalAssetMutations.PlanChange(account, before4, ImmutableArray<LocalAssetDebit>.Empty, ImmutableCollectionsMarshal.AsImmutableArray(new LocalAssetGrant[1] { dailyGrant }), new LocalWalletChange(0L, 0L, 0L));
								IPreparedLocalAssetsWrite preparedLocalAssetsWrite4 = await assetsStore.PrepareAdventurePurchaseAsync(account, before4, next6, null, token);
								preparedLocalAssetsWrite4.Commit();
								await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(preparedLocalAssetsWrite4.ProposedAccount, preparedLocalAssetsWrite4.ProposedAssets), token);
								await store.MutateAradAsync(account.Account, (LocalAradState localAradState6) => localAradState6 with
								{
									RubiesSeeded = true
								}, token);
								aradPersist = aradPersist with
								{
									RubiesSeeded = true
								};
								await context.RecordResultAsync("LocalAdventureAradSeed", seedIds[0].ToString());
							}
						}
					}
					catch (Exception ex30) when ((ex30 is InvalidDataException || ex30 is LocalEntryPersistenceException) ? true : false)
					{
						await context.RecordResultAsync("LocalAdventureAradSeedFailed", ex30.Message);
					}
				}
				num = opcode;
				if ((num == 1794 || num == 1800) ? true : false)
				{
					await PushAsync(1881, LocalAradPackets.RuntimeSnapshot(conquest));
				}
				num = opcode;
				if ((num == 1794 || (uint)(num - 1800) <= 2u || (uint)(num - 1833) <= 3u) ? true : false)
				{
					await PushAsync(1880, LocalAradPackets.Units(groupTag, LocalAradPackets.CharacterUnits(account, aradPersist, adventure)));
					await PushAsync(1882, LocalAradPackets.Units(groupTag, LocalAradPackets.MercenaryUnits(LocalAradPackets.WithRecomputedPower(aradPersist, mercenary))));
					// 打开面板(1800)/刷新(1794)/兑换(1801)/用胶囊(1802)/胶囊派遣(1833-1835)/领奖励(1836)都要带钱包，
					// 否则界面顶部的冒险团货币一直显示 0。
					await PushAsync(1883, LocalAradPackets.RecruitmentAccount(aradPersist));
					await PushAsync(13, LocalAradPackets.WalletPacket(aradPersist, Math.Max(0u, mercenary?.DailyTokenItem ?? 10316360)));
				}
				num = opcode;
				if ((num == 1800 || (uint)(num - 1833) <= 2u) ? true : false)
				{
					await PushAsync(1969, LocalAradPackets.ConquestZones(conquest, aradPersist.ConquestRuns, aradPersist.DungeonClears));
					await PushAsync(1970, LocalAradPackets.ConquestLimits(conquest, aradPersist));
				}
				num = opcode;
				if (((uint)(num - 1798) <= 2u || (uint)(num - 1833) <= 2u) ? true : false)
				{
					await PushAsync(1879, LocalAradPackets.Presets());
				}
				num = opcode;
				if (((uint)(num - 1794) <= 1u || num == 1800) ? true : false)
				{
					await PushAsync(1878, LocalAradPackets.AbilityPoints(aradPersist));
				}
				switch (opcode)
				{
				case 1794:
				case 1800:
				case 1801:
				case 1802:
				case 1805:
				case 1836:
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag && (object)aradAccount != null && assetsStore != null)
				{
					LocalAssetsSnapshot assets = await assetsStore.ReadAssetsAsync(aradAccount, token);
					await PushAsync(13, LocalAssetsModule.BagPacket(assets));
					await PushAsync(1883, LocalAradPackets.RecruitmentAccount(aradPersist));
				}
				switch (opcode)
				{
				case 1794:
				case 1800:
				case 1805:
				case 1836:
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag && (object)aradAccount != null && (object)afterCancel != null)
				{
					await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, aradAccount, afterCancel, groups, adventure, shop, challenges, token, conditions);
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 1 }), token);
				await context.RecordResultAsync("LocalAdventureArad", JsonSerializer.Serialize(new
				{
					Opcode = opcode,
					Mode = groupTag,
					RequestHex = Convert.ToHexString(request)
				}));
				return new RouteResult("LocalAdventureArad");
			}
			if (opcode == 1491)
			{
				if (request.Length != 0)
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3] { 0, 3, 0 }), token);
					return new RouteResult("LocalAdventureCapsuleRejected");
				}
				(byte[] Body, string Detail, LocalAccountSnapshot? Next) capsule = await ClaimCapsulesAsync(account, progression, entries, shop, assetsStore, context, token);
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, capsule.Body), token);
				if (capsule.Body.Length == 1 && capsule.Body[0] == 1)
				{
					LocalAccountSnapshot aradAccount = capsule.Next;
					if ((object)aradAccount != null)
					{
						LocalCharacter chosen = aradAccount.Selected;
						if ((object)chosen != null && store != null)
						{
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 37, packet.Sequence, LocalDungeonSettlementPackets.CharacterState(chosen.Level, chosen.Gameplay.Progression.Experience, chosen.Gameplay.Progression.Sp, chosen.Gameplay.Progression.Tp)), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 342, packet.Sequence, LocalEntryPackets.TownAccess(chosen.Gameplay.Quests.Cleared.Keys)), token);
							await LocalSkillsModule.ProjectAsync(context, packet.Sequence, chosen, token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, packet.Sequence, LocalActorProjection.Mode0(context, LocalEntryModule.View(chosen))), token);
							await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 2, packet.Sequence, LocalEntryPackets.UserInfoSubtype6(chosen.Id)), token);
							LocalAdventureGroupState state5 = await store.ReadAdventureGroupAsync(aradAccount.Account, token);
							await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, aradAccount, state5, groups, adventure, shop, challenges, token, conditions);
						}
					}
				}
				await context.RecordResultAsync("LocalAdventureCapsuleClaim", JsonSerializer.Serialize(new
				{
					ReplyHex = Convert.ToHexString(capsule.Body),
					Reason = capsule.Detail,
					Account = (account?.Account ?? "")
				}));
				return new RouteResult("LocalAdventureCapsuleClaim");
			}
			if (opcode == 1406)
			{
				(byte[] Body, string Detail, LocalAssetsSnapshot? After, LocalAccountSnapshot? Account) purchase = await PurchaseAsync(request, account, state, shop, context, token);
				LocalAssetsSnapshot item3 = purchase.After;
				if ((object)item3 != null)
				{
					LocalAccountSnapshot aradAccount = purchase.Account;
					if ((object)aradAccount != null && store != null)
					{
						await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, LocalAssetsModule.BagPacket(item3)), token);
						try
						{
							LocalAdventureGroupState state6 = await store.ReadAdventureGroupAsync(aradAccount.Account, token);
							await LocalAdventureProjection.SendFullAsync(context, packet.Sequence, aradAccount, state6, groups, adventure, shop, challenges, token, conditions);
						}
						catch (LocalEntryPersistenceException)
						{
						}
					}
				}
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, purchase.Body), token);
				await context.RecordResultAsync("LocalAdventureShopPurchase", JsonSerializer.Serialize(new
				{
					RequestHex = Convert.ToHexString(request),
					ReplyHex = Convert.ToHexString(purchase.Body),
					Reason = purchase.Detail,
					Account = (account?.Account ?? "")
				}));
				return new RouteResult("LocalAdventureShopPurchase", purchase.Detail);
			}
			if (opcode == 1723)
			{
				if ((object)account == null || store == null || (object)state == null || request.Length < 2 || ((ReadOnlySpan<byte>)request.AsSpan(2)).IndexOfAnyExcept((byte)0) >= 0)
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 0 }), token);
					return new RouteResult("LocalAdventureChallengeRejected");
				}
				ushort category = BitConverter.ToUInt16(request, 0);
				if (category == 0 || challenges == null || !challenges.Challenges.Any((LocalAdventureChallenge c) => c.Category == category))
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 0 }), token);
					return new RouteResult("LocalAdventureChallengeRejected");
				}
				try
				{
					LocalAdventureGroupState afterCancel = await store.SelectChallengeAsync(account.Account, category, token);
					byte[] array19 = new byte[3] { 1, 0, 0 };
					BitConverter.TryWriteBytes(array19.AsSpan(1), category);
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, array19), token);
					Func<byte[], CancellationToken, ValueTask> sendAsync = context.SendAsync;
					ushort slot = packet.Sequence;
					IAdventureChallengeCatalog catalog = challenges;
					LocalAdventureGroupState state7 = afterCancel;
					ILocalAdventureChallengeConditionCatalog localAdventureChallengeConditionCatalog = conditions;
					LocalAccountSnapshot aradAccount = account;
					await sendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1763, slot, LocalAdventureGroupPackets.BuildChallengeBody(catalog, state7, localAdventureChallengeConditionCatalog, aradAccount, await LocalAdventureGroupPackets.ReadClearsAsync(account, store, token))), token);
				}
				catch (LocalEntryPersistenceException ex32)
				{
					await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[1] { 0 }), token);
					await context.RecordResultAsync("LocalAdventureChallengeSelectFailed", ex32.Message);
				}
				return new RouteResult("LocalAdventureChallengeSelect");
			}
			LocalAdventureGroupReply reply = LocalAdventureGroupPackets.Build(opcode, userId, summary, account?.Characters ?? ImmutableArray<LocalCharacter>.Empty, character, account?.Account ?? "", state, adventure, shop);
			await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, reply.Class, reply.Opcode, packet.Sequence, reply.Body), token);
			if (opcode == 1395)
			{
				Func<byte[], CancellationToken, ValueTask> sendAsync = context.SendAsync;
				ushort slot = packet.Sequence;
				IAdventureChallengeCatalog catalog = challenges;
				LocalAdventureGroupState afterCancel = state;
				ILocalAdventureChallengeConditionCatalog localAdventureChallengeConditionCatalog = conditions;
				LocalAccountSnapshot aradAccount = account;
				await sendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1763, slot, LocalAdventureGroupPackets.BuildChallengeBody(catalog, afterCancel, localAdventureChallengeConditionCatalog, aradAccount, await LocalAdventureGroupPackets.ReadClearsAsync(account, store, token))), token);
			}
			await context.RecordResultAsync("LocalAdventureGroupReplied", JsonSerializer.Serialize(new
			{
				RequestOpcode = (int)opcode,
				RequestHex = Convert.ToHexString(request),
				ReplyOpcode = (int)reply.Opcode,
				ReplyClass = (int)reply.Class,
				ReplyLen = reply.Body.Length,
				Level = summary.Level,
				Point = summary.TotalPoint,
				Characters = (account?.Characters.Length ?? 0)
			}));
			return new RouteResult("LocalAdventureGroupReplied");
			async ValueTask PushAsync(ushort pushOpcode, byte[] body)
			{
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, pushOpcode, packet.Sequence, body), token);
			}
			async ValueTask<RouteResult> RejectCapsuleAsync(ushort code)
			{
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[3]
				{
					0,
					(byte)(code & 0xFF),
					(byte)(code >> 8)
				}), token);
				return new RouteResult("LocalAdventureAradCapsuleRejected");
			}
			async ValueTask SendCollectionFailureAsync(ushort error)
			{
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, packet.Sequence, new byte[2]
				{
					0,
					(byte)(error & 0xFF)
				}), token);
			}
			async ValueTask SendFailureAsync(ushort num32, ushort error)
			{
				await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, num32, packet.Sequence, new byte[3]
				{
					0,
					(byte)(error & 0xFF),
					(byte)(error >> 8)
				}), token);
			}
		}

		private static async ValueTask SendCollectionStateAsync(RouteContext context, ushort sequence, LocalAdventureGroupState state, byte box, CancellationToken token)
		{
			LocalAdventureCollectionItem[] array = (from i in state.CollectionItems.Where((LocalAdventureCollectionItem i) =>
				{
					if (i.Box == box)
					{
						uint templateId = i.Item.Template.TemplateId;
						if (templateId != 0)
						{
							return templateId <= int.MaxValue;
						}
						return false;
					}
					return false;
				})
				orderby i.Slot
				select i).Take(255).ToArray();
			byte[] array2 = new byte[8 + 4 * array.Length];
			array2[0] = box;
			array2[1] = 1;
			array2[6] = 1;
			array2[7] = (byte)array.Length;
			for (int num = 0; num < array.Length; num++)
			{
				BitConverter.TryWriteBytes(array2.AsSpan(8 + num * 4), (int)array[num].Item.Template.TemplateId);
			}
			await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1003, sequence, array2), token);
		}

		private static bool Eligible(LocalCharacter character, byte job, byte packed)
		{
			byte level = character.Level;
			bool flag = ((level < 90 || level > 100) ? true : false);
			if (flag || character.Id == 0 || character.Job > 15 || string.IsNullOrEmpty(character.Name))
			{
				return false;
			}
			byte growType = character.Gameplay.Progression.GrowType;
			int num = growType & 0xF;
			flag = ((num < 1 || num > 5) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int num2 = (growType >> 4) & 7;
				bool flag3 = ((num2 < 2 || num2 > 3) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				return false;
			}
			if (character.Job != job)
			{
				return false;
			}
			if (packed != 0 && LocalAdventureGroupPackets.GrowCode(growType) != LocalAdventureGroupPackets.GrowCode(packed))
			{
				return false;
			}
			return true;
		}

		private static uint RegistrationToken(LocalAccountSnapshot account, LocalCharacter character)
		{
			ulong num = 1469598103934665603uL;
			string account2 = account.Account;
			foreach (char c in account2)
			{
				num ^= c;
				num *= 1099511628211L;
			}
			num ^= (ulong)account.Epoch;
			num *= 1099511628211L;
			num ^= character.Id;
			num *= 1099511628211L;
			uint num2 = (uint)((int)(num ^ (num >> 32)) & 0x7FFFFFFF);
			if (num2 != 0)
			{
				return num2;
			}
			return 1u;
		}

		private static byte GroupTag(LocalCharacter? character)
		{
			return ((object)character != null) ? ((byte)1) : ((byte)0);
		}

		private byte CollectionGroup(LocalCharacter character)
		{
			byte? b = collection?.GroupOf(character.Job);
			if (!b.HasValue)
			{
				if (character.Job >= 20)
				{
					return 0;
				}
				return character.Job;
			}
			return b.GetValueOrDefault();
		}

		private async ValueTask<(byte[] Body, string Detail, LocalAccountSnapshot? Next)> ClaimCapsulesAsync(LocalAccountSnapshot? account, ILocalProgressionCatalog? progression, ILocalEntryStore? entries, IAdventureShopCatalog? shop, ILocalAssetsStore? assetsStore, RouteContext context, CancellationToken token)
		{
			LocalCharacter ch = account?.Selected;
			if ((object)ch == null || store == null || progression == null || entries == null || shop == null)
			{
				return (new byte[3] { 0, 3, 0 }, "capsule-no-context", null);
			}
			LocalAdventureCapsuleRules rules = shop.Capsules;
			if (rules.NeedMinimumExperience == 0L || rules.MaximumExperience == 0L || rules.MaximumCount == 0 || rules.GiveExperience == 0L)
			{
				return (new byte[3] { 0, 3, 0 }, "capsule-no-rules", null);
			}
			if (ch.Level < rules.MinimumLevel)
			{
				return (new byte[3] { 0, 14, 0 }, "capsule-level-low", null);
			}
			if (ch.Level > rules.MaximumLevel)
			{
				return (new byte[3] { 0, 13, 0 }, "capsule-level-high", null);
			}
			LocalAdventureCapsuleGrant plan;
			try
			{
				plan = LocalAdventureCapsules.Plan(rules, (await store.ReadAdventureGroupAsync(account.Account, token)).CapsuleCharge);
				if (plan.Count == 0)
				{
					return (new byte[3] { 0, 3, 0 }, "capsule-not-enough", null);
				}
				if (plan.Award > uint.MaxValue)
				{
					return (new byte[3] { 0, 3, 0 }, "capsule-award-overflow", null);
				}
				if (!(await store.SpendCapsuleChargeAsync(account.Account, plan.Consumed, token)))
				{
					return (new byte[3] { 0, 3, 0 }, "capsule-charge-race", null);
				}
			}
			catch (LocalEntryPersistenceException ex)
			{
				return (new byte[3] { 0, 3, 0 }, "capsule-store-failed: " + ex.Message, null);
			}
			try
			{
				LocalProgressionChange localProgressionChange = LocalProgressionRules.AddExperience(ch.Job, ch.Level, ch.Stats, ch.Gameplay.Progression, (uint)plan.Award, progression);
				LocalGameplayProfile gameplay = LocalSkillBuilds.ApplyProgression(ch.Gameplay, localProgressionChange.Progression);
				LocalCharacter localCharacter = ch with
				{
					Level = localProgressionChange.Level,
					Stats = localProgressionChange.Stats,
					Gameplay = gameplay
				};
				LocalAccountSnapshot next = account with
				{
					Selected = localCharacter,
					Characters = account.Characters.Replace(ch, localCharacter)
				};
				IPreparedLocalEntryWrite write = await entries.PrepareSaveAsync(account, next, releaseOwner: false, token);
				write.Commit();
				LocalAssetsSnapshot assetsAfter = null;
				if (assetsStore != null)
				{
					try
					{
						assetsAfter = await assetsStore.ReadAssetsAsync(write.Proposed, token);
					}
					catch (LocalEntryPersistenceException)
					{
					}
				}
				await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(write.Proposed, assetsAfter), token);
				return (new byte[1] { 1 }, "capsule-ok count=" + plan.Count + " award=" + plan.Award, write.Proposed);
			}
			catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is LocalEntryPersistenceException || ex3 is LocalEntryLeaseException) ? true : false)
			{
				try
				{
					await store.AddCapsuleChargeAsync(account.Account, plan.Consumed, token);
				}
				catch (LocalEntryPersistenceException ex4)
				{
					return (new byte[3] { 0, 3, 0 }, "capsule-failed-refund-failed: " + ex3.Message + " / " + ex4.Message, null);
				}
				return (new byte[3] { 0, 3, 0 }, "capsule-failed-refunded: " + ex3.Message, null);
			}
		}

		private static async ValueTask<byte[]> RenameAsync(byte[] request, bool commit, LocalAccountSnapshot? account, ILocalAdventureGroupStore? store, CancellationToken token)
		{
			if (request.Length < 4 || (object)account == null || store == null)
			{
				return Fail(Array.Empty<byte>(), 3);
			}
			uint num = BitConverter.ToUInt32(request, 0);
			if (num == 0 || num > 16 || 4 + num > request.Length)
			{
				return Fail(Array.Empty<byte>(), 159);
			}
			if (((ReadOnlySpan<byte>)request.AsSpan((int)(4 + num))).IndexOfAnyExcept((byte)0) >= 0)
			{
				return Fail(Array.Empty<byte>(), 159);
			}
			byte[] name = request.AsSpan(4, (int)num).ToArray();
			if (Array.IndexOf(name, (byte)0) >= 0)
			{
				return Fail(name, 159);
			}
			string text;
			try
			{
				text = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(name);
			}
			catch (DecoderFallbackException)
			{
				return Fail(name, 159);
			}
			if (text.Any(char.IsControl) || text.Any(char.IsWhiteSpace))
			{
				return Fail(name, 159);
			}
			bool flag;
			try
			{
				flag = await store.IsGroupNameAvailableAsync(account.Account, text, token);
			}
			catch (LocalEntryPersistenceException)
			{
				return Fail(name, 3);
			}
			if (!flag)
			{
				return Fail(name, 20);
			}
			if (!commit)
			{
				byte[] array = new byte[5 + name.Length];
				array[0] = 1;
				BitConverter.TryWriteBytes(array.AsSpan(1, 4), (uint)name.Length);
				name.CopyTo(array.AsSpan(5));
				return array;
			}
			try
			{
				await store.RenameAsync(account.Account, text, token);
				byte[] array2 = new byte[5 + name.Length];
				array2[0] = 1;
				BitConverter.TryWriteBytes(array2.AsSpan(1, 4), (uint)name.Length);
				name.CopyTo(array2.AsSpan(5));
				return array2;
			}
			catch (LocalEntryPersistenceException)
			{
				return Fail(name, 20);
			}
			catch (Exception)
			{
				return Fail(name, 3);
			}
			static byte[] Fail(byte[] array3, byte code)
			{
				return new byte[3]
				{
					0,
					(byte)(code & 0xFF),
					(byte)(code >> 8)
				};
			}
		}

		private async ValueTask<(byte[] Body, string Detail, LocalAssetsSnapshot? After, LocalAccountSnapshot? Account)> PurchaseAsync(byte[] request, LocalAccountSnapshot? account, LocalAdventureGroupState? state, IAdventureShopCatalog? catalog, RouteContext context, CancellationToken token)
		{
			if (request.Length < 9 || ((ReadOnlySpan<byte>)request.AsSpan(9)).IndexOfAnyExcept((byte)0) >= 0 || catalog == null || (object)account == null || store == null || (object)state == null)
			{
				return (new byte[3] { 0, 3, 0 }, "invalid-request", null, null);
			}
			byte shopId = request[0];
			uint itemId = BitConverter.ToUInt32(request, 1);
			uint count = BitConverter.ToUInt32(request, 5);
			if (count == 0)
			{
				return (new byte[3] { 0, 3, 0 }, "count-zero", null, null);
			}
			LocalAdventureShopOffer offer = catalog.FindOffer(shopId, itemId);
			if ((object)offer == null)
			{
				return (new byte[3] { 0, 3, 0 }, "offer-absent", null, null);
			}
			byte b = shopId;
			// 原为 <=1，只放行 shop0/1（金币商店）；冒险硬币商店是 shop3，被这里误拒。
			bool flag = (uint)b <= 3u;
			if (!flag || offer.RestrictionCode != 3)
			{
				return (new byte[3] { 0, 3, 0 }, "restriction-code", null, null);
			}
			if (state.Level < offer.MinimumAdventureLevel)
			{
				return (new byte[3] { 0, 235, 0 }, "level-too-low", null, null);
			}
			ulong total = (ulong)offer.UnitPrice * (ulong)count;
			if (total > uint.MaxValue)
			{
				return (new byte[3] { 0, 3, 0 }, "amount-overflow", null, null);
			}
			if (assetsStore == null || items == null)
			{
				return (new byte[3] { 0, 3, 0 }, "assets-unavailable", null, null);
			}
			LocalAssetsSnapshot before;
			LocalAssetsSnapshot next;
			try
			{
				before = await assetsStore.ReadAssetsAsync(account, token);
				LocalItemTemplate localItemTemplate = items.Get(itemId);
				if ((object)localItemTemplate == null)
				{
					items.PrepareGm(itemId);
					localItemTemplate = items.GetGm(itemId);
				}
				if ((object)localItemTemplate == null)
				{
					return (new byte[3] { 0, 3, 0 }, "template-absent", null, null);
				}
				LocalAssetGrant localAssetGrant = LocalGiftBoxRules.Grant(localItemTemplate, count, DateTimeOffset.UtcNow);
				next = LocalAssetMutations.PlanChange(account, before, ImmutableArray<LocalAssetDebit>.Empty, ImmutableCollectionsMarshal.AsImmutableArray(new LocalAssetGrant[1] { localAssetGrant }), new LocalWalletChange(0L, 0L, 0L));
			}
			catch (InvalidDataException ex)
			{
				return (new byte[3] { 0, 204, 0 }, "plan-failed: " + ex.Message, null, null);
			}
			catch (LocalEntryPersistenceException ex2)
			{
				return (new byte[3] { 0, 3, 0 }, "assets-read-failed: " + ex2.Message, null, null);
			}
			if (state.Purchases.Where((LocalAdventurePurchaseCount p) => p.Shop == shopId && p.ItemId == itemId).Aggregate(0uL, (ulong sum, LocalAdventurePurchaseCount p) => sum + p.PurchasedCount) + count > offer.PurchaseLimit)
			{
				return (new byte[3] { 0, 19, 0 }, "purchase-limit", null, null);
			}
			try
			{
				LocalAdventureShopDebit debit = new LocalAdventureShopDebit(shopId, itemId, count, offer.PurchaseLimit, (uint)total);
				IPreparedLocalAssetsWrite write = await assetsStore.PrepareAdventurePurchaseAsync(account, before, next, debit, token);
				write.Commit();
				LocalAdventureCommittedOutcome localAdventureCommittedOutcome = (await context.Session.SubmitAsync(new LocalAdventureCommittedCommand(write.ProposedAccount, write.ProposedAssets), token)).Outcome as LocalAdventureCommittedOutcome;
				return (new byte[1] { 1 }, "paid", write.ProposedAssets, localAdventureCommittedOutcome?.Account ?? write.ProposedAccount);
			}
			catch (LocalAdventurePurchaseRejected localAdventurePurchaseRejected)
			{
				return (new byte[3]
				{
					0,
					(byte)(localAdventurePurchaseRejected.Code & 0xFF),
					(byte)(localAdventurePurchaseRejected.Code >> 8)
				}, "rejected-" + localAdventurePurchaseRejected.Message, null, null);
			}
			catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is LocalEntryPersistenceException) ? true : false)
			{
				return (new byte[3] { 0, 204, 0 }, "grant-failed: " + ex3.Message, null, null);
			}
		}
	}

	public const ushort ProfileOpcode = 1395;

	public const ushort SeriaBuffOpcode = 433;

	public const ushort ShopOpcode = 1406;

	public const ushort CapsuleOpcode = 1491;

	public const ushort ChallengeOpcode = 1723;

	public const ushort NicknameCommitOpcode = 1430;

	public const ushort NicknameCheckOpcode = 1436;

	public const ushort NicknameNoticeOpcode = 1363;

	public const ushort RegisterQueryOpcode = 1468;

	public const ushort RegisterCommitOpcode = 1469;

	public const ushort CollectionQueryOpcode = 1015;

	public const ushort CollectionPlaceOpcode = 1016;

	public const ushort CollectionTakeOpcode = 1017;

	public const ushort WeeklyEliteOpcode = 781;

	public const ushort WeeklyEliteOpcode2 = 782;

	public const ushort WeeklyEliteOpcode3 = 783;

	public const ushort WeeklyEliteOpcode4 = 1718;

	public const ushort WeeklyEliteOpcode5 = 1810;

	private const long GoldPickCost = 100000L;

	// 单颗成长胶囊提供的经验。PVF 侧为 [grow capsule]/[exp]；当前 catalog 未解析该段，
	// 取不到时回退 50000（与原实现保持一致）。
	private const uint CapsuleExperience = 50000u;

	// 讨伐休息阶梯兜底（秒）：PVF [conquest rest] 取不到时使用，与参考实现一致。
	private static readonly ImmutableArray<int> DefaultConquestWait = ImmutableArray.Create(1200, 1800, 2400, 3000, 3600);

	private static readonly ushort[] AradOpcodes = new ushort[16]
	{
		1793, 1794, 1795, 1798, 1799, 1800, 1801, 1802, 1805, 1833,
		1834, 1835, 1836, 1876, 1929, 1930
	};

	private static readonly ushort[] Handled = new ushort[31]
	{
		1395, 433, 1406, 1491, 1723, 1430, 1436, 1468, 1469, 1015,
		1016, 1017, 781, 782, 783, 1718, 1810, 1793, 1794, 1795,
		1798, 1799, 1800, 1801, 1802, 1805, 1833, 1834, 1835, 1836,
		1876
	};

	public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner)
	{
		foreach (KeyValuePair<RouteKey, IFrameHandler> item in inner)
		{
			yield return item;
		}
		ushort[] handled = Handled;
		foreach (ushort opcode in handled)
		{
			yield return new KeyValuePair<RouteKey, IFrameHandler>(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), new Handler(groups, store, adventure, shop, assets, items, progression, entries, challenges, collection, weeklyElite, conditions, conquest, mercenary, opcode));
		}
	}
}
