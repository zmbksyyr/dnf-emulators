using System;
using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 // Local progression per eligible clear. Only the worn creature, never its skin or an egg.
 public CharRow AdvanceEquippedPet(CharRow row){
   if(row==null)return null;
   var pets=PetInventory.Read(row);int at=pets.FindIndex(p=>p.Slot==1000&&p.Serial>0);
   if(at<0)return null;
   var pet=pets[at];
   int food=Math.Clamp(pet.Satiety-1,0,100);
   if(food<=10){
     int bag=pets.FindIndex(x=>PetInventory.IsFoodSlot(x.Slot)&&x.Item==24&&x.Serial>0);
     if(bag>=0){
       var feed=pets[bag];
       if(feed.Serial==1){pets.RemoveAt(bag);if(bag<at)at--;}
       else pets[bag]=feed with{Serial=feed.Serial-1};
       food+=30;
     }
   }
   int level=Math.Max(1,(int)pet.Level);uint xp=pet.Exp;
   if(food>0&&level<50){
     xp=(uint)Math.Min(uint.MaxValue,(long)xp+Math.Clamp(row.Level,1,100)*10L);
     while(level<50&&xp>=level*1000u){xp-=(uint)level*1000;level++;}
     if(level==50)xp=0;
   }
   pets[at]=pet with{Satiety=(byte)food,Level=(byte)level,Exp=xp};
   return CommitCharacterState(row,PetInventory.Write(row.StateJson,pets));
 }
}
