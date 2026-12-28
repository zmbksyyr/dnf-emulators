using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
namespace FreshRoot;

public sealed class Guild
{
    public int Id {get;set;}
    public string Name {get;set;}="";
    public int Master {get;set;}
    public uint Mark {get;set;}=1;
    public uint RecommendedRegion {get;set;}
    public uint RecommendedChannel {get;set;}
    public long CreatedAt {get;set;}
    public string Notice {get;set;}="";
    public string Introduction {get;set;}="";
    public string Promotion {get;set;}="";
    public uint Tags {get;set;}
    public byte RecruitmentMode {get;set;}
    public int Capacity {get;set;}=8;
    public int MemberCapacity {get;set;}=300;
    public int CargoCapacity {get;set;}=8;
    public Dictionary<int,GuildCargoItem> CargoItems {get;set;}=new();
    public long CargoRevision {get;set;}
    public sealed record CargoSeal(byte[] Ids, byte[] W1, byte[] W2)
    {
        internal byte Count => Ids is { Length: >= 1 and <= 3 } && W1?.Length == Ids.Length &&
            W2?.Length == Ids.Length ? (byte)Ids.Length : (byte)0;

        internal byte[] HistoryOptions()
        {
            // C262 interleaves id and the two weights, whereas C261 stores
            // three consecutive columns. Unused option fields stay zero.
            var options = new byte[14];
            for (int i = 0; i < Count; i++)
            {
                options[3 * i] = Ids[i];
                options[3 * i + 1] = W1[i];
                options[3 * i + 2] = W2[i];
            }
            return options;
        }
    }
    public sealed record CargoLog(long Timestamp, byte Kind, string Name, uint Item, uint Count, byte[]? Options = null);
    public List<CargoLog> CargoHistory { get; set; } = new();
    public void RecordCargo(byte kind, string name, uint item, uint count, CargoSeal? seal = null)
    {
        CargoHistory ??= new();
        CargoHistory.Insert(0, new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), kind, name, item, count, seal?.HistoryOptions()));
        if(CargoHistory.Count > 50) CargoHistory.RemoveRange(50, CargoHistory.Count - 50);
    }
    public long ServicesRevision {get;set;}
    public long GuildPoints {get;set;}
    public ulong Experience {get;set;}
    public uint PublicFunds {get;set;}
    public uint GuildCrystal {get;set;}
    public uint WeeklyContribution {get;set;}
    public string WeeklyResetKey {get;set;}="";
    public uint CrystalCraftBenefitId {get;set;}
    public long CrystalCraftEndsAt {get;set;}
    public long Funds {get;set;}
    public long Mileage {get;set;}
    public HashSet<uint> PurchasedContents {get;set;}=new();
    public Dictionary<uint,uint> DungeonGauges {get;set;}=new();
    public byte GuardianLevel {get;set;}=1;
    public long GuardianUpgradeEndsAt {get;set;}
    public Dictionary<int,int> Cargo {get;set;}=new();
    public List<Post> History {get;set;}=new();
    public Dictionary<int,long> LastDungeonClear {get;set;}=new();
    public Dictionary<int,long> LastClearReward {get;set;}=new();
    public Dictionary<int,int> Clears {get;set;}=new();
    public Dictionary<int,Member> Members {get;set;}=new();
    public List<Circle> Circles {get;set;}=new();
    public int ScoreMonth {get;set;}
    public int ScoreClears {get;set;}
    public int PreviousRank {get;set;}
    public int OlderRank {get;set;}
    public int[] PreviousScores {get;set;}=new int[6];
    public int NextCircle {get;set;}=1;
    public sealed class Circle
    {
        public int Id {get;set;}
        public int Leader {get;set;}
        public string Name {get;set;}="";
        public string Description {get;set;}="";
        public string Access {get;set;}="";
        public HashSet<int> Users {get;set;}=new();
    }
    public void LeaveCircle(int id)
    {
        foreach(var c in Circles)c.Users.Remove(id);
        Circles.RemoveAll(c=>c.Leader==id || c.Users.Count==0);
    }
    public List<Envelope> Envelopes {get;set;}=new();
    public sealed record Claim(string Account,string Name,int Amount,long When);
    public sealed record Envelope(int Id,int Item,string Sender,int Shares,int Total,long Until,List<Claim> Claims)
    {
        public bool Available(string account,long at) => at<Until && Claims.Count<Shares && !Claims.Any(x=>x.Account==account);
    }
    public HashSet<int> Applications {get;set;}=new();
    public Dictionary<int,string> ApplicationMessages {get;set;}=new();
    public Dictionary<int,long> ApplicationTimes {get;set;}=new();
    public HashSet<int> Invitations {get;set;}=new();
    public Dictionary<int,long> InviteTimes {get;set;}=new();
    public List<Post> Board {get;set;}=new();
    public byte GradeOf(int id)
    {
        if(Master==id)return 1;
        if(!Members.TryGetValue(id,out var m))return 0;
        return m.Grade is >=1 and <=5?m.Grade:(m.Officer?(byte)2:(byte)4);
    }
    public int EffectiveMemberCapacity=>MemberCapacity>0?MemberCapacity:Capacity;
    public sealed class GuildCargoItem
    {
        public long ItemId {get;set;}
        public long Count {get;set;}
        public int Durability {get;set;}=-1;
        public string? Craft {get;set;}
        public CargoSeal? Seal {get;set;}
    }
    // Grade 等字段必须作为主构造参数，System.Text.Json 才能稳定往返；
    // 放 record 正文时旧数据可能只剩默认值 0。
    public record Member(string Name,bool Officer=false,long Contribution=0,string Attendance="",string Memo="",
        byte Grade=0,long MonthlyContribution=0,int ContributionMonth=0,uint GuildCoin=0,uint WeeklyContribution=0);
    public record Post(int Author,string Text,DateTime Utc);
}

