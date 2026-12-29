using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalPvfItemTemplates
{
    private readonly Dictionary<uint,LocalWatcherBoxDefinition> _watcherBoxes=[];
    public LocalWatcherBoxDefinition? GetWatcherBox(uint item)
    {
        lock(_templateGate)
        {
            if(_watcherBoxes.TryGetValue(item,out var cached))return cached;
            if(_resources.TryResolve("stackable",item) is not {} path)return null;
            var script=new GiftResourceScript(_resources.Text(path));
            if(script.Tags("action type") is not ["add watcher gauge"]||script.Tags("stackable type") is not ["waste"]
                ||!script.Places().Contains("village")
                ||GiftResourceScript.Numbers(script.Section("action type")) is not [>0 and <=int.MaxValue and var amount])return null;
            var watcher=new GiftResourceScript(_resources.Text(LocalWisdomEquipmentCatalog.WatcherPath));
            int cap=checked((int)watcher.Scalar("watcher gauge max",0));
            if(cap<amount)return null;
            return _watcherBoxes[item]=new((int)amount,cap,script.Scalar("cool time",0));
        }
    }
}
