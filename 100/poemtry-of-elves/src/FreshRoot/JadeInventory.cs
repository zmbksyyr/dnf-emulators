using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;

// Real epic jade: native list47, bag0..199, four signed option values in raw153.
public sealed record JadeItem(int Slot,long ItemId,byte[] Raw);
public static class JadeInventory
{
    public sealed record Option(byte Type,int Minimum,int Maximum,int Weight);
    private static readonly Option[] Options=Load();
    private static Option[] Load(){using var s=typeof(JadeInventory).Assembly.GetManifestResourceStream("FreshRoot.jade-options.json")!;return JsonSerializer.Deserialize<Option[]>(s)!;}
    public static bool IsJade(long id)=>id is 400410174 or 400410181 or 400410194 or 400410198;
    public static byte[] Create(long id){
        if(!IsJade(id))throw new ArgumentOutOfRangeException(nameof(id));
        var raw=new byte[153];BitConverter.GetBytes((uint)id).CopyTo(raw,2);BitConverter.GetBytes(999999998u).CopyTo(raw,6);
        raw[13]=(byte)(id is 400410174 or 400410198?1:0);
        int power=0,total=Options.Sum(o=>o.Weight);
        for(int i=0;i<4;i++){
            int roll=RandomNumberGenerator.GetInt32(total);var option=Options.First(o=>(roll-=o.Weight)<0);
            int value=RandomNumberGenerator.GetInt32(option.Minimum,option.Maximum+1);
            raw[128+i]=option.Type;raw[132+i]=unchecked((byte)(sbyte)value);power+=Math.Abs(value)*10;
        }
        BitConverter.GetBytes((ushort)power).CopyTo(raw,136);return raw;
    }
    public static byte[] Validate(long id,byte[] raw){
        if(!IsJade(id)||raw.Length!=153||BitConverter.ToUInt32(raw,2)!=id)throw new InvalidDataException("Invalid jade instance");
        for(int i=0;i<4;i++){int v=(sbyte)raw[132+i];if(!Options.Any(o=>o.Type==raw[128+i]&&v>=o.Minimum&&v<=o.Maximum))throw new InvalidDataException("Invalid jade option");}
        return raw;
    }
    public static List<JadeItem> Read(CharRow row)=>ReadState(row.StateJson);
    private static List<JadeItem> ReadState(string state){var node=JsonNode.Parse(state)!;return node["jade_inventory"]?.Deserialize<List<JadeItem>>()??new();}
    public static int FreeSlot(CharRow row){var used=Read(row).Select(i=>i.Slot).ToHashSet();return Enumerable.Range(0,200).FirstOrDefault(i=>!used.Contains(i),-1);}
    public static string Add(string state,int slot,long id,byte[] raw){
        var items=ReadState(state);if(slot<0||slot>=200||items.Any(i=>i.Slot==slot))throw new InvalidDataException("Jade bag slot unavailable");
        var copy=(byte[])Validate(id,raw).Clone();BitConverter.GetBytes((ushort)slot).CopyTo(copy,0);items.Add(new(slot,id,copy));
        var node=JsonNode.Parse(state)!;node["jade_inventory"]=JsonSerializer.SerializeToNode(items);return node.ToJsonString();
    }
    public static byte[] Bag(CharRow row){using var ms=new MemoryStream();using var w=new BinaryWriter(ms);var items=Read(row);w.Write((byte)47);w.Write((ushort)items.Count);foreach(var i in items.OrderBy(i=>i.Slot))w.Write(Validate(i.ItemId,i.Raw));return ms.ToArray();}
    public static void AuctionFields(byte[] record,byte[] raw){
        // Native 208-byte record item begins+0x19; its odd block is item+0x7a (12 bytes).
        raw.AsSpan(128,12).CopyTo(record.AsSpan(0x19+0x7a));record[0x19+6]=raw[10];
        raw.AsSpan(11,2).CopyTo(record.AsSpan(0x19+0xb));
    }
}
public sealed partial class CharStore
{
    public CharRow? AddJadeItem(string account,int id,long item,byte[] raw){
        var row=FindCharacter(id);if(row==null||row.AccountId!=account)return null;
        int slot=JadeInventory.FreeSlot(row);if(slot<0)return null;
        return MutateState(account,id,state=>JadeInventory.Add(state,slot,item,raw));
    }
}
public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task SendJadesAsync(Stream stream,GameSession session){if(session.Selected!=null)await SendAsync(stream,session,0,13,JadeInventory.Bag(session.Selected),"jade-list47");}
    private (CharRow? Row,int Slot,long NewCount,bool IsNew) ClaimAuctionItem(string account,int id,AuctionMailItem item){
        if(!JadeInventory.IsJade(item.ItemId))return _store.AddInventoryItem(account,id,item.ItemId,item.Count);
        if(item.Count!=1||item.RawItem==null)return (null,-1,0,false);
        var row=_store.AddJadeItem(account,id,item.ItemId,item.RawItem);return (row,-1,row==null?0:1,row!=null);
    }
}
