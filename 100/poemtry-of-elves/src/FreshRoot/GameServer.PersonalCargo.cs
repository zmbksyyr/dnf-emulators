using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandlePersonalCargoMoveAsync(Stream stream,GameSession s,byte source,ushort sourceSlot,byte destination,ushort destinationSlot,uint count,uint item){
  bool within=source==2&&destination==2;
  bool deposit=source==0&&destination==2;
  bool withdraw=source==2&&destination==0;
  var moved=CurrentPlayer(s)&&s.Phase=="Town"
   ?(within?_store.MovePersonalCargoSlot(s.Selected,sourceSlot,destinationSlot,count,item)
    :deposit||withdraw?_store.MovePersonalCargo(s.Selected,deposit,sourceSlot,destinationSlot,count,item)
    :(Row:(CharRow)null,Slot:0))
   :(Row:(CharRow)null,Slot:0);
  if(moved.Row==null){_log.Write($"DIAG personal-cargo-reject id={s.Selected?.Id} src={source}:{sourceSlot} dst={destination}:{destinationSlot} item={item} count={count}");await SendAsync(stream,s,1,19,Packets.MoveItemspaceFail(2,source,destination,item),"personal-cargo-rejected19");return;}
  ApplyTicketRow(s,moved.Row);await SendAsync(stream,s,1,19,Packets.MoveItemspaceAck(source,sourceSlot,count,destination,(ushort)moved.Slot),within?"personal-cargo-inner19":"personal-cargo-moved19");
  await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,13,Packets.PersonalCargo13(s.Selected),"personal-cargo13");
  _log.Write($"DIAG personal-cargo-move-ok id={s.Selected?.Id} src={source}:{sourceSlot} dst={destination}:{destinationSlot} item={item} count={count} slot={moved.Slot}");
 }
}
