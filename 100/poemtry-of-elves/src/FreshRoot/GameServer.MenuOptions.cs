using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

// V34 stores general settings and both hotkey profiles per account. C439 remains per character.
public sealed record MenuOptions(byte[] General=null, byte[] Keys=null, byte[] CreatorKeys=null,
    byte[] ChatA=null, byte[] ChatB=null, uint Privacy=0)
{
    static ushort Word(byte[] b,int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(offset));
    static bool ValidGeneral(byte[] b)=>b.Length==394 && Word(b,2)<=3 && Word(b,110)<=1 && Word(b,148)<=1;
    public bool Valid()=> (General==null||ValidGeneral(General)) &&
        (Keys==null||Keys.Length<1400) && (CreatorKeys==null||CreatorKeys.Length<1400) &&
        (ChatA==null||ChatA.Length==300) && (ChatB==null||ChatB.Length==300);

    public MenuOptions Change(int op,int job,byte[] body)
    {
        if(op==1932)
        {
            if(body.Length!=2||body[0]>=16||body[1]>1)return null;
            uint bit=1u<<body[0];
            return this with { Privacy=(Privacy & ~bit)|(body[1]==1?bit:0)|(bit<<16) };
        }
        // Some C198 clients append a two-byte profile trailer.
        if(op==198 && body.Length>=7 && body.Length<=1403 && body[^2]<=1 &&
           BinaryPrimitives.ReadUInt32LittleEndian(body)==body.Length-6)
            body=body[..^2];
        int start=op==368?1:0;
        if(body.Length<start+4||body.Length>1403||
            BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(start))!=body.Length-start-4)return null;
        var data=body[(start+4)..];
        return op switch
        {
            197 when ValidGeneral(data)=>this with {General=data},
            198 when job==10=>this with {CreatorKeys=data},
            198=>this with {Keys=data},
            368 when data.Length==300 && body[0]==0=>this with {ChatA=data},
            368 when data.Length==300 && body[0]==1=>this with {ChatB=data},
            _=>null
        };
    }

    public byte[] General173()
    {
        if(General==null&&ChatA==null&&ChatB==null&&Privacy==0)return null;
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        foreach(var block in new[]{General,ChatA,ChatB}){w.Write(block?.Length??0);if(block!=null)w.Write(block);}
        w.Write(Privacy);
        return ms.ToArray();
    }
    public byte[] Hotkeys440(int job)
    {
        var data=(job==10?CreatorKeys:Keys)??Array.Empty<byte>();
        byte[] result=new byte[data.Length+5];
        result[0]=(byte)(job==10?1:0);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(1),data.Length);
        data.CopyTo(result,5);
        return result;
    }
    public byte[] Appearance343(CharRow row)
    {
        int grow=CharStore.GetGrowType(row);
        int max=((grow>>4)&7) switch {3=>3,2=>2,_=>(grow&15)!=0?1:0};
        int stage=Math.Min(max,(int)Word(General,2));
        int flags=4|(stage switch {3=>64,2=>32,1=>2,_=>0});
        if(Word(General,110)==0)flags|=8;
        if(Word(General,148)==0)flags|=16;
        return [(byte)row.Id,(byte)(row.Id>>8),(byte)flags];
    }
}

