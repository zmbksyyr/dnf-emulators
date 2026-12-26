using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class DazzlementTests
{
    internal static void Run()
    {
        var now=new DateTimeOffset(2026,12,24,6,0,0,TimeSpan.FromHours(8));
        int day=LocalDazzlement.Day(now);
        Check.Equal(LocalDazzlement.Week(day)-1,LocalDazzlement.Week(LocalDazzlement.Day(now.AddSeconds(-1))));
        var room=new LocalDungeonRoom(0,0,450051,[new(2,95,3)]);
        var dungeon=new LocalDungeonDefinition(7651,95,0,0,0,room);
        var table=new LocalDazzlementTable([new(10307465,100,4)],[new(dungeon,1,2,[new(10307460,100,1)])]);
        var history=new LocalAbaddonHistory(1,"塔",ImmutableDictionary<string,LocalRewardReceipt>.Empty);
        void Save(LocalRewardReceipt row)=>history=history with {Receipts=history.Receipts.Add(row.Key,row)};
        for(int i=0;i<7;i++)
        {
            var (entry,actual)=LocalDazzlement.Enter(table,[history],1,day+i,Guid.NewGuid(),_=>0);
            Check.Equal(7651U,actual.Id);
            Check.Equal(i+1,entry.Depth);
            Save(new(LocalDazzlement.EntryKey(day+i),JsonSerializer.Serialize(entry),"admitted"));
            var retry=LocalDazzlement.Enter(table,[history],1,day+i,Guid.NewGuid(),_=>throw new Exception("重复入场重抽了奖励"));
            Check.True(retry.Entry.Prizes.SequenceEqual(entry.Prizes)&&retry.Entry.Run!=entry.Run);
            Save(new(LocalDazzlement.ClearKey(day+i),JsonSerializer.Serialize(entry),"death"));
            Check.Throws<InvalidDataException>(()=>LocalDazzlement.Enter(table,[history],1,day+i,Guid.NewGuid(),_=>0));
            var result=LocalDazzlementModule.Result(entry,100);
            Check.Equal(i is 2 or 4 or 6?4:3,(int)result[8]);
            var partial=LocalDazzlement.Board([history],1,day+i);
            Check.Equal(i==6,partial.Box.CanTake(day+i));
            if(i==2)
            {
                var prior=LocalDazzlement.Board([history],1,day+7);
                Check.True(prior.Box.CanTake(day+7)&&prior.CurrentDepth==0&&prior.Box.Available==1);
            }
        }
        var seats=Enumerable.Range(1,5).Select(i=>history with {Character=(ushort)i}).Append(
            new LocalAbaddonHistory(6,"额外",ImmutableDictionary<string,LocalRewardReceipt>.Empty)).ToImmutableArray();
        Check.Throws<InvalidDataException>(()=>LocalDazzlement.Enter(table,seats,6,day+6,Guid.NewGuid(),_=>0));
        Check.Equal(1,LocalDazzlement.Enter(table,seats,6,day+7,Guid.NewGuid(),_=>0).Entry.Depth);
        var board=LocalDazzlement.Board([history],1,day+6);
        Check.Equal(3,board.Box.Available);
        Check.Equal(28U,board.Box.Fixed);
        var wire=new PacketWriter().U8(4).I32(0).U32(LocalDazzlement.Material).I32(0).U32(10307460)
            .I32(-1).I32(-1).I32(-1).I32(-1).Bytes();
        var choices=LocalDazzlementModule.Read(wire);
        Check.True(choices.SequenceEqual(LocalDazzlementModule.Read([..new byte[13],..wire])));
        Check.Throws<InvalidDataException>(()=>LocalDazzlement.Select(board,choices.SetItem(2,choices[1]),out _));
        Save(LocalDazzlement.Select(board,choices,out var grants));
        Check.Equal(2,grants.Length);
        board=LocalDazzlement.Board([history],1,day+6);
        Check.True(board.Box.Fixed==0&&board.Box.Available==2&&board.Box.Items[0].ClaimedSlot==1);
        Check.Throws<InvalidDataException>(()=>LocalDazzlement.Select(board,choices,out _));
        var window=LocalDazzlementModule.Window(board);
        Check.Equal(uint.MaxValue,BitConverter.ToUInt32(window,54));
        Save(LocalDazzlement.Select(board,[new(-1,0),new(-1,10307460),new(1,10307460),new(2,10307460)],out _));
        Check.True(!LocalDazzlement.Board([history],1,day+6).Box.Pending);
    }
}
