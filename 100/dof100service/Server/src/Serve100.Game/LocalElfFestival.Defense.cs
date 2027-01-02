namespace Serve100.Game;

public static partial class LocalElfFestival
{
    private static byte[] SongData(Festival s,LocalElfRequest request)
    {
        var song=s.Song;
        bool resume=song.Play!=Guid.Empty&&song.Character==request.Character&&s.Defense?.Play==song.Play;
        var run=resume?s.Defense!.Credit(song.Research):Defense03.Begin(song);
        var data=run.Projection(song);
        if(resume&&song.Cleared==0&&song.Play!=request.Play&&data[4]==0)data[4]=1;
        return data;
    }
    private static Festival Close(Festival s,List<(uint Item,int Count)> mail)
    {
        var song=s.Song;
        if(s.Defense?.Play!=song.Play||s.Defense.Cleared!=song.Cleared)throw Invalid();
        int paid=s.LeafDay03==song.Day?s.LeafThrough03:0;
        if(song.Cleared>paid)mail.Add((Leaf,song.Cleared-paid));
        return s with {Defense=null,LeafDay03=song.Day,LeafThrough03=Math.Max(paid,song.Cleared),
            Song=song with {Play=Guid.Empty,Character=0,Revision=song.Revision+1}};
    }
    private static (Festival,byte[]) Defense(Festival s,LocalElfRequest request,DateTimeOffset now,bool tree,
        List<(uint Item,int Count)> mail)
    {
        var op=request.Opcode;
        var body=request.Body;
        if(body.Length!=(op switch {1953=>30,1954=>15,_=>261}))throw Invalid();
        int action=op==1955?BitConverter.ToInt32(body,13):-1;
        byte[] ack=new byte[op switch {1953=>22,1954=>8,_=>9}];
        ack[0]=1;
        if(op==1955)BitConverter.GetBytes(action).CopyTo(ack,1);
        var song=s.Song;
        var t=s.Tree;
        if(action==2)
        {
            var id=Guid.NewGuid();
            if(song.Play==Guid.Empty)
            {
                song=CountDefenseEntry03(song,song.Revision,song.Day,request.Character,id)??throw Invalid("精灵战歌今日参与次数已用完。");
                if(tree)t=t with {SongDays=t.SongDays+(t.SongToday==0?1:0),SongToday=t.SongToday+1};
                return (s with {Song=song with {Research=0},Defense=Defense03.Begin(song),Tree=t},ack);
            }
            if(song.Character!=request.Character||song.Play==request.Play||song.Cleared!=0||
                s.Defense is not {Cleared:0} first||first.Play!=song.Play)throw Invalid();
            return (s with {Song=song with {Play=id,Revision=song.Revision+1},Defense=first with {Play=id,Started=0}},ack);
        }
        if(song.Play==Guid.Empty||song.Play!=request.Play||song.Character!=request.Character||
            s.Defense is not {} run||run.Play!=song.Play||run.Cleared!=song.Cleared)throw Invalid();
        int round=song.Cleared+1;
        run=run.Credit(song.Research);
        Defense03? changed;
        switch(op,action)
        {
            case (1953,_):
                changed=run.Place(BitConverter.ToInt32(body,13),BitConverter.ToInt32(body,17),body[21]);
                Buffer.BlockCopy(body,13,ack,1,17);
                break;
            case (1954,_):
                int node=BitConverter.ToInt16(body,13);
                changed=run.Study(node);
                if(changed!=null)
                {
                    int index=Array.FindIndex(ElfFestivalRules.Research,n=>n[0]==node);
                    Buffer.BlockCopy(changed.Projection(song),7+7*index,ack,1,7);
                }
                break;
            case (1955,0) when run.Started==0:changed=run with {Started=now.UtcTicks};break;
            case (1955,3):return (Close(s,mail),ack);
            case (1955,1 or 4):
                bool last=round==ElfFestivalRules.SongStages;
                var stage=ElfDefenseTable.Stages.Single(x=>x.Round==round);
                if((action==4)!=last||stage.Entries.Sum(x=>x.Count)!=BitConverter.ToInt32(body,257))throw Invalid();
                changed=run.Win(body,round,now.UtcTicks);
                if(tree)t=t with {Bosses=t.Bosses+(stage.Entries.Any(w=>w.Tag is 18 or 19 or 20)?1:0),
                    Round30Week=t.Round30Week+(last?1:0),Round30All=t.Round30All+(last?1:0)};
                song=song with {Cleared=round,Best=Math.Max(song.Best,round)};
                break;
            default:throw Invalid();
        }
        if(changed==null)throw Invalid("请检查战歌当前波次、科技和剩余资源。");
        var result=s with {Song=song with {Research=0,Revision=song.Revision+1},Defense=changed,Tree=t};
        return (action==4?Close(result,mail):result,ack);
    }
}
