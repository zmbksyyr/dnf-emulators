namespace Serve100.Game;

// Server operation policy, not a PVF duration. Fixed dates survive process restarts.
public sealed record LocalBattlePassSchedule(long StartsAt,long EndsAt)
{
    public static LocalBattlePassSchedule Disabled {get;}=new(0,0);
    public void Validate()
    {
        if(this==Disabled)return;
        if(StartsAt<=0||EndsAt<=StartsAt||EndsAt>int.MaxValue)
            throw new InvalidDataException("Battle Pass requires ordered native signed Unix-second dates");
    }
    public bool Active(DateTimeOffset now)=>StartsAt>0&&now.ToUnixTimeSeconds()>=StartsAt&&now.ToUnixTimeSeconds()<EndsAt;
    public void RequireActive(DateTimeOffset now)
    {
        Validate();
        if(!Active(now))throw new InvalidDataException("Battle Pass season is outside its configured opening period");
    }
}
