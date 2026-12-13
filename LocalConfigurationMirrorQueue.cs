using System;

namespace AltMate;

internal struct LocalConfigurationMirrorQueue
{
    private bool pending;
    private DateTime dueUtc;

    internal void Queue(DateTime now)
    {
        if (pending)
            return;
        pending = true;
        dueUtc = now.AddMilliseconds(250);
    }

    internal bool CanFlush(DateTime now, bool force) => pending && (force || now >= dueUtc);

    internal void Succeeded() => pending = false;

    internal void Retry(DateTime now) => dueUtc = now.AddSeconds(2);
}
