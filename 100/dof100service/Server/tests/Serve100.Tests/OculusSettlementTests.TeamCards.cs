using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class OculusSettlementTests
{
    internal static async Task TeamCardSlots()
    {
        foreach(byte slot in new byte[]{1,2,3})
        {
            var clock=new CardClock();
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,monotonicClock:clock);
            BindSoloRewards(f);
            f.WrapGameplay=inner=>new LocalDungeonSpecialRewardCountExecutor(f.Store,new DisplayDaily(),inner,
                new DisplayClock(f),oculusRewards:f.Rewards);
            await f.EnterOwner();
            await f.Owner.SubmitAsync(new LocalOculusCreateCommand(0,8,[65],7,true),f.Token);
            await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
            // The local actor is not inferred from its numeric id or from sorted actor ids.
            var actors=new List<ushort>{93,91,92};
            actors.Insert(slot,f.Account.Selected!.Id);
            var start=new LocalOculusStartCommand{SharedChallenge=f.Party.PartyId,Roster=[..actors]};
            Check.True((await f.Owner.SubmitAsync(start,f.Token)).Outcome is LocalOculusOutcome {Result:LocalOculusStatus.StartArmed});
            await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(Dungeon(0)),f.Token);
            await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(Dungeon(0),true,0){Difficulty=4},f.Token);
            await Load(f);await Kill(f);
            await f.Owner.SubmitAsync(new LocalDungeonMoveCommand(1,0),f.Token);
            await Load(f);await Kill(f);
            Check.Equal(LocalDungeonSettlementStatus.Entered,(await Send(f,Boss(f))).Result);
            Check.Equal(LocalDungeonSettlementStatus.MovieCompleted,(await Send(f,new LocalOculusMovieCompletedCommand())).Result);

            var routes=LocalDungeonSpecialRewardsModule.Routes(LocalDungeonSettlementModule.Routes([])).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(f.Owner,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=slot==1?63:65};
            async Task Dispatch(ushort opcode,byte[] body)
            {
                frames.Clear();
                await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,77,false,body,[]),context,f.Token);
            }
            await Dispatch(46,PlayBody());
            var rewards=Only(frames,0,35).Body;
            int offset=159+8*BinaryPrimitives.ReadInt32LittleEndian(rewards.AsSpan(155));
            for(int i=0;i<8;i++)
            {
                int count=rewards[offset++];
                Check.Equal(i==slot?3:0,count);
                offset+=8*count;
            }
            var run=Run(f);
            Check.Throws<ProtocolException>(()=>LocalDungeonSettlementModule.CardMember(context,run with {PartyActors=run.PartyActors.Remove(run.CharacterId)}));
            var before=await Capture(f);
            foreach(byte[] other in new byte[][]{[0,0],[0],[1,slot],[0,4]})
            {
                await Dispatch(71,other);
                Check.Equal((byte)0,Only(frames,1,71).Body[0]);
            }
            await Unchanged(f,before);
            if(slot!=1)
            {
                await Dispatch(70,[]);
                var layout=Only(frames,1,70).Body;
                for(int i=0;i<8;i++)
                    Check.Equal(i==slot?f.Account.Selected!.Gameplay.Progression.Fatigue:ushort.MaxValue,
                        BinaryPrimitives.ReadUInt16LittleEndian(layout.AsSpan(1+2*i)));
            }
            if(slot==3)
            {
                frames.Clear();
                clock.Tick+=4000;
                var result=await Send(f,new LocalDungeonCardTimeoutCommand(run.RunId,State(f)!.FreeCardOpenedAt!.Value));
                Check.Equal(LocalDungeonSettlementStatus.FreeCard,result.Result);
                await LocalDungeonSettlementModule.ProjectFreeCardAsync(result,context,0,f.Token);
            }
            else await Dispatch(71,slot==1?[0,slot]:[slot]);
            var reply=Only(frames,1,71).Body;
            Check.Equal((byte)1,reply[0]);Check.Equal(33,reply.Length);
            for(int i=0;i<8;i++)Check.Equal(i==slot?slot:byte.MaxValue,reply[1+4*i]);
            Check.Equal((byte)5,Only(frames,0,1771).Body[0]);
            var granted=await Capture(f);
            Check.Equal((byte)1,LocalOculusRewardEntitlements.Used(granted.Assets,f.Clock));
            await Dispatch(71,[0,slot]);
            Check.Bytes(reply,Only(frames,1,71).Body);
            await Unchanged(f,granted);
        }
    }
}
