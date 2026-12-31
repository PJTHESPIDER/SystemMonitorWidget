using System;
using System.Threading;

namespace System_Monitor.Services
{
    internal static class WidgetHostCompletionWaiter
    {
        internal static void Wait(ManualResetEvent emptyWidgetListEvent, Func<bool> isEmpty, TimeSpan timeout)
        {
            ArgumentNullException.ThrowIfNull(emptyWidgetListEvent);
            ArgumentNullException.ThrowIfNull(isEmpty);
            if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(timeout));

            while (true)
            {
                emptyWidgetListEvent.WaitOne(timeout);

                // Reset before observing the registry. A deletion after this
                // reset remains signaled; a signal before it corresponds to a
                // removal already visible to the registry check.
                emptyWidgetListEvent.Reset();

                if (isEmpty())
                    return;
            }
        }
    }
}