public sealed class MenuStore(AppConfig cfg, string? fileRoot=null)
{
    // Select the backend once with CharStore. Never split writes on a transient DB error.
    string PathFor(string account) => Path.Combine(fileRoot!, "menu",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account))) + ".json");
    const int SettingsKind = 10005;
    readonly string _connectionString = cfg.ConnectionString;
    readonly object gate = new();

    MenuOptions SaveFile(string account,int op,int job,byte[] body,out bool changed)
    {
        changed=false;
        var previous=Load(account);
        var value=previous.Change(op,job,body);
        if(value==null)return null;
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        if(bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(previous)))return value;
        var path=PathFor(account);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllBytes(tmp,bytes);File.Move(tmp,path,true);changed=true;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
        return value;
    }

    static MenuOptions Decode(byte[]? bytes)
    {
        if (bytes == null) return new();
        var value = JsonSerializer.Deserialize<MenuOptions>(bytes);
        if (value?.Valid() != true) throw new InvalidDataException("Invalid account options");
        return value;
    }

    public MenuOptions Load(string account)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        lock(gate)
        {
            if(fileRoot!=null)
            {
                var path=PathFor(account);
                return Decode(File.Exists(path)?File.ReadAllBytes(path):null);
            }
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k", conn);
            cmd.Parameters.AddWithValue("a", account);
            cmd.Parameters.AddWithValue("k", SettingsKind);
            return Decode(cmd.ExecuteScalar() as byte[]);
        }
    }

    public MenuOptions Save(string account,int op,int job,byte[] body)=>Save(account,op,job,body,out _);
    public MenuOptions Save(string account,int op,int job,byte[] body,out bool changed)
    {
        changed=false;
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        lock(gate)
        {
            if(fileRoot!=null)return SaveFile(account,op,job,body,out changed);
            using var conn = new NpgsqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();
            byte[]? existing;
            using (var read = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k FOR UPDATE", conn, tx))
            {
                read.Parameters.AddWithValue("a", account);
                read.Parameters.AddWithValue("k", SettingsKind);
                existing = read.ExecuteScalar() as byte[];
            }
            var previous = Decode(existing);
            var value = previous.Change(op,job,body);
            if (value == null) { tx.Rollback(); return null; }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            if (existing != null && bytes.AsSpan().SequenceEqual(existing)) { tx.Commit(); return value; }
            using (var write = new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", conn, tx))
            {
                write.Parameters.AddWithValue("a", account);
                write.Parameters.AddWithValue("k", SettingsKind);
                write.Parameters.AddWithValue("b", bytes);
                write.ExecuteNonQuery();
            }
            tx.Commit();
            changed=true;
            return value;
        }
    }
}
public sealed partial class GameServer
{
    MenuStore _menu;
    MenuStore Menu=>System.Threading.LazyInitializer.EnsureInitialized(ref _menu,()=>new MenuStore(_store.Config,_store.PostgresUp?null:_store.StateDir));
    MenuOptions LoadMenu(GameSession s)
    {
        if(s.Selected==null||s.Selected.AccountId!=s.Account)return new();
        try{return Menu.Load(s.Account);}
        catch(Exception ex)
        {
            _log.Write($"menu load failed char={s.Selected.Id} {ex.GetType().Name}");
            return new();
        }
    }
    Task RestoreAppearanceAsync(Stream stream,GameSession s)
        =>s.SelectedMenu?.General!=null && s.Selected!=null && s.Selected.AccountId==s.Account
            ? SendAsync(stream,s,0,343,s.SelectedMenu.Appearance343(s.Selected),"restore-appearance343")
            : Task.CompletedTask;

    async Task SaveMenuAsync(Stream stream,GameSession s,int op,byte[] body)
    {
        if(!CurrentPlayer(s))return;
        var row=s.Selected;
        MenuOptions next;
        bool changed;
        try{next=Menu.Save(s.Account,op,row.Job,body,out changed);}
        catch(Exception ex)
        {
            _log.Write($"menu save failed char={row.Id} op={op} {ex.GetType().Name}");
            return;
        }
        _log.Write($"menu save char={row.Id} op={op} length={body.Length} valid={next!=null}");
        if(next==null||op!=197)return;
        s.SelectedMenu=next;
        // Reapply only actual changes. The client also uploads C197 on a timer and at exit.
        long now=Environment.TickCount64;
        if(changed && (s.LastMenuApplyTick==0 || now-s.LastMenuApplyTick>=500))
        {
            s.LastMenuApplyTick=now;
            await SendAsync(stream,s,0,173,next.General173(),"apply-options173");
        }
        await SendAsync(stream,s,0,343,next.Appearance343(row),"menu-appearance343");
    }
}
