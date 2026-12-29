using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TunerDeathDeliveryR61
{
    internal static async Task DeliverAsync(IEnumerable<Cn110TunerBattle.Participant> recipients,
        Func<Cn110TunerBattle.Participant,Task> deliver,
        Action<Cn110TunerBattle.Participant,Exception> interrupted)
    {
        foreach (var recipient in recipients)
        {
            try
            {
                await deliver(recipient);
            }
            catch (IOException ex)
            {
                interrupted(recipient,ex);
            }
            catch (OperationCanceledException ex) when (recipient.Connection.Disconnected.IsCancellationRequested)
            {
                interrupted(recipient,ex);
            }
        }
    }
}
