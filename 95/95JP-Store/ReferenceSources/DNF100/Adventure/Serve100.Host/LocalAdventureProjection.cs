using System.Threading;
using System.Threading.Tasks;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAdventureProjection
{
	public static async ValueTask SendFullAsync(RouteContext context, ushort sequence, LocalAccountSnapshot account, LocalAdventureGroupState state, ILocalAdventureGroupCatalog groups, IAdventure2018Catalog adventure, IAdventureShopCatalog? shop, IAdventureChallengeCatalog? challenges, CancellationToken token, ILocalAdventureChallengeConditionCatalog? conditions = null)
	{
		LocalCharacter selected = account.Selected;
		ushort userId = selected?.Id ?? 1;
		LocalAdventureGroupSummary summary = (((object)selected == null) ? LocalAdventureGroupSummary.Empty : groups.Calculate(new _003C_003Ez__ReadOnlySingleElementList<byte>(selected.Level)));
		await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1331, sequence, LocalAdventureGroupPackets.BuildPush(userId, summary, account.Characters, state.GroupName ?? account.Account, selected, state, adventure, shop)), token);
		await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1337, sequence, LocalAdventureGroupPackets.BuildProgress(userId, state, adventure, shop)), token);
		// 1763 的挑战进度依赖 DungeonClears：之前这里没传，导致"清图类挑战"永远 0 进度/0 完成，
		// 客户端 HUD 的「挑战者」计数因此恒 0（结算时另一条推送带了 clears，所以只有开面板/设代表后才被打回 0）。
		IReadOnlyDictionary<uint, int>? clears = await LocalAdventureGroupPackets.ReadClearsAsync(account, context.AdventureGroups, token);
		await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 1763, sequence, LocalAdventureGroupPackets.BuildChallengeBody(challenges, state, conditions, account, clears)), token);
	}
}