public sealed partial class CharStore
{
    private bool GuildMemberDeleteBlocked(int id)
    {
        if(!PostgresUp)return _file.GuildRegistry.Guilds.Any(g=>g.Members.ContainsKey(id));
        try
        {
            using var db=new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var cmd=new NpgsqlCommand("SELECT to_regclass('fresh_guilds')::text",db);
            if(cmd.ExecuteScalar() is not string)return false;
            cmd.CommandText="SELECT registry FROM fresh_guilds WHERE world=1";
            return cmd.ExecuteScalar() is string s && JsonSerializer.Deserialize<GuildBook>(s)!.Guilds.Any(g=>g.Members.ContainsKey(id));
        }
        catch(Exception e){_log.Write("Guild membership check failed: "+e.GetType().Name);return true;}
    }

    // One registry per world. Publish only after the character debit and registry have both persisted.
    public sealed class GuildBook
    {
        public int Next {get;set;}=1;
        public int NextEnvelope {get;set;}=1;
        public List<Guild> Guilds {get;set;}=new();
    }
    // 旧版本把 Member.Grade 写在 record 正文，JSON 往返后可能丢成 0；
    // 会长以 Guild.Master 为准，读取/保存时顺手回写成 1。
    internal static void NormalizeGuildRanks(GuildBook book)
    {
        foreach(var g in book.Guilds)
            if(g.Members.TryGetValue(g.Master,out var m)&&m.Grade!=1)
                g.Members[g.Master]=m with{Grade=1};
    }
    public object GuildAction(CharRow actor,string action,int guildId=0,int target=0,string text="",int amount=0,long clearTime=0,string intro="")
    {
        lock(_gate)
        {
            bool database=PostgresUp;
            var peer=target>0 && action is ("invite" or "approve")?FindCharacter(target):null;
            if(database!=PostgresUp)throw new IOException("角色存储发生变化");
            using var conn=database?new NpgsqlConnection(_cfg.ConnectionString):null;
            conn?.Open();
            using var tx=conn?.BeginTransaction();
            GuildBook book;
            if(conn!=null)
            {
                using var cmd=new NpgsqlCommand("CREATE TABLE IF NOT EXISTS fresh_guilds (world int PRIMARY KEY, registry text NOT NULL); INSERT INTO fresh_guilds VALUES(1,'{}') ON CONFLICT DO NOTHING;",conn,tx);
                cmd.ExecuteNonQuery();
                cmd.CommandText="SELECT registry FROM fresh_guilds WHERE world=1 FOR UPDATE";
                book=JsonSerializer.Deserialize<GuildBook>((string)cmd.ExecuteScalar()!)!;
            }
            else
            {
                if(!_file.Characters.Contains(actor))throw new InvalidOperationException("角色状态已变化");
                book=JsonSerializer.Deserialize<GuildBook>(JsonSerializer.Serialize(_file.GuildRegistry))!;
            }
            NormalizeGuildRanks(book);
            int id=actor.Id;
            Guild? Of(int who)=>book.Guilds.SingleOrDefault(g=>g.Members.ContainsKey(who));
            var own=Of(id);
            var g=guildId==0?own:book.Guilds.SingleOrDefault(x=>x.Id==guildId);
            bool master=g!=null && g.Master==id;
            bool staff=master||g?.Members.GetValueOrDefault(id)?.Officer==true;
            int debit=0;
            string next=actor.StateJson;
            text=text.Trim().Normalize();
            static void Need(bool ok){if(!ok)throw new InvalidOperationException("公会权限、参数或成员状态不符合要求");}
            Need(text.Length<=120&&!text.Any(char.IsControl));
            void Join(Guild group,CharRow row)
            {
                Need(Of(row.Id)==null&&group.Members.Count<group.EffectiveMemberCapacity);
                foreach(var other in book.Guilds){other.Applications.Remove(row.Id);other.Invitations.Remove(row.Id);other.InviteTimes.Remove(row.Id);other.ApplicationMessages.Remove(row.Id);other.ApplicationTimes.Remove(row.Id);}
                group.Members.Add(row.Id,new(row.Name){Grade=4});
            }
            if(action=="list")
                return book.Guilds.Where(x=>x.Name.Contains(text,StringComparison.OrdinalIgnoreCase))
                    .Select(x=>new{x.Id,x.Name,x.Notice,Count=x.Members.Count,Invited=x.Invitations.Contains(id),Applied=x.Applications.Contains(id)}).ToArray();
            if(action=="create")
            {
                Need(own==null&&Regex.IsMatch(text,@"^[\p{L}\p{Nd}]{2,12}$")&&
                     !book.Guilds.Any(x=>string.Equals(x.Name,text,StringComparison.OrdinalIgnoreCase)));
                debit=300000;
                g=new Guild{Id=book.Next++,Name=text,Master=id,Introduction=intro,Notice=intro,Mark=1,CreatedAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()};
                book.Guilds.Add(g);Join(g,actor);g.Members[id]=g.Members[id] with{Grade=1};
            }
            else if(g==null)throw new InvalidOperationException("未找到公会");
            else switch(action)
            {
                case "info":Need(own==g);return g;
                case "apply":
                    Need(own==null);
                    if(g.Applications.Contains(id))Need(g.ApplicationMessages.GetValueOrDefault(id,"")==text);
                    else{g.Applications.Add(id);g.ApplicationMessages[id]=text;g.ApplicationTimes[id]=DateTimeOffset.UtcNow.ToUnixTimeSeconds();}
                    break;
                case "cancel":Need(g.Applications.Remove(id));g.ApplicationMessages.Remove(id);g.ApplicationTimes.Remove(id);break;
                case "invite":Need(staff&&peer!=null&&Of(target)==null&&g.Invitations.Add(target));break;
                case "accept":Need(g.Invitations.Contains(id));Join(g,actor);break;
                case "decline":Need(g.Invitations.Remove(id));break;
                case "approve":Need(staff&&peer!=null&&g.Applications.Contains(target));Join(g,peer!);break;
                case "deny":Need(staff&&g.Applications.Remove(target));g.ApplicationMessages.Remove(target);g.ApplicationTimes.Remove(target);break;
                case "leave":Need(!master&&g.Members.Remove(id));g.LeaveCircle(id);break;
                case "kick":Need(staff&&target!=id&&target!=g.Master&&g.Members.ContainsKey(target)
                    &&(master||!g.Members[target].Officer));g.Members.Remove(target);g.LeaveCircle(target);break;
                case "promote":case "demote":case "transfer":
                    Need(master&&target!=id&&g.Members.ContainsKey(target));
                    g.Members[target]=g.Members[target] with{Officer=action=="promote",Grade=action=="promote"?(byte)2:(byte)4};
                    if(action=="transfer"){g.Members[id]=g.Members[id] with{Officer=true,Grade=2};g.Master=target;g.Members[target]=g.Members[target] with{Officer=false,Grade=1};}
                    break;
                case "rename":Need(master&&Regex.IsMatch(text,@"^[\p{L}\p{Nd}]{2,12}$")&&
                     !book.Guilds.Any(x=>string.Equals(x.Name,text,StringComparison.OrdinalIgnoreCase)));
                    g.Name=text;break;
                case "notice":Need(staff);g.Notice=text;break;
                case "post":Need(own==g&&text.Length>0);g.Board.Add(new(id,text,DateTime.UtcNow));
                    if(g.Board.Count>100)g.Board.RemoveAt(0);break;
                case "delete-post":Need(own==g&&amount>=0&&amount<g.Board.Count&&(staff||g.Board[amount].Author==id));
                    g.Board.RemoveAt(amount);break;
                case "memo":Need(own==g);g.Members[id]=g.Members[id] with{Memo=text};break;
                case "attend":
                    string day=GuildRewardRules.DayKey(DateTimeOffset.UtcNow);
                    Need(own==g&&g.Members[id].Attendance!=day);
                    GuildRewardRules.SettleGuildTimers(g,DateTimeOffset.UtcNow);
                    g.Members[id]=GuildRewardRules.ApplyAttendanceReward(g,g.Members[id] with{Attendance=day},DateTimeOffset.UtcNow);break;
                case "dungeon-clear":
                    Need(own==g&&clearTime>0&&clearTime>g.LastDungeonClear.GetValueOrDefault(id)
                         &&GuildDungeon.Find((uint)amount)!=null);
                    g.LastDungeonClear[id]=clearTime;
                    g.Clears[amount]=checked(g.Clears.GetValueOrDefault(amount)+1);
                    g.Mileage=checked(g.Mileage+10);
                    g.GuildPoints=checked(g.GuildPoints+10);
                    {int ginc=amount switch{8500=>150,8503=>75,8504=>75,8505=>50,8507=>50,8508=>30,_=>0};
                     if(ginc>0){uint prev=g.DungeonGauges.GetValueOrDefault((uint)amount);g.DungeonGauges[(uint)amount]=(uint)Math.Min(10000,(long)prev+ginc);}}
                    {var mt=DateTime.UtcNow.AddHours(8);int month=mt.Year*100+mt.Month;var mm=g.Members[id];
                     if(mm.ContributionMonth!=month){mm=mm with{MonthlyContribution=0,ContributionMonth=month};}
                     g.Members[id]=mm with{MonthlyContribution=checked(mm.MonthlyContribution+20)};}
                    break;
                case "donate":
                    Need(own==g&&amount>0&&amount%1000==0);debit=amount;
                    g.Funds=checked(g.Funds+amount);
                    g.Members[id]=g.Members[id] with{Contribution=checked(g.Members[id].Contribution+amount/1000)};
                    break;
                case "expand":
                    int fee=g.Capacity switch{8=>1000000,16=>1500000,32=>2300000,_=>-1};
                    Need(master&&fee>0&&g.Funds>=fee);
                    g.Funds-=fee;g.Capacity=g.Capacity==8?16:g.Capacity+16;
                    g.History.Add(new(id,"扩容至 "+g.Capacity+" 格，消耗 "+fee,DateTime.UtcNow));break;
                case "deposit":case "withdraw":
                    Need(own==g && amount>0 && Professions.Catalog.Value.Trade.Contains(target));
                    bool deposit=action=="deposit";
                    int current=g.Cargo.GetValueOrDefault(target);
                    var inv=GetInventory(actor);
                    if(deposit)
                    {
                        int limit=Professions.Catalog.Value.Stacks.GetValueOrDefault(target,999);
                        Need(amount<=limit-current&&(current>0||g.Cargo.Count<g.Capacity));
                        Need(PayMaterials(inv,[target,amount]));
                        g.Cargo[target]=current+amount;
                    }
                    else
                    {
                        Need(staff&&current>=amount&&ReceiveProduct(actor,inv,target,amount));
                        if(current==amount)g.Cargo.Remove(target);else g.Cargo[target]=current-amount;
                    }
                    next=WithInventory(next,inv);
                    g.History.Add(new(id,action+" "+target+" × "+amount,DateTime.UtcNow));
                    if(g.History.Count>100)g.History.RemoveRange(0,g.History.Count-100);
                    break;
                case "disband":Need(master&&g.Members.Count==1&&text==g.Name&&g.Cargo.Count==0&&g.CargoItems.Count==0&&
                    (g.Funds==0||amount==g.Funds));book.Guilds.Remove(g);break;
                default:throw new ArgumentException("未知公会操作");
            }
            Need(GetGold(actor)>=debit);
            var updated=actor with{StateJson=debit==0?next:WithGold(next,GetGold(actor)-debit)};
            if(conn!=null)
            {
                using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@state, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@old",conn,tx);
                cmd.Parameters.AddWithValue("state",updated.StateJson);cmd.Parameters.AddWithValue("id",id);
                cmd.Parameters.AddWithValue("account",actor.AccountId);cmd.Parameters.AddWithValue("old",actor.StateJson);
                Need(cmd.ExecuteNonQuery()==1);
                cmd.CommandText="UPDATE fresh_guilds SET registry=@book WHERE world=1";
                cmd.Parameters.AddWithValue("book",JsonSerializer.Serialize(book));Need(cmd.ExecuteNonQuery()==1);tx!.Commit();
            }
            else
            {
                SaveGuildFile(actor, updated, book);
            }
            return new {action,guildId=g!.Id,g.Name,gold=GetGold(updated)};
        }
    }
    // Caller holds _gate. Persist the registry together with the matching character revision.
    private void SaveGuildFile(CharRow actor, CharRow updated, GuildBook book)
    {
        var previous=_file.GuildRegistry;
        int index=_file.Characters.IndexOf(actor);
        if(index<0)throw new GuildOpException("角色数据已变化，请重试");
        string temp=_filePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            _file.GuildRegistry=book;_file.Characters[index]=updated;
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(file,_file);file.Flush(true);}
            File.Move(temp,_filePath,true);
        }
        catch
        {
            _file.GuildRegistry=previous;_file.Characters[index]=actor;
            if(File.Exists(temp))File.Delete(temp);
            throw;
        }
    }

    public GuildBook ReadGuildBook()
    {
        if (!_startedOnPostgres)
        {
            lock (_gate) return JsonSerializer.Deserialize<GuildBook>(JsonSerializer.Serialize(_file.GuildRegistry))!;
        }
        try
        {
            using var db=new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var cmd=new NpgsqlCommand("SELECT to_regclass('fresh_guilds')::text",db);
            if(cmd.ExecuteScalar() is not string)return new GuildBook();
            cmd.CommandText="SELECT registry FROM fresh_guilds WHERE world=1";
            return cmd.ExecuteScalar() is string s?JsonSerializer.Deserialize<GuildBook>(s)??new GuildBook():new GuildBook();
        }
        catch(Exception e){_log.Write("Guild book read failed: "+e.GetType().Name);return new GuildBook();}
    }
    public Guild? FindGuildById(int id)=>ReadGuildBook().Guilds.FirstOrDefault(g=>g.Id==id);
    public bool GuildNameAvailable(string name)=>!ReadGuildBook().Guilds.Any(g=>string.Equals(g.Name,name,StringComparison.OrdinalIgnoreCase));
}
