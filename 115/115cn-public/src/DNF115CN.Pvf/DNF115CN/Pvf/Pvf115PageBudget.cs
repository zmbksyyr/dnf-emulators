using System;

namespace DNF115CN.Pvf;

/// <summary>
/// Arithmetic-only page-count budget. This does not modify keys, metadata
/// or PVF bytes, nor imply compatibility with game integrity checks.
/// </summary>
public static class Pvf115PageBudget
{
    public sealed record Result(long OriginalBytes,long AddedBytes,long ProposedBytes,
        int OriginalPages,int ProposedPages,long RemainingInOriginalPages,
        bool ExistingPageCountSufficient,bool FinalGuardRegionComplete);

    public static Result Assess(long originalBytes,long addedBytes)
    {
        if(originalBytes<Pvf115Container.PageGuardSize || addedBytes<0)
            throw new ArgumentOutOfRangeException(nameof(originalBytes));
        long proposal=checked(originalBytes+addedBytes);
        int existing=checked((int)((originalBytes+Pvf115Container.PageSize-1)/Pvf115Container.PageSize));
        int required=checked((int)((proposal+Pvf115Container.PageSize-1)/Pvf115Container.PageSize));
        long free=checked((long)existing*Pvf115Container.PageSize-originalBytes);
        long lastPage=proposal-(long)(required-1)*Pvf115Container.PageSize;
        return new Result(originalBytes,addedBytes,proposal,existing,required,free,
            existing==required,lastPage>=Pvf115Container.PageGuardSize);
    }
}
