using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAvatarCompoundModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<byte,uint,IEnumerable<uint>> prepare)
    {
        BodyProbes.Register(99,new ParseBodyProbe(body=>LocalAvatarCompoundPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,99),new Handler(prepare));
    }
    internal static ValueTask NoticeAsync(RouteContext context,WirePacket packet,CancellationToken token,string? reason)
    {
        string hint=reason switch
        {
            "Compound avatar is locked"=>"选中的装扮已锁定。",
            "Compound avatar has expired"=>"装扮已过期。",
            "Compound material grade or permission is invalid"=>"材料必须是本职业可合成的普通或高级装扮。",
            "Compound requires two different avatars of the same part"=>"两件装扮的部位必须相同。",
            "Compound avatar lifetimes cannot be mixed"=>"有期限和永久装扮不能混合合成。",
            "Compound lifetime exceeds the native deadline"=>"两件装扮的剩余时间之和超出可保存范围。",
            "Compound output is not in the native selectable styles"=>"请选择本职业、同部位的高级款式或随机款式。",
            "Compound output ability or job is unavailable"=>"该款式不能选择这个属性。",
            "Avatar craft source is absent" or "Absolute compound source is absent"=>"请将合成器或次元玄晶放入背包后重选。",
            "Avatar craft source is invalid"=>"请核对合成器或次元玄晶的类型、职业和等级限制。",
            "Avatar craft source is locked"=>"合成器或次元玄晶已锁定。",
            "Avatar craft source has expired"=>"合成器或次元玄晶已过期。",
            "Avatar craft source quantity is insufficient"=>"合成器或次元玄晶数量不足。",
            "Avatar craft material changed"=>"材料已变化，请重新选择装扮。",
            "Avatar craft material is sealed"=>"请先解除装扮封装。",
            "Avatar craft material is not permitted"=>"请选择本职业可用于合成的装扮。",
            "Avatar craft material duration is invalid" or "Avatar craft requires permanent material"=>"请使用符合条件的永久装扮。",
            "Avatar craft requires normal material"=>"该合成器需要普通装扮。",
            "Avatar craft requires advanced material"=>"该合成需要高级装扮。",
            "Avatar craft requires rare material"=>"请选择稀有装扮。",
            "Compound source material table differs" or "Compound job resource is absent"=>"本职业没有对应的装扮或属性，已保留所有材料。",
            "Compound source differs from the matched native family" or
            "Compound kind does not match its source resource"=>"请重新选择对应的合成器。",
            "Compound avatar is absent from its bag"=>"请先卸下装扮，再从装扮栏中选择。",
            "Absolute compound source quantity differs from PVF"=>"请选择合成器要求的装扮件数。",
            "Absolute compound generation does not support this job" or
            "Absolute compound product differs from its frozen permanent part/job"=>"该合成器没有对应职业的有效套装。",
            "Absolute compound output is not in this source's job and generation table"=>"所选款式与合成器的套装或职业不符。",
            "Unique product is not in the selected PVF season"=>"所选款式与神器装扮期数不符。",
            "Unique compound requires two different rare avatars of the same part"=>"请选择两件同部位的稀有装扮。",
            "Unique product part, clone type, season material or ability differs from PVF"=>"请检查稀有装扮的部位、套装、克隆类型和所选属性。",
            "Unique upgrade repeats a material" or "Absolute compound repeats a material"=>"请勿重复选择同一件装扮。",
            _=>"请重新选择合成器、装扮和属性。"
        };
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,
            LocalServerNoticePackets.SystemLine("装扮合成未消耗。"+hint)),token);
    }
    internal static async ValueTask<RouteResult> RejectAsync(RouteContext context,WirePacket packet,CancellationToken token,
        ushort opcode,string outcome,string reason)
    {
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,LocalAvatarCompoundPackets.Rejected()),token);
        await NoticeAsync(context,packet,token,reason);
        await context.RecordResultAsync(outcome,reason);
        return new(outcome,reason);
    }
    private sealed class Handler(Action<byte,uint,IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalAvatarCompoundRequest dto;
            LocalAvatarCompoundCommand request;
            try
            {
                dto=LocalAvatarCompoundPackets.Read(packet.Body);
                request=new LocalAvatarCompoundCommand(packet.Sequence,dto.Source,dto.First,dto.FirstTemplate,dto.Second,dto.SecondTemplate,dto.Product,dto.Ability,dto.RandomStyle,dto.Kind);
                var snapshot=context.Session.Snapshot;
                var character=snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("Compound has no selected character");
                var assets=snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("Compound has no source bag");
                var item=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==dto.Source);
                if(item is not null)
                    await Task.Run(()=>prepare(character.Job,item.Template.TemplateId,[dto.FirstTemplate,dto.SecondTemplate]),token);
                // 最后一件已消耗时仅相同请求可以送到 owner 复核回执、租约和版本。
                else if(snapshot.Get<LocalAvatarCompoundReplay>() is not {} replay||replay.Request!=request)
                    throw new InvalidDataException("Avatar craft source is absent");
            }
            catch(Exception ex)when(ex is ProtocolException or InvalidDataException)
            {
                return await RejectAsync(context,packet,token,99,"LocalAvatarCompoundRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(request,token);
            var result=effect.Outcome as LocalAvatarCompoundOutcome??throw new ProtocolException("Compound owner omitted its result");
            if(result.Result==LocalAvatarCompoundStatus.LeaseLost)throw new ProtocolException("Compound account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(result.Result==LocalAvatarCompoundStatus.Used)
                bodies.Add((1,99,LocalAvatarCompoundPackets.Accepted(dto,result.Products.Select(x=>new LocalAvatarCompoundProduct(x.Slot,x.Template.TemplateId,LocalSpecialAssetsModule.AvatarRemainingSeconds(x,DateTimeOffset.UtcNow.ToUnixTimeSeconds()),x.Attributes.Durability,
                    x.Avatar!.Sockets.ToArray(),x.Avatar.Colors.ToArray())).ToArray())));
            else bodies.Add((1,99,LocalAvatarCompoundPackets.Rejected()));
            if(result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c=result.Account.Selected??throw new ProtocolException("Compound has no committed character");
                var assets=result.Assets??throw new ProtocolException("Compound has no committed source bag");
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((0,13,LocalSpecialAssetsPackets.AvatarBag(c.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),c.Gameplay.SpecialAssets.AvatarExpansion)));
            }
            var frames=bodies.Select(x=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,x.Class,x.Opcode,packet.Sequence,x.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(result.Result is LocalAvatarCompoundStatus.Rejected or LocalAvatarCompoundStatus.PersistenceFailure)await NoticeAsync(context,packet,token,result.Reason);
            await context.RecordResultAsync("LocalAvatarCompound"+result.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.Source,request.First,request.Second,request.Product,request.Kind,result.Reason,Revision=result.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAvatarCompound"+result.Result,result.Reason);
        }
    }
}
