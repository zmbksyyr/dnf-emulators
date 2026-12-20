namespace Serve100.Infrastructure.Storage;

public static partial class NativeSaveExport
{
    private static void ProjectCharacterOrder(Database db,long owner,Dictionary<long,long> ids,
        Dictionary<long,Character> previous,List<Character> current)
    {
        // 只允许同一组已映射角色交换槽位。新建、删除、改名等写入不能借换位改变身份。
        var desired=new Dictionary<long,int>();
        if(previous.Count!=current.Count)throw new InvalidDataException("角色调位期间名册发生变化。");
        foreach(var hero in current)
        {
            if(!ids.TryGetValue(hero.Id,out var id)||!previous.TryGetValue(hero.Id,out var old)
                ||(old with {Slot=hero.Slot})!=hero)
                throw new InvalidDataException("角色调位期间身份或角色资料发生变化。");
            desired.Add(id,hero.Slot);
        }
        var position=db.Read("SELECT id,slot FROM character WHERE account_id=@p0",
            r=>(Id:r.GetInt64(0),Slot:r.GetInt32(1)),owner).ToDictionary(row=>row.Id,row=>row.Slot);
        void Verify(IEnumerable<Character> roster)
        {
            foreach(var hero in roster)
                if(db.Value("""
                    SELECT 1 FROM character c JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id
                    WHERE c.account_id=@p0 AND c.id=@p1 AND r.local_id=@p2 AND c.slot=@p3 AND c.name=@p4 AND c.job=@p5
                    """,owner,ids[hero.Id],hero.Id,hero.Slot,hero.Name,hero.Job) is null)
                    throw new InvalidDataException("原生角色身份或槽位与本地不符，已取消调位。");
        }
        Verify(previous.Values);
        foreach(var (id,from,to,_) in CharacterSlotMoves.Plan(position,desired,68))
            db.Execute("UPDATE character SET slot=@p3 WHERE account_id=@p0 AND id=@p1 AND slot=@p2",owner,id,from,to);
        Verify(current);
    }
}
