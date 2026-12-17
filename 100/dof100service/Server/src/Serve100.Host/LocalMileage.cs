using System.Text.Json;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 商城积分（账号级）。成品服抓包 20261217-145343：
/// 登录 0/413 = U8 0 | U32 余额 | U32 累计获得 | U32 本月获得（16B）；
/// 变动 0/524 = U8 0 | U32 变动前 | U32 变动后 | U32 累计获得 | U32 本月获得（24B）；
/// 点券购买按实际扣除点券的 1% 向下取整返还（15900→159、4000→40、120→1）。
/// 独立 JSON 存档 runtime/data/mileage.json，不进资产事务。
/// </summary>
public static class LocalMileage
{
    public sealed record Wallet(long Balance,long Total,long Month,int MonthKey);
    private static readonly object Gate=new();
    private static Dictionary<string,Wallet>? _wallets;
    private static string? _path;
    public const int RatePercent=1;

    public static void Initialize(string path){lock(Gate){_path=path;_wallets=null;}}

    private static int MonthKey(DateTimeOffset now){var cn=now.ToOffset(TimeSpan.FromHours(8));return cn.Year*100+cn.Month;}
    private static Dictionary<string,Wallet> Load()
    {
        if(_wallets!=null)return _wallets;
        _wallets=new();
        try{if(_path!=null&&File.Exists(_path))_wallets=JsonSerializer.Deserialize<Dictionary<string,Wallet>>(File.ReadAllText(_path))??new();}
        catch(Exception){_wallets=new();}
        return _wallets;
    }
    private static void Save()
    {
        if(_path==null||_wallets==null)return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string tmp=_path+".tmp";File.WriteAllText(tmp,JsonSerializer.Serialize(_wallets));File.Move(tmp,_path,true);
    }
    public static Wallet Get(string owner)
    {
        lock(Gate)
        {
            var w=Load().GetValueOrDefault(owner)??new Wallet(0,0,0,MonthKey(DateTimeOffset.UtcNow));
            return w.MonthKey==MonthKey(DateTimeOffset.UtcNow)?w:w with{Month=0,MonthKey=MonthKey(DateTimeOffset.UtcNow)};
        }
    }
    /// <summary>返回 (变动前, 变动后钱包)；amount 可为负（消费）。余额不足返回 null。</summary>
    public static (long Before,Wallet After)? Change(string owner,long amount)
    {
        lock(Gate)
        {
            var w=Get(owner);
            long balance=w.Balance+amount;if(balance<0||balance>int.MaxValue)return null;
            var next=amount>0?w with{Balance=balance,Total=Math.Min(int.MaxValue,w.Total+amount),Month=Math.Min(int.MaxValue,w.Month+amount)}:w with{Balance=balance};
            Load()[owner]=next;Save();
            return (w.Balance,next);
        }
    }
    public static long EarnFromCera(long ceraSpent)=>ceraSpent<=0?0:ceraSpent*RatePercent/100;

    public static byte[] LoginPacket(string owner)
    {var w=Get(owner);return new PacketWriter(16).U8(0).U32((uint)w.Balance).U32((uint)w.Total).U32((uint)w.Month).Raw(new byte[3]).Bytes();}
    public static byte[] ChangePacket(long before,Wallet after)
        =>new PacketWriter(24).U8(0).U32((uint)before).U32((uint)after.Balance).U32((uint)after.Total).U32((uint)after.Month).Raw(new byte[7]).Bytes();
}
