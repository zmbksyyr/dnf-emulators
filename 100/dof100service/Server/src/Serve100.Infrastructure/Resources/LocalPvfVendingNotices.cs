using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

// The machine, group, product and quantity must all match the actual vending transaction.
// A gift, drop or GM grant of the same product does not qualify.
public sealed class LocalPvfVendingNotices
{
    private readonly HashSet<(uint Machine,uint Group,uint Item,uint Count)> _rows=[];
    public bool Contains(uint machine,uint group,uint item,uint count)=>_rows.Contains((machine,group,item,count));

    public LocalPvfVendingNotices(PvfResourceProvider provider)
    {
        string index=provider.ReadText("etc/vendingmachine.lst",1024*1024);
        foreach(Match row in Regex.Matches(index,@"(\d+)\s+`([^`]+\.vm)`"))
        {
            uint machine=uint.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            string text=provider.ReadText("etc/"+row.Groups[2].Value,1024*1024);
            foreach(var item in Parse(text))_rows.Add((machine,item.Group,item.Item,item.Count));
        }
    }

    internal static IEnumerable<(uint Group,uint Item,uint Count)> Parse(string text)
    {
        uint group=0;
        foreach(var field in new GiftResourceScript(text).Fields)
        {
            if(field.Name=="item group")group=0;
            if(field.Name=="group num")group=GiftResourceScript.Integers(field.Value).Single();
            if(field.Name is not ("output" or "bonus output"))continue;
            var values=GiftResourceScript.Integers(field.Value,true);
            if(group==0||values.Length%4!=0)throw new InvalidDataException("Vending prize group is incomplete");
            for(int at=0;at<values.Length;at+=4)
                if(values[at+3]==1)yield return (group,values[at],values[at+2]);
        }
    }
}
