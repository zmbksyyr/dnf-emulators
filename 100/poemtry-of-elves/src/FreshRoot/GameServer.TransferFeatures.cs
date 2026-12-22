using System;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;
using Npgsql;
namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool OpensConversion(long id) => AvatarDyes.IsMaterial(id) || MythConversion.Supports(id)
        || id is 490021213 or 10325816 or 10325843 or (>=10325828 and <=10325832);

    private static bool PanelReadError(Exception e)=>e is JsonException or InvalidDataException
        or FormatException or OverflowException or NpgsqlException or InvalidOperationException;

    private async Task RestoreTransferPanelsAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || IsDuelChannel(s))return;
        try
        {
            await SendOzmaDraftAsync(stream,s);
            await SendNpcFavorAsync(stream,s);
            await SendElitePartiesAsync(stream,s);
            if(_store.AdventureSnapshot(s.Account).Gabriel is {Open:true} shop)
                await SendAsync(stream,s,0,1884,Packets.AradGabrielShop(shop),"gabriel-restore1884");
        }
        catch(Exception e) when(PanelReadError(e)){_log.Write("restore optional panels "+e.GetType().Name);}
    }

    private void RecordEliteEntry(GameSession s)
    {
        try { _store.NoteEliteDeployment(s); }
        catch(Exception e) when(PanelReadError(e))
        {
            s.LoadedEliteParty=null;
            _log.Write("elite roster unavailable "+e.GetType().Name);
        }
    }

    private async Task HandleTransferFeatureAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s) || s.Phase!="Town" || IsDuelChannel(s) || EpicReplay(s,op,s.EpicSequence))
        {
            await SendAsync(stream,s,1,op,Packets.Fail(19),"town-feature-rejected");
            return;
        }
        RememberEpic(s,op,s.EpicSequence);
        try
        {
            switch(op)
            {
                case 874: await HandleOzmaChangeAsync(stream,s,body);break;
                case 1902: await HandleOzmaPatternsAsync(stream,s,body);break;
                case 1903: await HandleOzmaCompoundAsync(stream,s,body);break;
                case 1908: await ConvertMythAsync(stream,s,body);break;
                case 1561: await HandleQuestExchangeAsync(stream,s,body);break;
                case 1857: await HandleProductConversionAsync(stream,s,body);break;
                case 490: await HandleAvatarDyeAsync(stream,s,body);break;
                case 806: await HandleNpcFavorAsync(stream,s,body);break;
                case 1718: await SaveElitePartyAsync(stream,s,body);break;
                case 1810: await LoadElitePartyAsync(stream,s,body);break;
                case 1803: case 1804: await AdventureEconomyAsync(stream,s,op,body);break;
            }
        }
        catch(Exception e) when(PanelReadError(e))
        {
            _log.Write("town-feature "+op+" "+e.GetType().Name);
            await SendAsync(stream,s,1,op,Packets.Fail(19),"town-feature-unavailable");
        }
    }
}
