using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed partial class Cn115PartyCreateHandler(Cn115PartyDirectory parties, ICharacterStore characters, Cn115Inventory inventory, Cn115PartyWireOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] info = Convert.FromHexString(options.InfoHex);

	private readonly byte[] member = Convert.FromHexString(options.MemberHex);

	private readonly byte[] tail = Convert.FromHexString(options.TailHex);

	public byte Category => 1;

	public ushort OpCode => 12;

	public Cn115SpecialChannelTown? SpecialAdmissionTown { get; set; }

	public Cn115TownPresence? TownPresence { get; set; }

	public ushort DefaultUdpPort { get; set; }

	public uint DefaultUdpMtu { get; set; } = 1380u;

	public const uint MinPartyUdpMtu = 1280u;

    public Func<long,long,string?>? WorldBossResultR192 { get; set; }

    public Cn110AzureRecruitment? AzureRecruitment { get; set; }

	public Func<GameConnectionState,CharacterRecord,Cn110ParadoxCommandsR25.Command,CancellationToken,Task<string>>? ParadoxNode { get; set; }

    public Func<long, long, Cn110ParadoxCommandsR25.Command, string>? ParadoxCommand { get; set; }

    public Func<long,long,int?,int,int,Cn110ParadoxCommandsR25.Discovery>? ParadoxDiscover { get; set; }

    public Func<long, long, Cn110ClubCommandR26, string>? ClubCommand { get; set; }

    public Cn110MaterialMarketR30? MaterialMarket { get; set; }

    public Cn110MarketBagListingR127? MarketBagR127 { get; set; }

    public Cn110VaultMoveReplayR128? VaultMoveR128 { get; set; }

    public Cn110ItemLockReplayR129? ItemLockR129 { get; set; }

    public Cn110ScriptShopStoreR122? ScriptShopR122 { get; set; }

    public Cn110FriendGiftStoreR124? FriendGiftR124 { get; set; }

    public Cn110GuildR28? Guild { get; set; }

    public Cn110GuildWarehouseR152? GuildWarehouseR152 { get; set; }

    public Cn110FriendWireR27? Friends { get; set; }

    public Cn110SocialReplayWireR125? SocialReplayR125 { get; set; }

    public Cn110MailReplayWireR126? MailReplayR126 { get; set; }

    public Cn110PlayTasksR28? PlayTasks { get; set; }

    // Server-side purchase entry until a client PVF NPC shelf is authored.
    public Cn110DailyGiftR47? DailyGift { get; set; }
    public Cn115CashBalanceHandler? DailyGiftBalance { get; set; }

    public Func<GameConnectionState,CharacterRecord,int,bool,CancellationToken,Task<string>>? MineR33 { get; set; }

    public Cn115Fatigue? RosterFatigue { get; set; }

	public Cn115PartyDirectory Directory => parties;

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? AsrahanPreCounters { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? Conquest115Counters { get; set; }

	public Func<Cn115PartyDirectory.Snapshot, byte[]>? LegionCounters { get; set; }

	public Func<long, long, bool>? IsOtherGroup { get; set; }

	public Func<GameConnectionState, ushort, byte[], CancellationToken, Task>? ReleasePreviousOtherGroup { get; set; }

	public Func<GameConnectionState, CancellationToken, Task>? BeforeCastleCreate { get; set; }

	public Action<GameConnectionState, PartyCn115.CreateRequest>? ValidateCreate { get; set; }

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? RaidPartyCreate { get; set; }

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if (characters.Find(account, character) is not { } player)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		bool flag = RaidPartyCreate != null;
		if (flag)
		{
			flag = await RaidPartyCreate(c, frame, ct);
		}
		if (flag)
		{
			return;
		}
		Cn115PartyDirectory.Snapshot party = null;
		byte[] array = null;
		Cn110AzureRecruitment.Quote? azure = null;
        string? channelRefusal = null;
        string? mineNotice = null;
        var recruitmentOwner=c.Session.ReadIdentity();
        bool refreshNightmare=false;
        async Task RefreshNightmareIdentity()
        {
            if (!refreshNightmare || recruitmentOwner.Account!=account || recruitmentOwner.Character!=character ||
                !c.Session.Owns(recruitmentOwner)) return;
            byte[] appearance;
            try { appearance=inventory.BuildAppearance(c,player); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn,"PARTY","Nightmare identity refresh: "+ex.Message,c.ConnectionId);
                return;
            }
            if (c.Session.Owns(recruitmentOwner))
                await c.Sink.SendAsync(appearance,"CN115 Nightmare recruitment character and saved fame",ct);
        }
		try
		{
			if ((IsOtherGroup?.Invoke(account, character) ?? false) &&
				ReleasePreviousOtherGroup != null &&
				Cn110CharacterBulk.InTown(c))
			{
				ushort createSeq = frame.Length >= 13 ? BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)) : (ushort)0;
				await ReleasePreviousOtherGroup(c, createSeq, frame.Span.Slice(13).ToArray(), ct);
			}
			if (IsOtherGroup?.Invoke(account, character) ?? false)
			{
				throw new InvalidDataException("Another group owns this character");
			}
			if (c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
			{
				throw new InvalidDataException("Party recruitment requires town");
			}
			byte[] array2 = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			PartyCn115.CreateRequest createRequest = PartyCn115.ParseCreate(array2);
            if (MailReplayR126 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110MailReplayCommandR126.Parse(createRequest.Title) is { } mailReplay)
            {
                var owner=c.Session.ReadIdentity();
                if(owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                var result=await MailReplayR126.Execute(c,mailReplay,ct);
                string projectionKeyR1240=Cn110EconomicWireReplayR130.Resolve(account,character,"mail-command-projection",
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1240=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1240=MailReplayR126.PrepareProjectionR1240(projectionKeyR1240,account,character,createRequest.Title,projectionNowR1240);
                if(!projectionR1240.Accepted || !c.Session.Owns(owner)) return;
                int projectionStageR1240=projectionR1240.Stage;
                if(projectionStageR1240<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1240=MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,1,projectionNowR1240); }
                if(result.RefreshInventory && projectionStageR1240<2)
                {
                    foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 reliable mail inventory",ct); }
                    if(!c.Session.Owns(owner)) return; await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return;
                    projectionStageR1240=MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240);
                }
                else if(projectionStageR1240<2) projectionStageR1240=MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240);
                if(result.RefreshMail && projectionStageR1240<3) { await MailReplayR126.RefreshAlarmAsync(c,ct); if(!c.Session.Owns(owner)) return; projectionStageR1240=MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,3,projectionNowR1240); }
                else if(projectionStageR1240<3) projectionStageR1240=MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,3,projectionNowR1240);
                if(projectionStageR1240<4) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(result.Notice),false,ct); if(!c.Session.Owns(owner)) return; MailReplayR126.AdvanceProjectionR1240(projectionKeyR1240,account,character,4,projectionNowR1240); }
                return;
            }
            if (FriendGiftR124 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110FriendGiftOrderR124.Parse(createRequest.Title) is { } giftOrder)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=FriendGiftR124.Execute(account,character,giftOrder); }
                catch (Microsoft.Data.Sqlite.SqliteException ex)
                {
                    log.Write(ProtocolLogLevel.Warn,"FRIEND-GIFT",ex.Message,c.ConnectionId);
                    reply="好友赠礼数据库暂不可用，本次结果未确认；请用相同请求号重试。"; refresh=false;
                }
                string projectionKeyR1260=Cn110EconomicWireReplayR130.Resolve(account,character,"friend-gift-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1260=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1260=FriendGiftR124.PrepareProjectionR1260(projectionKeyR1260,account,character,createRequest.Title,projectionNowR1260);
                if(!projectionR1260.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1260=projectionR1260.Stage;
                if(projectionStageR1260<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=FriendGiftR124.AdvanceProjectionR1260(projectionKeyR1260,account,character,1,projectionNowR1260); }
                if(refresh && projectionStageR1260<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 friend gift sender inventory",ct); } if(!c.Session.Owns(owner)) return; await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=FriendGiftR124.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260); }
                else if(projectionStageR1260<2) projectionStageR1260=FriendGiftR124.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260);
                if(projectionStageR1260<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; FriendGiftR124.AdvanceProjectionR1260(projectionKeyR1260,account,character,3,projectionNowR1260); }
                return;
            }
            if (DailyGift != null && createRequest.Mode == 0 && createRequest.Action == 0 &&
                NoHumanParty(c) &&
                (createRequest.Title.AsSpan().SequenceEqual("#gift"u8) ||
                 createRequest.Title.AsSpan().SequenceEqual("#gift buy"u8)))
            {
                var owner = c.Session.ReadIdentity();
                if (owner.Account != account || owner.Character != character || !c.Session.Owns(owner)) return;
                bool buy = createRequest.Title.AsSpan().SequenceEqual("#gift buy"u8);
                string notice;
                bool bought = false;
                try
                {
                    if (!buy)
                    {
                        notice = DailyGift.BoughtToday(account)
                            ? "每日礼包：今天已购买。每日0点重置，每账号限购一次。"
                            : "每日礼包售价1金币，奖励1000万金币+10万点券。输入队名 #gift buy 购买。";
                    }
                    else
                    {
                        var giftIdentity = Cn110DailyGiftPartyReplayR113.Identity(
                            DailyGift.Today(), character, array2);
                        var result = DailyGift.PurchaseReplaySafe(account, character,
                            giftIdentity.Key, giftIdentity.Fingerprint);
                        bought = Cn110DailyGiftPartyReplayR113.Committed(result.Status);
                        notice = result.Status switch
                        {
                            Cn110DailyGiftR47.PurchaseStatus.Applied or Cn110DailyGiftR47.PurchaseStatus.Replayed => "每日礼包购买成功：已扣1金币，到账1000万金币和10万点券；今日不可重复购买。",
                            Cn110DailyGiftR47.PurchaseStatus.AlreadyBought => "今日礼包已购买，每账号每天仅限一次。",
                            Cn110DailyGiftR47.PurchaseStatus.InsufficientGold => "购买失败：背包金币不足1金币。",
                            Cn110DailyGiftR47.PurchaseStatus.GoldOverflow => "购买失败：金币将超出上限，未扣费也未发奖励。",
                            Cn110DailyGiftR47.PurchaseStatus.CashOverflow => "购买失败：点券将超出账户上限，未扣费也未发奖励。",
                            _ => "购买失败：账号或角色不存在。"
                        };
                    }
                }
                catch (Microsoft.Data.Sqlite.SqliteException ex)
                {
                    log.Write(ProtocolLogLevel.Warn,"DAILY-GIFT",ex.Message,c.ConnectionId);
                    notice = "每日礼包数据库暂不可用，未确认购买成功，请用 #gift 查看。";
                }
                string projectionKeyR1280=Cn110EconomicWireReplayR130.Resolve(account,character,"daily-gift-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1280=DateTimeOffset.UtcNow.ToUnixTimeSeconds(); var projectionR1280=DailyGift.PrepareProjectionR1280(projectionKeyR1280,account,character,createRequest.Title,projectionNowR1280);
                if(!projectionR1280.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1280=projectionR1280.Stage;
                if(projectionStageR1280<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1280=DailyGift.AdvanceProjectionR1280(projectionKeyR1280,account,character,1,projectionNowR1280); }
                if(bought && projectionStageR1280<2) { await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return; if(DailyGiftBalance!=null) await DailyGiftBalance.SendAsync(c,account,ct); if(!c.Session.Owns(owner)) return; projectionStageR1280=DailyGift.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280); }
                else if(projectionStageR1280<2) projectionStageR1280=DailyGift.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280);
                if(projectionStageR1280<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(notice),false,ct); if(!c.Session.Owns(owner)) return; DailyGift.AdvanceProjectionR1280(projectionKeyR1280,account,character,3,projectionNowR1280); }
                return;
            }
			if (ParadoxCommand != null && createRequest.Mode == 0 && createRequest.Action == 0 &&
                ((c.QuestTownId == 238 && c.QuestTownArea <= 1) || (c.QuestTownId == 38 && c.QuestTownArea == 0)) &&
                NoHumanParty(c) && Cn110ParadoxCommandsR25.Parse(createRequest.Title) is { } mazeCommand)
            {
                var stamp = c.Session.ReadIdentity();
                if (stamp.Account != account || stamp.Character != character || !c.Session.Owns(stamp)) return;
                if (mazeCommand.Action is 'e' or 'c' or 'x' or 'h' or 'q' or 'r')
                {
                    await Send(c, 1, OpCode, LegionCommandCn115.Failure(options.FailureCode), ct);
                    if (!c.Session.Owns(stamp)) return;
                    string init=ParadoxCommand(account, character, new('v'));
                    string answer=ParadoxNode == null || init==Cn110ParadoxCommandsR25.UnavailableNotice
                        ? "迷宫节点数据暂不可用。" : await ParadoxNode(c, player, mazeCommand, ct);
                    if (c.Session.Owns(stamp)) await Send(c, 0, 488, Cn110RaidWave3.Notice(answer), ct);
                    return;
                }
                var notice = ParadoxCommand(account, character, mazeCommand);
                if (!c.Session.Owns(stamp)) return;
                await Send(c, 1, OpCode, LegionCommandCn115.Failure(options.FailureCode), ct);
                if (c.Session.Owns(stamp)) await Send(c, 0, 488, Cn110RaidWave3.Notice(notice), ct);
                return;
            }
            if (ClubCommand != null && createRequest.Mode == 0 && createRequest.Action == 0 &&
                NoHumanParty(c) && Cn110ClubCommandR26.Parse(createRequest.Title) is { } club)
            {
                var stamp = c.Session.ReadIdentity();
                if (stamp.Account != account || stamp.Character != character || !c.Session.Owns(stamp)) return;
                var notice = ClubCommand(account, character, club);
                if (!c.Session.Owns(stamp)) return;
                await Send(c, 1, OpCode, LegionCommandCn115.Failure(options.FailureCode), ct);
                if (c.Session.Owns(stamp)) await Send(c, 0, 488, Cn110RaidWave3.Notice(notice), ct);
                return;
            }
            if (createRequest.Mode==0 && createRequest.Action==1 && parties.Find(c)!=null &&
                Cn110PartyModerationCommandR123.Parse(createRequest.Title) is { } moderation)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                await ReconcileModerationR123Async(ct);
                var changed=parties.ModerateR123(c,moderation,
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),array2);
                await PublishAsync(changed.After,ct);
                if (changed.Removed != null)
                    await DeliverModerationRemovalR123Async(changed.Removed,changed.Before,ct);
                if (!c.Session.Owns(owner)) return;
                await Send(c,1,OpCode,new byte[1] { 1 },ct);
                if (c.Session.Owns(owner))
                    await Cn110ClientPreferences.SendAsync(c,owner,0,488,
                        Cn110RaidWave3.Notice(changed.Notice),false,ct);
                return;
            }
            if (ScriptShopR122 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110ScriptShopOrderR122.Parse(createRequest.Title) is { } shopOrder)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=ScriptShopR122.Execute(account,character,shopOrder); }
                catch (Microsoft.Data.Sqlite.SqliteException ex)
                {
                    log.Write(ProtocolLogLevel.Warn,"SCRIPT-SHOP",ex.Message,c.ConnectionId);
                    reply="脚本商店数据库暂不可用，本次交易未确认；请用 #stall list 核对。"; refresh=false;
                }
                string projectionKeyR1260=Cn110EconomicWireReplayR130.Resolve(account,character,"script-shop-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1260=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1260=ScriptShopR122.PrepareProjectionR1260(projectionKeyR1260,account,character,createRequest.Title,projectionNowR1260);
                if(!projectionR1260.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1260=projectionR1260.Stage;
                if(projectionStageR1260<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=ScriptShopR122.AdvanceProjectionR1260(projectionKeyR1260,account,character,1,projectionNowR1260); }
                if(refresh && projectionStageR1260<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 script shop inventory",ct); } if(!c.Session.Owns(owner)) return; await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=ScriptShopR122.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260); }
                else if(projectionStageR1260<2) projectionStageR1260=ScriptShopR122.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260);
                if(projectionStageR1260<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; ScriptShopR122.AdvanceProjectionR1260(projectionKeyR1260,account,character,3,projectionNowR1260); }
                return;
            }
            if (ItemLockR129 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110ItemLockOrderR129.Parse(createRequest.Title) is { } itemLockR129)
            {
                var owner=c.Session.ReadIdentity();
                if(owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=ItemLockR129.Execute(player,itemLockR129); }
                catch(Exception ex) when(ex is InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
                { reply="物品锁定未提交或物品身份已变化；可用相同请求号重试。"; refresh=false; }
                string projectionKeyR1280=Cn110EconomicWireReplayR130.Resolve(account,character,"item-lock-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1280=DateTimeOffset.UtcNow.ToUnixTimeSeconds(); var projectionR1280=ItemLockR129.PrepareProjectionR1280(projectionKeyR1280,account,character,createRequest.Title,projectionNowR1280);
                if(!projectionR1280.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1280=projectionR1280.Stage;
                if(projectionStageR1280<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1280=ItemLockR129.AdvanceProjectionR1280(projectionKeyR1280,account,character,1,projectionNowR1280); }
                if(refresh && projectionStageR1280<2) { if(Cn115Storage.IsStorage(itemLockR129.Space)) await ItemLockR129.RefreshAsync(c,player,itemLockR129.Space,ct); else foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 replayable item lock",ct); } if(!c.Session.Owns(owner)) return; projectionStageR1280=ItemLockR129.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280); }
                else if(projectionStageR1280<2) projectionStageR1280=ItemLockR129.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280);
                if(projectionStageR1280<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; ItemLockR129.AdvanceProjectionR1280(projectionKeyR1280,account,character,3,projectionNowR1280); }
                return;
            }
            if (VaultMoveR128 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110VaultMoveOrderR128.Parse(createRequest.Title) is { } vaultMoveR128)
            {
                var owner=c.Session.ReadIdentity();
                if(owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=VaultMoveR128.Execute(player,vaultMoveR128); }
                catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
                { reply="账号仓库移动未提交或状态已变化，请刷新；断线后可用相同请求号重试。"; refresh=false; }
                string projectionKeyR1280=Cn110EconomicWireReplayR130.Resolve(account,character,"vault-move-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1280=DateTimeOffset.UtcNow.ToUnixTimeSeconds(); var projectionR1280=VaultMoveR128.PrepareProjectionR1280(projectionKeyR1280,account,character,createRequest.Title,projectionNowR1280);
                if(!projectionR1280.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1280=projectionR1280.Stage;
                if(projectionStageR1280<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1280=VaultMoveR128.AdvanceProjectionR1280(projectionKeyR1280,account,character,1,projectionNowR1280); }
                if(refresh && projectionStageR1280<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 replayable vault inventory",ct); } if(!c.Session.Owns(owner)) return; await VaultMoveR128.RefreshAsync(c,player,ct); if(!c.Session.Owns(owner)) return; projectionStageR1280=VaultMoveR128.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280); }
                else if(projectionStageR1280<2) projectionStageR1280=VaultMoveR128.AdvanceProjectionR1280(projectionKeyR1280,account,character,2,projectionNowR1280);
                if(projectionStageR1280<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; VaultMoveR128.AdvanceProjectionR1280(projectionKeyR1280,account,character,3,projectionNowR1280); }
                return;
            }
            if (MarketBagR127 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110MarketBagOrderR127.Parse(createRequest.Title) is { } marketBagOrderR127)
            {
                var owner=c.Session.ReadIdentity();
                if(owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=MarketBagR127.Execute(account,character,marketBagOrderR127); }
                catch(Microsoft.Data.Sqlite.SqliteException) { reply="背包上架状态暂不可确认，请使用相同请求号重试。"; refresh=false; }
                string projectionKeyR1240=Cn110EconomicWireReplayR130.Resolve(account,character,"market-bag-projection",
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1240=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1240=MarketBagR127.PrepareProjectionR1240(projectionKeyR1240,account,character,createRequest.Title,projectionNowR1240);
                if(!projectionR1240.Accepted || !c.Session.Owns(owner)) return;
                int projectionStageR1240=projectionR1240.Stage;
                if(projectionStageR1240<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1240=MarketBagR127.AdvanceProjectionR1240(projectionKeyR1240,account,character,1,projectionNowR1240); }
                if(refresh && projectionStageR1240<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 market bag listing inventory",ct); } if(!c.Session.Owns(owner)) return; projectionStageR1240=MarketBagR127.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240); }
                else if(projectionStageR1240<2) projectionStageR1240=MarketBagR127.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240);
                if(projectionStageR1240<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; MarketBagR127.AdvanceProjectionR1240(projectionKeyR1240,account,character,3,projectionNowR1240); }
                return;
            }
            if (MaterialMarket != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                MaterialMarketOrderR30.Parse(createRequest.Title) is { } marketOrder)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply; bool refresh;
                try { (reply,refresh)=MaterialMarket.Execute(account,character,marketOrder); }
                catch (Microsoft.Data.Sqlite.SqliteException) { reply="拍卖数据库暂不可用，请查看挂单状态。"; refresh=false; }
                string projectionKeyR1240=Cn110EconomicWireReplayR130.Resolve(account,character,"material-market-projection",
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1240=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1240=MaterialMarket.PrepareProjectionR1240(projectionKeyR1240,account,character,createRequest.Title,projectionNowR1240);
                if(!projectionR1240.Accepted || !c.Session.Owns(owner)) return;
                int projectionStageR1240=projectionR1240.Stage;
                if(projectionStageR1240<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1240=MaterialMarket.AdvanceProjectionR1240(projectionKeyR1240,account,character,1,projectionNowR1240); }
                if(refresh && projectionStageR1240<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 material auction inventory",ct); } if(!c.Session.Owns(owner)) return; projectionStageR1240=MaterialMarket.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240); }
                else if(projectionStageR1240<2) projectionStageR1240=MaterialMarket.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240);
                if(projectionStageR1240<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; MaterialMarket.AdvanceProjectionR1240(projectionKeyR1240,account,character,3,projectionNowR1240); }
                return;
            }
            if (GuildWarehouseR152 != null && createRequest.Mode == 0 && createRequest.Action == 0 &&
                NoHumanParty(c) && Cn110GuildWarehouseOrderR152.Parse(createRequest.Title) is { } guildWarehouseOrderR152)
            {
                var owner=c.Session.ReadIdentity();
                if(owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                Cn110GuildWarehouseResultR152 result;
                try { result=GuildWarehouseR152.Execute(account,character,guildWarehouseOrderR152); }
                catch (Microsoft.Data.Sqlite.SqliteException ex)
                {
                    log.Write(ProtocolLogLevel.Warn,"GUILD-WAREHOUSE",ex.Message,c.ConnectionId);
                    result=new("公会仓库存档暂不可用；写操作未确认，请用相同请求号重试。",false);
                }
                string projectionKeyR1240=Cn110EconomicWireReplayR130.Resolve(account,character,"guild-warehouse-projection",
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1240=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1240=GuildWarehouseR152.PrepareProjectionR1240(projectionKeyR1240,account,character,createRequest.Title,projectionNowR1240);
                if(!projectionR1240.Accepted || !c.Session.Owns(owner)) return;
                int projectionStageR1240=projectionR1240.Stage;
                if(projectionStageR1240<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1240=GuildWarehouseR152.AdvanceProjectionR1240(projectionKeyR1240,account,character,1,projectionNowR1240); }
                if(result.RefreshInventory && projectionStageR1240<2) { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 guild warehouse inventory",ct); } if(!c.Session.Owns(owner)) return; projectionStageR1240=GuildWarehouseR152.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240); }
                else if(projectionStageR1240<2) projectionStageR1240=GuildWarehouseR152.AdvanceProjectionR1240(projectionKeyR1240,account,character,2,projectionNowR1240);
                if(projectionStageR1240<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(result.Notice),false,ct); if(!c.Session.Owns(owner)) return; GuildWarehouseR152.AdvanceProjectionR1240(projectionKeyR1240,account,character,3,projectionNowR1240); }
                return;
            }
            if (Guild != null && createRequest.Mode == 0 && createRequest.Action == 0 &&
                NoHumanParty(c) && Cn110GuildOrderR28.Parse(createRequest.Title) is { } guildOrder)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string reply=Guild.Execute(account,character,guildOrder);
                string projectionKeyR1260=Cn110EconomicWireReplayR130.Resolve(account,character,"guild-command-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1260=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1260=Guild.PrepareProjectionR1260(projectionKeyR1260,account,character,createRequest.Title,projectionNowR1260);
                if(!projectionR1260.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1260=projectionR1260.Stage;
                if(projectionStageR1260<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=Guild.AdvanceProjectionR1260(projectionKeyR1260,account,character,1,projectionNowR1260); }
                if(guildOrder.Verb=="found" && projectionStageR1260<2) { await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=Guild.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260); }
                else if(projectionStageR1260<2) projectionStageR1260=Guild.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260);
                if(projectionStageR1260<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(reply),false,ct); if(!c.Session.Owns(owner)) return; Guild.AdvanceProjectionR1260(projectionKeyR1260,account,character,3,projectionNowR1260); }
                if (inventory.GuildCombatBonus != null && c.Session.Owns(owner) &&
                    guildOrder.Verb is "found" or "ok" or "accept" or "apply" or "leave" or "kick" or "disband" or "hall" or "buff")
                {
                    await inventory.SyncGuildCombatBonusIfChangedAsync(c, player, ct);
                }
                return;
            }
            if (PlayTasks != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                PlayTaskCommandR28.Parse(createRequest.Title) is { } task)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string notice; bool goldChanged;
                try { (notice,goldChanged)=PlayTasks.Execute(account,character,task); }
                catch (Microsoft.Data.Sqlite.SqliteException) { notice="畅玩任务暂时无法读取。"; goldChanged=false; }
                string projectionKeyR1260=Cn110EconomicWireReplayR130.Resolve(account,character,"play-task-projection",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),createRequest.Title);
                long projectionNowR1260=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var projectionR1260=PlayTasks.PrepareProjectionR1260(projectionKeyR1260,account,character,createRequest.Title,projectionNowR1260);
                if(!projectionR1260.Accepted || !c.Session.Owns(owner)) return; int projectionStageR1260=projectionR1260.Stage;
                if(projectionStageR1260<1) { await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=PlayTasks.AdvanceProjectionR1260(projectionKeyR1260,account,character,1,projectionNowR1260); }
                if(goldChanged && projectionStageR1260<2) { if(task.Verb=="path-fast") { foreach(var bag in inventory.BuildBags(c,player)) { if(!c.Session.Owns(owner)) return; await c.Sink.SendAsync(bag,"CN115 radiant path materials",ct); } } else await inventory.SendGroundGoldAsync(c,player,ct); if(!c.Session.Owns(owner)) return; projectionStageR1260=PlayTasks.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260); }
                else if(projectionStageR1260<2) projectionStageR1260=PlayTasks.AdvanceProjectionR1260(projectionKeyR1260,account,character,2,projectionNowR1260);
                if(projectionStageR1260<3) { await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(notice),false,ct); if(!c.Session.Owns(owner)) return; PlayTasks.AdvanceProjectionR1260(projectionKeyR1260,account,character,3,projectionNowR1260); }
                return;
            }
            if (SocialReplayR125 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                Cn110SocialCommandR125.Parse(createRequest.Title) is { } socialReplay)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                string notice=await SocialReplayR125.Execute(c,socialReplay,ct);
                if (!c.Session.Owns(owner)) return;
                await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct);
                await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(notice),false,ct);
                return;
            }
            if (Friends != null && createRequest.Mode == 0 && createRequest.Action == 0 && NoHumanParty(c) &&
                Cn110FriendCommand.Parse(createRequest.Title) is { } friend)
            {
                var owner = c.Session.ReadIdentity();
                if (owner.Account != account || owner.Character != character || !c.Session.Owns(owner)) return;
                string notice = await Friends.Execute(c,friend,BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),ct);
                if (!c.Session.Owns(owner)) return;
                await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct);
                await Cn110ClientPreferences.SendAsync(c,owner,0,488,Cn110RaidWave3.Notice(notice),false,ct);
                return;
            }
            bool worldBossOrder = createRequest.Title.AsSpan().SequenceEqual("#boss"u8);
            if (worldBossOrder && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                RosterFatigue!=null && SpecialAdmissionTown?.WorldBossDungeon(c,player,RosterFatigue.CalendarDate()) is int target)
            {
                var owner=c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct);
                if (c.Session.Owns(owner)) await Cn110ClientPreferences.SendAsync(c,owner,0,488,
                    Cn110RaidWave3.Notice($"今日感染地招募目标副本号 {target}。各频道同日一致，每天零点重新选定。" +
                    (WorldBossResultR192?.Invoke(account, character) is { Length: > 0 } result ? " " + result : "")),false,ct);
                return;
            }
            if (MineR33 != null && createRequest.Mode==0 && createRequest.Action==0 && NoHumanParty(c) &&
                SpecialAdmissionTown?.MineRecruitment(c,player,null)==true &&
                Cn110MineBattleR33.Parse(createRequest.Title) is { } mineCommand)
            {
                if (recruitmentOwner.Account!=account || recruitmentOwner.Character!=character || !c.Session.Owns(recruitmentOwner)) return;
                await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct);
                if (!c.Session.Owns(recruitmentOwner)) return;
                string reply=await MineR33(c,player,mineCommand.Tier,mineCommand.Start,ct);
                if (c.Session.Owns(recruitmentOwner)) await Send(c,0,488,Cn110RaidWave3.Notice(reply),ct);
                return;
            }
            bool mineOrder = Cn110MineRelayR29.IsOrder(createRequest.Title);
            if (mineOrder && createRequest.Mode == 0 && createRequest.Action == 0 && NoHumanParty(c) &&
                SpecialAdmissionTown?.MineRecruitment(c,player,null)==true)
            {
                var owner = c.Session.ReadIdentity();
                if (owner.Account!=account || owner.Character!=character || !c.Session.Owns(owner)) return;
                var result=SpecialAdmissionTown.SpecialAdmission!.CheckMine(createRequest.Title,player,id=>characters.Find(account,id));
                await Send(c,1,OpCode,LegionCommandCn115.Failure(options.FailureCode),ct);
                if (c.Session.Owns(owner)) await Cn110ClientPreferences.SendAsync(c,owner,0,488,
                    Cn110RaidWave3.Notice(result.Notice+(result.Accepted?" 在铁矿专用建队时使用相同标题。":"")),false,ct);
                return;
            }
            refreshNightmare = createRequest.Mode!=0 && createRequest.Selection!=0 &&
                SpecialAdmissionTown?.IsNightmareTarget(c,createRequest.Selection)==true;
            ValidateCreate?.Invoke(c, createRequest);
            if (createRequest.Mode != 0 && createRequest.Selection != 0)
            {
                channelRefusal = SpecialAdmissionTown?.AdmissionRefusal(c, player, createRequest.Capacity, createRequest.Selection);
                if (channelRefusal != null) throw new InvalidDataException(channelRefusal);
                if (worldBossOrder && RosterFatigue!=null &&
                    SpecialAdmissionTown?.WorldBossDungeon(c,player,RosterFatigue.CalendarDate(),createRequest.Selection) is int active &&
                    createRequest.Selection!=(uint)active)
                {
                    channelRefusal=$"当日感染地招募目标为 {active}，请重新选择。";
                    throw new InvalidDataException(channelRefusal);
                }
                if (mineOrder && SpecialAdmissionTown?.MineRecruitment(c,player,createRequest.Selection)==true)
                {
                    if (createRequest.Capacity!=1)
                    {
                        channelRefusal="同账号接力请使用单人招募，其他角色在编队标题中登记。";
                        throw new InvalidDataException(channelRefusal);
                    }
                    var result=SpecialAdmissionTown.SpecialAdmission!.CheckMine(createRequest.Title,player,id=>characters.Find(account,id));
                    if (!result.Accepted)
                    {
                        channelRefusal=result.Notice;
                        throw new InvalidDataException(channelRefusal);
                    }
                    mineNotice=result.Notice;
                }
            }
            if (createRequest.Mode == AzureMainCn115.PartyMode && AzureRecruitment != null)
            {
                azure = AzureRecruitment.Check(createRequest, c.QuestTownId ?? player.TownId,
                    c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player,
                    inventory.Fame(player), RosterFatigue?.Clock.GetUtcNow() ?? DateTimeOffset.UtcNow);
                if (azure.Refusal != null) throw new InvalidDataException(azure.Refusal);
            }
			if (((object)LegionPartyCn115.Find(createRequest.Mode) != null || createRequest.Mode == 12 || createRequest.Mode == 21 || Conquest115Cn115.IsConquest115Party(createRequest.Mode, c.QuestTownId ?? player.TownId, createRequest.Selection)) && createRequest.Capacity > 4)
			{
				throw new InvalidDataException("Legion parties have at most four members");
			}
			PartyCn115.EncodeRoster(1, c.Cn115ServerNo, c.Cn115ChannelNo, createRequest, new _003C_003Ez__ReadOnlySingleElementList<PartyCn115.Member>(new PartyCn115.Member(0, checked((ushort)character), member)), 0, info, tail, default, 0, default);
			parties.RemoveStaleRecruitments();
			// If the player only has an in-town Mode-0 AI companion HUD party, cleanly retire that
			// wrapper before creating a Legion / TotalWar / Meister / Seon / Special-Mode (or fresh) party,
			// preserving the account's AI companion selection so companions still deploy in combat!
			if (createRequest.Action == 0 &&
				parties.Find(c) is { RunId: null, Closing: false, Options.Mode: 0 } existingCompanion &&
				Cn115PartyDirectory.IsCompanionOnlyParty(existingCompanion))
			{
				parties.Leave(c);
				c.CompanionTownPartySuspended = false;
				byte[] disband = new byte[16];
				PartyCn115.EncodeDisband(existingCompanion.Id, existingCompanion.Server, existingCompanion.Channel).CopyTo(disband, 0);
				await Send(c, 0, PartyCn115.Roster, disband, ct);
				log.Write(ProtocolLogLevel.Info, "PARTY", $"Retired companion-only town party id={existingCompanion.Id} before C12 mode={createRequest.Mode}", c.ConnectionId);
			}
			if (createRequest.Action == 0 && BeforeCastleCreate != null)
				await BeforeCastleCreate(c, ct);
			party = parties.CreateOrUpdate(c, createRequest, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array2);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", "C12 rejected: " + ex.Message, c.ConnectionId);
			channelRefusal ??= ex.Message switch
			{
				"Another group owns this character" => IsOtherGroup?.Invoke(account, character) == true
					? "建队失败：角色仍在攻坚队招募中或未结算攻坚队内，请先开始攻坚或退出原队伍。"
					: "建队失败：角色仍在其他队伍或攻坚队中，请先退出原队伍。",
				"Character or account already has a party" =>
					"建队失败：当前角色或同账号已有未退出的队伍或未结算副本，请先退出原队伍或完成结算。",
				"Party recruitment requires town" =>
					"建队失败：请在城镇内创建队伍。",
				_ => Cn115LegionPreparation.EntryRefusal(ex.Message)
					?? (ex.Message.Any(ch => ch is >= '\u4e00' and <= '\u9fff') ? ex.Message : null)
			};
			array = LegionCommandCn115.Failure(options.FailureCode);
		}
		if (array != null)
		{
			await Send(c, 1, OpCode, array, ct);
            if (refreshNightmare) await RefreshNightmareIdentity();
            if ((channelRefusal ?? azure?.Refusal) is { } reason && c.Session.Owns(recruitmentOwner))
                await Send(c, 0, 488, Cn110RaidWave3.Notice(reason), ct);
			return;
		}
		if (refreshNightmare)
        {
            await RefreshNightmareIdentity();
            if (!c.Session.Owns(recruitmentOwner)) return;
        }
        await PublishAsync(party, ct);
		await Send(c, 1, OpCode, new byte[1] { 1 }, ct);
        if (mineNotice!=null && c.Session.Owns(recruitmentOwner))
            await Cn110ClientPreferences.SendAsync(c,recruitmentOwner,0,488,Cn110RaidWave3.Notice(mineNotice),false,ct);
        if (azure != null)
            await Send(c, 0, 488, Cn110RaidWave3.Notice(AzureRecruitment!.Describe(azure)), ct);
	}

	private bool NoHumanParty(GameConnectionState c) =>
		parties.Find(c) is not { } existing || Cn115PartyDirectory.IsCompanionOnlyParty(existing);

	private sealed record PartyListEntry(long SettingsRevision, long Leader, string RosterKey, byte Server, byte Channel);

	private sealed class PartyListViewerState(LogicalSession.IdentityStamp identity, byte server, byte channel)
	{
		public LogicalSession.IdentityStamp Identity { get; } = identity;
		public byte Server { get; } = server;
		public byte Channel { get; } = channel;
		public Dictionary<ushort, PartyListEntry> Sent { get; } = new();
	}

	private readonly SemaphoreSlim partyListGate = new(1, 1);

	private readonly Dictionary<long, PartyListViewerState> partyListViewers = new();

	private byte[] BuildRosterBody(Cn115PartyDirectory.Snapshot party)
	{
		PartyCn115.Member[] members = party.Members.Select((Cn115PartyDirectory.Member m) => new PartyCn115.Member(m.Seat, checked((ushort)m.Character), member)).ToArray();
		byte seat = party.Members.Single((Cn115PartyDirectory.Member m) => m.Character == party.Leader).Seat;
		LegionPartyCn115.Registration registration = LegionPartyCn115.Find(party.Options.Mode);
		uint leaderTown = party.Members.FirstOrDefault(m => m.Character == party.Leader)?.Connection?.QuestTownId ?? 0u;
		bool isConquest115 = Conquest115Cn115.IsConquest115Party(party.Options.Mode, leaderTown, party.Options.Selection);
		byte[] array;
		if (isConquest115)
		{
			array = Conquest115Counters?.Invoke(party) ?? Conquest115Cn115.EncodePartyCounters(Array.Empty<Conquest115Cn115.PartyCounter>());
		}
		else if (party.Options.Mode != 21)
		{
			array = (((object)registration == null) ? Array.Empty<byte>() : (LegionCounters?.Invoke(party) ?? LegionPartyCn115.EncodeCounters(0, Array.Empty<LegionPartyCn115.Counter>())));
		}
		else
		{
			array = AsrahanPreCounters?.Invoke(party) ?? AsrahanPreCn115.PartyCounters(Array.Empty<byte>());
		}
		byte route = isConquest115
			? Conquest115Cn115.PartyRouteFor(party.Options.Mode)
			: (byte)(party.Options.Mode == AzureMainCn115.PartyMode && AzureRecruitment != null ? AzureMainCn115.PartyRoute : party.Options.Mode == 21 ? 38 : (registration?.Route ?? 0));
		byte[] body = PartyCn115.EncodeRoster(party.Id, party.Server, party.Channel, party.Options, members, seat, info, tail, default, route, array);
		return Cn110PartyRosterFatigue.FromMembers(body, array.Length, RosterFatigue, party.Members.OrderBy(m => m.Seat).Select(m => (m.Account, m.Character)));
	}

	private (byte[] Body, string Summary)? BuildUdpEndpointsBody(Cn115PartyDirectory.Snapshot party, Cn115PartyDirectory.Member recipient)
	{
		if (party.Members.Length < 2)
		{
			return null;
		}
		List<PartyCn115.UdpEndpoint> endpoints = new(party.Members.Length - 1);
		bool companionOnly = Cn115PartyDirectory.IsCompanionOnlyParty(party);
		foreach (Cn115PartyDirectory.Member member in party.Members.OrderBy(m => m.Seat))
		{
			if (member.Character == recipient.Character || member.Character is not (> 0 and <= ushort.MaxValue))
			{
				continue;
			}
			if (member.Connection == null)
			{
				if (companionOnly)
				{
					// Populate local AI companion endpoint on loopback so dungeon gate checks pass cleanly.
					ulong compSessionKey = 0xA100_0000_0000_0000UL | (ulong)(uint)member.Character;
					ushort safePort = recipient.Connection?.PeerUdpPort is ushort p && p > 0 ? p : (ushort)2311;
					endpoints.Add(new PartyCn115.UdpEndpoint(
						(ushort)member.Character,
						System.Net.IPAddress.Loopback,
						System.Net.IPAddress.Loopback,
						Port: safePort,
						SessionKey: compSessionKey,
						NatType: 0,
						Mtu: DefaultUdpMtu));
				}
				continue;
			}
			System.Net.IPAddress? rawAddress = member.Connection.PeerAddress ?? member.Connection.PeerPublicAddress ?? member.Connection.PeerLocalAddress;
			if (rawAddress == null)
			{
				continue;
			}
			System.Net.IPAddress ipv4 = rawAddress.IsIPv4MappedToIPv6 ? rawAddress.MapToIPv4() : rawAddress;
			if (ipv4.AddressFamily != AddressFamily.InterNetwork || ipv4.Equals(System.Net.IPAddress.Any))
			{
				continue;
			}
			ushort port = member.Connection.PeerUdpPort ?? DefaultUdpPort;
			if (port == 0)
			{
				continue;
			}
			byte natType = member.Connection.PeerNatType;
			uint? rawMtu = member.Connection.PeerUdpMtu;
			uint mtu = rawMtu is uint reported ? Math.Max(reported, MinPartyUdpMtu) : DefaultUdpMtu;
			ulong sessionKey = member.Connection.RelaySessionKey;
			endpoints.Add(new PartyCn115.UdpEndpoint((ushort)member.Character, ipv4, ipv4, port, SessionKey: sessionKey, NatType: natType, Mtu: mtu));
		}
		if (endpoints.Count == 0)
		{
			return null;
		}
		string summary = string.Join(",", endpoints.Select(e => $"{e.Actor}:{e.Port}(nat={e.NatType},mtu={e.Mtu})"));
		return (PartyCn115.EncodeUserUdpEndpoints(endpoints), summary);
	}

	public async Task PublishAsync(Cn115PartyDirectory.Snapshot party, CancellationToken ct)
	{
		if (party.Closing)
		{
			return;
		}
		bool CurrentRecruitmentRoster() => !Cn115PartyDirectory.SupportsRecruitment(party.Options.Mode) || party.RunId != null ||
			parties.IsCurrentRecruitment(party);
		if (!CurrentRecruitmentRoster()) return;

		RelayUpdate? relay = PrepareRelay(party);
		bool StillCurrent() => CurrentRecruitmentRoster() && (relay == null || CurrentRelayRoster(party, relay));
		byte[] body = BuildRosterBody(party);
		Cn115PartyDirectory.Member[] members2 = party.Members;
		Exception? recipientFailure = null;
		foreach (Cn115PartyDirectory.Member recipient in members2)
		{
			if (relay != null && !relay.Online.Members.Contains(recipient)) continue;
			if (recipient.Connection == null || recipient.Connection.Disconnected.IsCancellationRequested || recipient.Connection.Session.AccountId != recipient.Account || recipient.Connection.Session.SelectedCharacterId != recipient.Character)
			{
				continue;
			}
			try
			{
				List<CharacterRecord>? companionStatsRefresh = null;
				List<byte[]>? visitorStats = null;
				bool isCompanionOnly = Cn115PartyDirectory.IsCompanionOnlyParty(party);
				foreach (Cn115PartyDirectory.Member item in party.Members.Where((Cn115PartyDirectory.Member m) => m.Character != recipient.Character))
				{
					if (!StillCurrent()) return;
					if (item.TownBot is { } bot)
					{
						byte[][] frames = inventory.BuildTownBotFrames(recipient.Connection, bot);
						(visitorStats ??= new()).Add(frames[1]);
						foreach (byte[] frame in frames)
						{
							if (!StillCurrent()) return;
							await recipient.Connection.Sink.SendAsync(frame, "CN115 town companion identity and stats", ct);
						}
						continue;
					}
					CharacterRecord character = characters.Find(item.Account, item.Character) ?? throw new InvalidDataException("Party member disappeared");
					await recipient.Connection.Sink.SendAsync(inventory.BuildAppearance(recipient.Connection, character), "CN115 party member identity", ct);
					if (!StillCurrent()) return;
					if (inventory.CanBuildStats)
					{
						await recipient.Connection.Sink.SendAsync(inventory.BuildStats(recipient.Connection, character), "CN115 party member stats", ct);
						if (isCompanionOnly)
						{
							(companionStatsRefresh ??= new List<CharacterRecord>()).Add(character);
						}
					}
				}
				if (!StillCurrent()) return;
				if ((relay == null ? BuildUdpEndpointsBody(party, recipient) : RelayEndpoints(relay, recipient)) is { } udp)
				{
					await Send(recipient.Connection, 0, PartyCn115.UserUdpIpPort, udp.Body, ct);
					log.Write(ProtocolLogLevel.Info, "PARTY-UDP", $"Sent N11 party={party.Id} endpoints=[{udp.Summary}]", recipient.Connection.ConnectionId);
				}
				if (!StillCurrent()) return;
				await Send(recipient.Connection, 0, 9, body, ct);
				if (relay?.Rates != null && StillCurrent())
					await Send(recipient.Connection, 0, 153, relay.Rates, ct);
				if (relay?.Failed == true && StillCurrent())
					await Send(recipient.Connection, 0, 488, Cn110RaidWave3.Notice("组队中继暂不可用，请稍后重新组队。"), ct);
				if (isCompanionOnly)
				{
					byte[] connected = Cn115PartyDirectory.BuildCompanionConnectedNotice(party);
					await Send(recipient.Connection, 0, 2373, connected, ct);
					log.Write(ProtocolLogLevel.Info, "PARTY-CHECK", $"N2373 (companion-ready) party={party.Id} body={Convert.ToHexString(connected)}", recipient.Connection.ConnectionId);
					if (visitorStats != null)
					{
						foreach (byte[] stats in visitorStats)
						{
							if (!StillCurrent()) return;
							await recipient.Connection.Sink.SendAsync(stats, "CN115 town companion HUD stats", ct);
						}
					}
					if (companionStatsRefresh != null)
					{
						foreach (CharacterRecord companion in companionStatsRefresh)
						{
							if (!StillCurrent()) return;
							await recipient.Connection.Sink.SendAsync(inventory.BuildStats(recipient.Connection, companion), "CN115 companion party HUD stats", ct);
						}
					}
				}
			}
			catch (IOException ex)
			{
				recipientFailure ??= ex;
				log.Write(ProtocolLogLevel.Warn, "PARTY", "Roster recipient deferred after write failure: " + ex.Message, recipient.Connection.ConnectionId);
			}
			catch (OperationCanceledException ex) when (Cn110PartyRosterFanoutR86.IsDisconnectedRecipient(ex, recipient.Connection, ct))
			{
				recipientFailure ??= ex;
				log.Write(ProtocolLogLevel.Warn, "PARTY", "Roster recipient deferred after disconnect: " + ex.Message, recipient.Connection.ConnectionId);
			}
		}
		if (recipientFailure != null)
		{
			RetainOrdinaryRosterRetry(party, recipientFailure);
			throw Cn110PartyRosterFanoutR86.DeferredFailure(recipientFailure);
		}
		await ReconcilePartyInfoListAsync(ct);
	}

	public async Task ReconcilePartyInfoListAsync(CancellationToken ct)
	{
		Cn115TownPresence? presence = TownPresence;
		if (presence == null)
		{
			return;
		}
		await partyListGate.WaitAsync(ct).ConfigureAwait(false);
		try
		{
			IReadOnlyList<GameConnectionState> viewers = presence.GetActiveTownConnections();
			HashSet<long> activeIds = viewers.Select(v => v.ConnectionId).ToHashSet();
			foreach (long staleId in partyListViewers.Keys.Where(id => !activeIds.Contains(id)).ToArray())
			{
				partyListViewers.Remove(staleId);
			}
			if (viewers.Count == 0)
			{
				return;
			}
			Dictionary<(byte Server, byte Channel), Cn115PartyDirectory.Snapshot[]> byChannel = new();
			Dictionary<(byte Server, byte Channel, ushort PartyId), byte[]> encodedCache = new();
			foreach (GameConnectionState viewer in viewers)
			{
				var viewerStamp = viewer.Session.ReadIdentity();
				if (viewerStamp.Account is not long viewerAccount || viewerStamp.Character is not long viewerChar || !viewer.Session.Owns(viewerStamp))
				{
					continue;
				}
				byte server = viewer.Cn115ServerNo;
				byte channel = viewer.Cn115ChannelNo;
				if (!byChannel.TryGetValue((server, channel), out Cn115PartyDirectory.Snapshot[]? recruiting))
				{
					recruiting = parties.Recruiting(server, channel);
					byChannel[(server, channel)] = recruiting;
				}
				if (!partyListViewers.TryGetValue(viewer.ConnectionId, out PartyListViewerState? state)
					|| state.Identity != viewerStamp || state.Server != server || state.Channel != channel)
				{
					state = new PartyListViewerState(viewerStamp, server, channel);
					partyListViewers[viewer.ConnectionId] = state;
				}
				Dictionary<ushort, Cn115PartyDirectory.Snapshot> activeMap = recruiting.ToDictionary(p => p.Id);
				foreach (var sentEntry in state.Sent.ToArray())
				{
					if (activeMap.TryGetValue(sentEntry.Key, out Cn115PartyDirectory.Snapshot? stillActive))
					{
						if (stillActive.Members.Any(m => m.Account == viewerAccount && m.Character == viewerChar))
						{
							state.Sent.Remove(sentEntry.Key);
						}
						continue;
					}
					if (!CurrentListViewer(viewer, viewerStamp, server, channel))
					{
						break;
					}
					byte[] disband = PartyCn115.EncodeDisband(sentEntry.Key, sentEntry.Value.Server, sentEntry.Value.Channel);
					if (await TrySendPartyListFrameAsync(viewer, PartyCn115.InfoList, disband, ct).ConfigureAwait(false))
					{
						state.Sent.Remove(sentEntry.Key);
					}
				}
				foreach (Cn115PartyDirectory.Snapshot party in recruiting)
				{
					if (party.Members.Any(m => m.Account == viewerAccount && m.Character == viewerChar))
					{
						state.Sent.Remove(party.Id);
						continue;
					}
					string rosterKey = string.Join(",", party.Members.OrderBy(m => m.Seat).Select(m => $"{m.Seat}:{m.Character}"));
					PartyListEntry desired = new(party.SettingsRevision, party.Leader, rosterKey, party.Server, party.Channel);
					if (state.Sent.TryGetValue(party.Id, out PartyListEntry? previous) && previous == desired)
					{
						continue;
					}
					if (!CurrentListViewer(viewer, viewerStamp, server, channel))
					{
						break;
					}
					if (!parties.IsCurrentRecruitment(party))
					{
						continue;
					}
					bool identityOk = true;
					foreach (Cn115PartyDirectory.Member item in party.Members.Where(m => m.Character != viewerChar))
					{
						if (!CurrentListViewer(viewer, viewerStamp, server, channel) || !parties.IsCurrentRecruitment(party))
						{
							identityOk = false;
							break;
						}
						if (characters.Find(item.Account, item.Character) is CharacterRecord memberChar)
						{
							byte[] appearance = inventory.BuildAppearance(viewer, memberChar);
							if (!await TrySendTownPeerFrameAsync(viewer, appearance, "CN115 party list member identity", ct).ConfigureAwait(false))
							{
								identityOk = false;
								break;
							}
						}
					}
					if (!identityOk || !CurrentListViewer(viewer, viewerStamp, server, channel) || !parties.IsCurrentRecruitment(party))
					{
						continue;
					}
					var cacheKey = (server, channel, party.Id);
					if (!encodedCache.TryGetValue(cacheKey, out byte[]? body))
					{
						try
						{
							body = BuildRosterBody(party);
							encodedCache[cacheKey] = body;
						}
						catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
						{
							log.Write(ProtocolLogLevel.Warn, "PARTY", "N2407 encode skipped: " + ex.Message, viewer.ConnectionId);
							continue;
						}
					}
					if (await TrySendPartyListFrameAsync(viewer, PartyCn115.InfoList, body, ct).ConfigureAwait(false))
					{
						state.Sent[party.Id] = desired;
					}
				}
			}
		}
		finally
		{
			partyListGate.Release();
		}
	}

	private static bool CurrentListViewer(GameConnectionState viewer, LogicalSession.IdentityStamp expected, byte server, byte channel)
	{
		return !viewer.Disconnected.IsCancellationRequested && !viewer.StreamBroken
			&& viewer.Cn115KeyMaterial is { Length: 334 }
			&& viewer.Session.State == SessionState.CharacterSelected
			&& viewer.Session.Owns(expected)
			&& viewer.Cn115ServerNo == server && viewer.Cn115ChannelNo == channel
			&& viewer.QuestAdventure == null && !viewer.QuestDungeonMenu && viewer.QuestTownId.HasValue
			&& (!viewer.SceneEntrySent || viewer.TutorialReturnSent);
	}

	private async Task<bool> TrySendPartyListFrameAsync(GameConnectionState viewer, ushort op, byte[] body, CancellationToken ct)
	{
		if (viewer.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			return false;
		}
		byte[] padded = new byte[(body.Length + 15) / 16 * 16];
		body.CopyTo(padded, 0);
		byte[] frame = GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(keys, op, padded, encrypt: true));
		return await TrySendTownPeerFrameAsync(viewer, frame, $"CN115 party list N{op}", ct).ConfigureAwait(false);
	}

	private async Task<bool> TrySendTownPeerFrameAsync(GameConnectionState viewer, byte[] frame, string description, CancellationToken ct)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, viewer.Disconnected);
		timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
		try
		{
			await viewer.SendTownPeerAsync(frame, description, timeout.Token).ConfigureAwait(false);
			return true;
		}
		catch (Exception error) when (error is IOException or SocketException
			|| (error is ObjectDisposedException && viewer.Disconnected.IsCancellationRequested)
			|| (error is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "PARTY", "N2407 viewer delivery skipped: " + error.Message, viewer.ConnectionId);
			return false;
		}
	}

	public async Task ReconcileAsync(CancellationToken ct)
	{
        await ReconcileModerationR123Async(ct);
		await ReconcileOrdinaryRosterAsync(ct);
		await ReconcilePeerRelayAsync(ct);
		await ReconcilePartyInfoListAsync(ct);
	}

	internal static Task Send(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
	{
		int block = category == 0 && op == 153 && body.Length <= 8 ? 8 : 16;
		byte[] array = new byte[(body.Length + block - 1) / block * block];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, array, encrypt: true)), $"CN115 party {(char)((category == 0) ? 78 : 83)}{op}", ct);
	}
}
