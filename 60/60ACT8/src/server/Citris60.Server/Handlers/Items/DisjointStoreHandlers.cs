namespace Citris60.Server;

/// <summary>
/// 副职业分解师摆摊开设、进入与关闭分解商店处理器（支持多人区域可见广播 NOTI 220、跨玩家进入及收摊广播 NOTI 231-&gt;230）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool closeDisjointShop()
    {
        bool wasOpen = character.disjointShop.Open;
        character.disjointShop = new DisjointShopState();
        bool closedInRegistry = services.DisjointShops.Close(services, character.actorConnection, notifyOwnerQueue: false);
        if (!wasOpen && !closedInRegistry)
            return true;

        WireFrame notice = DisjointShops.BuildCloseNotice(character.selectedActorId);
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);
        return TcpServer.SendAll(client, bytes);
    }

    // 60ACT8 客户端：架设=251 / 进入=258 / 关闭=259（内部枚举 253/260/261），回包须回显客户端原号 replyProtocolId。
    internal DispatchResult Handle_DISJOINT_STORE(WireFrame frame, ushort replyProtocolId = 0)
    {
        var command = (ClientCommand)frame.ProtocolId;
        ushort echoId = replyProtocolId != 0 ? replyProtocolId : frame.ProtocolId;
        if (command == ClientCommand.CLOSE_DISJOINT_STORE)
        {
            if (!RequestPackets.ExpertRequestLength(frame.Body, 0))
                return DispatchResult.Continue;
            return closeDisjointShop() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        byte error = 19;
        byte replyMachineLevel = 0;
        uint replyFee = 0;
        uint replyEndurance = 0;
        bool broadcastOpened = false;

        bool sessionValid = character.selectedCharacterValid &&
                            character.characterLease is { IsActive: true } lease &&
                            lease.CharacterId == character.selectedCharacter.CharacterId &&
                            character.areaInitialized &&
                            character.dungeon.activeDungeonId == 0 &&
                            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter);

        CharacterRecord current = character.selectedCharacter;
        if (sessionValid && services.DisjointShop.Valid)
        {
            if (command == ClientCommand.CREATE_DISJOINT_STORE)
            {
                if (current.ExpertJob == 3 &&
                    RequestPackets.ReadDisjointStoreRequest(frame.Body, out DisjointStoreRequest request))
                {
                    bool positionValid = services.Pvf is not null &&
                                         PvfScriptHelpers.FindListPath(
                                             services.Pvf.ReadText("town/town.lst"),
                                             current.Town,
                                             out string townPath) &&
                                         DisjointShopRuleHelpers.DisjointShopAreaMap(
                                             services.Pvf.ReadText("town/" + PvfScriptHelpers.LowerPath(townPath)),
                                             current.Area,
                                             out string mapPath) &&
                                         DisjointShopRuleHelpers.DisjointShopPosition(
                                             services.Pvf.ReadText("map/" + PvfScriptHelpers.LowerPath(mapPath)),
                                             request.X,
                                             request.Y);

                    if (character.disjointShop.Open)
                    {
                        error = 190;
                    }
                    else if (!positionValid)
                    {
                        error = 190;
                    }
                    else if (request.Fee > services.DisjointShop.FeeLimit)
                    {
                        error = 10;
                    }
                    else if (current.ExpertEndurance == 0)
                    {
                        error = 22;
                    }
                    else if (current.ExpertMachineLevel != 0 &&
                             current.ExpertMachineLevel <= byte.MaxValue &&
                             services.Characters.UpdateArea(
                                 current.CharacterId,
                                 current.Town,
                                 current.Area,
                                 request.X,
                                 request.Y,
                                 current.Direction))
                    {
                        DisjointShopState shop = character.disjointShop;
                        shop.Open = true;
                        shop.Fee = request.Fee;
                        shop.Title = request.Title;
                        shop.TitleBytes = request.TitleBytes;
                        shop.Town = current.Town;
                        shop.Area = current.Area;
                        shop.X = request.X;
                        shop.Y = request.Y;
                        character.disjointApproaching = Math.Abs((int)current.X - request.X) > 24 ||
                                                        Math.Abs((int)current.Y - request.Y) > 24;
                        character.disjointApproachDeadline = TickMs() + 10_000UL;
                        character.selectedCharacter.X = request.X;
                        character.selectedCharacter.Y = request.Y;
                        broadcastOpened = true;
                        error = 0;
                    }
                }
            }
            else if (command == ClientCommand.ENTER_DISJOINT_STORE && RequestPackets.ExpertRequestLength(frame.Body, 2))
            {
                ushort targetActor = RequestPackets.ExpertRequestWord(frame.Body, 0);
                if (targetActor == character.selectedActorId)
                {
                    DisjointShopState shop = character.disjointShop;
                    if (current.ExpertJob == 3 &&
                        shop.Open &&
                        shop.Town == current.Town &&
                        shop.Area == current.Area &&
                        current.ExpertEndurance != 0 &&
                        current.ExpertMachineLevel != 0 &&
                        current.ExpertMachineLevel <= byte.MaxValue)
                    {
                        replyMachineLevel = (byte)current.ExpertMachineLevel;
                        replyFee = shop.Fee;
                        replyEndurance = current.ExpertEndurance;
                        error = 0;
                    }
                }
                else if (services.DisjointShops.TryGetLiveShop(services, character.actorConnection, targetActor, out DisjointShops.ShopEntry remoteShop) &&
                         services.Characters.Get(remoteShop.OwnerAccountId, remoteShop.OwnerSlot, out CharacterRecord seller) &&
                         seller.CharacterId == remoteShop.OwnerCharacterId &&
                         seller.ExpertJob == 3 &&
                         seller.ExpertEndurance != 0 &&
                         seller.ExpertMachineLevel != 0 &&
                         seller.ExpertMachineLevel <= byte.MaxValue)
                {
                    replyMachineLevel = (byte)seller.ExpertMachineLevel;
                    replyFee = remoteShop.Fee;
                    replyEndurance = seller.ExpertEndurance;
                    error = 0;
                }
            }
        }

        var body = new ByteBuffer(12);
        body.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            body.U8(error);
        }
        else if (command == ClientCommand.ENTER_DISJOINT_STORE)
        {
            body.U8(replyMachineLevel);
            body.U32(replyFee);
            body.U32(replyEndurance);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = echoId,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (broadcastOpened)
        {
            DisjointShopState shop = character.disjointShop;
            services.DisjointShops.Open(
                services,
                character.actorConnection,
                accountId,
                character.selectedCharacter,
                shop.Fee,
                shop.Title,
                shop.TitleBytes,
                shop.X,
                shop.Y);
        }

        DnfLog.Info(
            "server",
            $"Citris disjoint store character={current.CharacterId} command={frame.ProtocolId} echo={echoId} open={(character.disjointShop.Open ? 1u : 0u)} fee={character.disjointShop.Fee} error={error}");

        return DispatchResult.Continue;
    }
}
