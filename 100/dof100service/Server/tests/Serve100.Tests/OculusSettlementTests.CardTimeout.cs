using Serve100.Game;

namespace Serve100.Tests;

internal static partial class OculusSettlementTests
{
    private sealed class CardClock:TimeProvider
    {
        public long Tick=100;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Tick;
    }
    private static async Task CardTimeout()
    {
        foreach(ushort mode in new ushort[]{0,2,6})
        {
            var clock=new CardClock();
            await using var f=await OculusPartyTests.Fixture.Create(admission:true,delegatedCombat:true,settlementRooms:true,monotonicClock:clock);
            Configure(f);await f.EnterOwner();await Clear(f,mode);
            await Send(f,Boss(f));var run=Run(f);clock.Tick=80000;
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Send(f,new LocalDungeonCardTimeoutCommand(run.RunId,0))).Result);
            Check.True(State(f)!.FreeCardOpenedAt is null);
            var movie=await Send(f,new LocalOculusMovieCompletedCommand());
            Check.True(movie.Result==LocalDungeonSettlementStatus.MovieCompleted,movie.Reason??movie.Result.ToString());
            var play=await Send(f,Play());Check.True(play.Result==LocalDungeonSettlementStatus.Completed,play.Reason??play.Result.ToString());
            var layout=await Send(f,new LocalDungeonCardLayoutCommand());
            Check.True(layout.Result==LocalDungeonSettlementStatus.Layout,layout.Reason??layout.Result.ToString());
            Check.Equal(80000L,State(f)!.FreeCardOpenedAt!.Value);
            var timeout=new LocalDungeonCardTimeoutCommand(run.RunId,80000);
            clock.Tick=83999;Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Send(f,timeout)).Result);
            clock.Tick=84000;Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,timeout)).Result);
            Check.True(State(f)!.EmptyCardRevealed);var assets=(await Cold(f)).Assets;long revision=assets.Revision;
            Check.True(assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(run)));
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Send(f,timeout)).Result);
            await Send(f,Free());Check.Equal(revision,(await Cold(f)).Assets.Revision);
            await Reconnect(f);f.Clock=f.Clock.AddDays(1);await Clear(f,mode);var empty=await FreezeResult(f);
            Check.Equal((byte)0,empty.Ordinal);layout=await Send(f,new LocalDungeonCardLayoutCommand());
            Check.True(layout.Result==LocalDungeonSettlementStatus.Layout,layout.Reason??layout.Result.ToString());run=Run(f);
            timeout=new(run.RunId,State(f)!.FreeCardOpenedAt!.Value);clock.Tick+=4000;
            revision=(await Cold(f)).Assets.Revision;
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Send(f,timeout)).Result);
            Check.True(State(f)!.EmptyCardRevealed);Check.Equal(revision,(await Cold(f)).Assets.Revision);
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Send(f,timeout)).Result);
        }
    }
}
