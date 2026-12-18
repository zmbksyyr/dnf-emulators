using System;using System.IO;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleAdjustmentAsync(Stream stream,GameSession s,ushort op,byte[] body) {
  CharStore.AdjustmentResult? result=null;var before=s.Selected;
  if(CurrentPlayer(s)&&s.Phase=="Town") {
   if(op==81&&body.Length==10&&BitConverter.ToUInt32(body,6)<ushort.MaxValue)result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),(ushort)BitConverter.ToUInt32(body,6));
   else if((op==1733&&body.Length==4)||(op==1826&&body.Length==5))result=_store.AdjustEquipment(before,op,BitConverter.ToUInt16(body,0),0,BitConverter.ToUInt16(body,2),body.Length==5?body[4]:(byte)0);
   else if(op==1538&&body.Length==7)result=_store.ChangeTexture(before,BitConverter.ToUInt16(body,0),body[2],BitConverter.ToUInt32(body,3));
  }
  if(result==null){await SendAsync(stream,s,1,op,Packets.Fail(19),"adjustment-rejected");return;}
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};if(op==81){Wire.PutU16(ack,(ushort)result.MaterialSlot);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,2);}
  await SendAsync(stream,s,1,op,ack.ToArray(),"adjustment-success");await SendCraftChangesAsync(stream,s,before);
  if(op==1538)await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"texture-gold14");
  _log.Write($"DIAG adjustment-committed char={s.Selected.Id} op={op} target={result.Slot} source={result.MaterialSlot}");
 }
}
