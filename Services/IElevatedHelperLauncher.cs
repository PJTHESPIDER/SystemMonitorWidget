using System.Collections.Generic;
using System.Diagnostics;

namespace System_Monitor.Services
{
    internal sealed record ElevatedHelperLaunchResult(Process? Process, bool WasCancelled, string? FailureReason);

    internal interface IElevatedHelperLauncher
    {
        ElevatedHelperLaunchResult StartElevated(string fileName, IReadOnlyList<string> arguments);
    }
}
