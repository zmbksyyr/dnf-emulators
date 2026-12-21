using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualAmplificationMail()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);
        var carry=new LocalPlayerMailPolicy(resources,items);carry.Prepare([]);
        var craft=new LocalEquipmentCraftCatalog(resources);
        var commerce=new LocalCommerceCatalog(resources);
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        var policy=new LocalGmPolicy(["local"]);
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(16,executor);
        var f=await LocalGmGameTests.New("actual-amplification-mail",owner.Id,carry,1_000_000_000);
        executor.Fixture=f;
        executor.Inner=new LocalCommerceExecutor(f.Store,commerce,items,
            new LocalGmExecutor(f.Store,quests,items.GetGm,policy,new FoundationExecutor()));
        await owner.SubmitAsync(new BootstrapSeed());
        string root=Path.Combine(Program.Work,"gm-amplification");
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        using var service=new LocalGmOperatorService(root,policy,NullLogger<LocalGmOperatorService>.Instance,items,craft:craft);
        var web=new GmWebService(root,effective.PvfPath,effective.ClientProfilePath,f.Path,service,items,quests,commerce,
            NullLogger<GmWebService>.Instance,f.Store);
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");
        string? expose=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC");
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC","0");
            await web.StartAsync(default);
            var uri=new Uri(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json"))).GetProperty("url").GetString()!);
            Check.True(uri.IsLoopback);
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=uri};
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            string endpoint=$"/api/characters/{f.Account.Selected!.Id}/equipment-mail";
            async Task SendMail(uint itemId,Guid requestId,int upgradeLevel,int amplifyType,int forgingLevel,string? expected)
            {
                using var response=await http.PostAsJsonAsync(endpoint,new {itemId,count=1,requestId,
                    equipment=new {upgradeLevel,amplifyType,forgingLevel}});
                string result=await response.Content.ReadAsStringAsync();
                if(expected is null){Check.True((int)response.StatusCode is 400 or 409,result);return;}
                Check.True(response.IsSuccessStatusCode,result);
                Check.Equal(expected,JsonSerializer.Deserialize<JsonElement>(result).GetProperty("status").GetString()!);
            }
            await SendMail(101000720,Guid.NewGuid(),5,5,2,null);
            var request=Guid.NewGuid();
            await SendMail(101000720,request,5,1,2,"Queued");
            Check.Equal((byte)1,new LocalGmMailOutbox(root).Pending().Single().Intent.AmplificationType);
            service.Register(owner);
            await SendMail(101000720,request,5,1,2,"Granted");
            await SendMail(101000720,request,5,1,2,"Replay");
            await SendMail(101000720,request,5,3,2,null);
            await SendMail(101040587,Guid.NewGuid(),12,3,0,"Granted");
            items.PrepareGm(401040091);
            Check.True(service.AmplificationRefusal(items.GetGm(401040091),1,out _) is null);
            await SendMail(401040091,Guid.NewGuid(),31,3,0,"Granted");
            var mails=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails;
            Check.Equal(3,mails.Length);
            var attachments=mails.Select(m=>m.Attachments.Single()).ToArray();
            var claim=(await owner.SubmitAsync(new LocalMailClaimCommand(1,attachments.Select(a=>a.ClaimId).ToImmutableArray()))).Outcome as LocalCommerceOutcome;
            Check.True(claim?.Result==LocalCommerceStatus.MailClaimed,claim?.Reason??"Claim failed");
            var cold=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,default);
            var assets=await f.Store.ReadAssetsAsync(cold,default);
            foreach(var (templateId,level,type,value,forge) in new[]{
                (101000720u,5,1,7,2),(101040587u,12,3,7,0),(401040091u,31,3,5,0)})
            {
                var attachment=attachments.Single(a=>a.Asset.Template.TemplateId==templateId);
                var row=LocalItemRules.All(assets).Single(a=>a.InstanceId==attachment.Asset.InstanceId);
                Check.Equal(attachment.Asset.Attributes,row.Attributes);
                Check.Equal(templateId,row.Template.TemplateId);
                Check.Equal((byte)level,row.Attributes.Reinforcement);
                Check.Equal((byte)type,row.Attributes.AmplificationType);
                Check.Equal((ushort)value,row.Attributes.AmplificationValue);
                Check.Equal((byte)forge,row.Attributes.Forge);
                Check.Equal(row.Attributes.Reinforcement,row.Raw119[10]);
                Check.Equal(row.Attributes.AmplificationType,row.Raw119[19]);
                Check.Equal(row.Attributes.AmplificationValue,BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2)));
                Check.Equal(row.Attributes.Forge,row.Raw119[0x57]);
            }
        }
        finally
        {
            await web.StopAsync(default);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",expose);
        }
    }
}
