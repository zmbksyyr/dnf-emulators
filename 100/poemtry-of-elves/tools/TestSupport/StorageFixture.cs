using System.Text.Json;
using FreshRoot;

namespace TestSupport;
public sealed class StorageFixture : IDisposable
{
    private readonly TestDatabase? _pg;
    private readonly string _root;
    public string State => Path.Combine(_root,"state");
    public AppConfig Cfg {get;}
    public FileLog Log {get;}
    public StorageFixture(bool postgres,string name)
    {
        if(postgres)_pg=new TestDatabase(name);
        _root=_pg?.Root??Directory.CreateTempSubdirectory(name+"-").FullName;
        Directory.CreateDirectory(State);
        Cfg=_pg?.Cfg??new AppConfig{Database=new AppConfig.DbConfig{Host="127.0.0.1",Port=1}};
        Log=_pg?.Log??new FileLog(_root);
    }
    public CharStore Open()=>new(Cfg,Log,_root);
    public CharStore Seed(CharRow[] rows)
    {
        if(_pg!=null)_pg.Seed(rows);
        else File.WriteAllText(Path.Combine(State,"store.json"),JsonSerializer.Serialize(new {Characters=rows}));
        return Open();
    }
    public void Dispose()
    {
        if(_pg!=null)_pg.Dispose();
        else Directory.Delete(_root,true);
    }
}
