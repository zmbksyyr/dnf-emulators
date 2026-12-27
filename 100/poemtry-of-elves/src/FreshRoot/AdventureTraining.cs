using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// Training belongs to an account's adventure roster, never to character EXP.
// Positive keys identify characters, negative keys identify recruits.
internal sealed class AdventureTraining
{
    public int Experience {get;set;}
    public int RewardLevel {get;set;}
    private static readonly int[][] Steps=[[11560,27434,47621,72122,100936,134064,171505,213260,259328,308006,359295,413194,469704,528823,590553,654893,721844,791404,863575,938356,1015748,1095749,1178361,1263584,1351416,1441859,1534912,1630575,1728848,1834228,1946713,2066304,2193001,2326804,2467712,2615727,2770847,2933073,3102405,3278842,3462386,3653036,3850791,4055652,4267619,4486691,4712870,4946154,5186544],
        [20230,48009,83337,126213,176638,234611,300133,373204,453823,539011,628766,723089,821981,925440,1033467,1146063,1263226,1384957,1511256,1642123,1777558,1917561,2062132,2211271,2364978,2523253,2686095,2853506,3025484,3209899,3406748,3616032,3837752,4071907,4318496,4577522,4848982,5132878,5429208,5737974,6059175,6392812,6738884,7097390,7468333,7851709,8247522,8655770,9076452],
        [28900,68584,119052,180303,252339,335158,428761,533148,648318,770015,898237,1032984,1174258,1322057,1476381,1637232,1804608,1978509,2158936,2345889,2539368,2739372,2945902,3158958,3378539,3604646,3837278,4076437,4322120,4585569,4866782,5165760,5482502,5817009,6169280,6539316,6927116,7332682,7756011,8197105,8655964,9132588,9626976,10139128,10669046,11216727,11782174,12365385,12966360],
        [34680,82301,142863,216364,302807,402190,514514,639778,777982,924018,1077885,1239581,1409110,1586469,1771658,1964679,2165530,2374211,2590724,2815067,3047242,3287247,3535083,3790750,4054247,4325576,4604734,4891725,5186544,5502683,5840139,6198912,6579003,6980411,7403136,7847180,8312540,8799219,9307214,9836526,10387157,10959106,11552372,12166954,12802856,13460073,14138609,14838462,15559632],
        [28900,68584,119052,180303,252339,335158,428761,533148,648318,770015,898237,1032984,1174258,1322057,1476381,1637232,1804608,1978509,2158936,2345889,2539368,2739372,2945902,3158958,3378539,3604646,3837278,4076437,4322120,4585569,4866782,5165760,5482502,5817009,6169280,6539316,6927116,7332682,7756011,8197105,8655964,9132588,9626976,10139128,10669046,11216727,11782174,12365385,12966360]];
    internal int Level(int grade)
    {
        int n=Array.BinarySearch(Steps[grade],Experience);
        return n<0 ? 1+(~n) : n+2;
    }
    internal bool Train(AdventureLedger ledger,int grade,int amount)
    {
        if (grade is <0 or >4 || ledger.Capsules is <0 or >10000 ||
            amount<0 || amount>ledger.Capsules || Experience<0 || RewardLevel<0 ||
            ledger.Points[3] is <0 or >10000) return false;
        int cap=Steps[grade][^1];
        if (Experience>cap || (amount>0 && (amount-1)*50000>=cap-Experience)) return false;
        Experience=Math.Min(cap,Experience+amount*50000);
        ledger.Capsules-=amount;
        int previous=RewardLevel, award=Math.Min(grade+1,4)*50;
        while (RewardLevel+10<=Level(grade) && ledger.Points[3]<=10000-award)
        {
            RewardLevel+=10;
            ledger.Points[3]+=award;
        }
        return amount>0 || previous!=RewardLevel;
    }
    internal void Write(byte[] packet,int pos,int grade)
    {
        int level=Level(grade);
        BitConverter.GetBytes(grade).CopyTo(packet,pos+39);
        BitConverter.GetBytes(level).CopyTo(packet,pos+45);
        BitConverter.GetBytes(Experience).CopyTo(packet,pos+49);
        BitConverter.GetBytes(BitConverter.ToInt32(packet,pos+53)+5*(level-1)).CopyTo(packet,pos+53);
        BitConverter.GetBytes(RewardLevel).CopyTo(packet,pos+61);
    }
}

public sealed partial class CharStore
{
    private bool TrainMember(CharRow actor,AdventureLedger ledger,ushort op,byte[] body)
    {
        if (body.Length!=(op==1802 ? 13:9) || body[0]>1 || ledger.Training==null) return false;
        int hero=BitConverter.ToInt32(body,1), hire=BitConverter.ToInt32(body,5);
        int amount=op==1802 ? BitConverter.ToInt32(body,9):0;
        if ((hero>0)==(hire>0) || hero < -1 || hire < -1 || (op==1802 && amount<=0)) return false;
        int grade=4;
        if (hero>0)
        {
            if (!ListCharacters(actor.AccountId).Any(c=>c.Id==hero && c.AccountId==actor.AccountId && ConquestBook.CanList(c))) return false;
        }
        else
        {
            var members=ledger.Hires.Where(u=>u.Id==hire).Take(2).ToList();
            if(members.Count!=1 || members[0].Grade>3)return false;
            grade=members[0].Grade;
        }
        int key=hero>0?hero:-hire;
        var state=ledger.Training.GetValueOrDefault(key) ?? new AdventureTraining();
        if (state.RewardLevel is <0 or >50 || state.RewardLevel%10!=0 || !state.Train(ledger,grade,amount)) return false;
        ledger.Training[key]=state;
        return true;
    }
}
