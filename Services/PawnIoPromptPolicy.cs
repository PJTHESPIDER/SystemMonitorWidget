using System;
using System_Monitor.Models;

namespace System_Monitor.Services
{
    public sealed record PawnIoPrompt(
        string Text,
        bool IsVisible,
        bool ShowInstallAction,
        bool ShowNotNowAction,
        bool ShowInstalledNotice);

    public static class PawnIoPromptPolicy
    {
        public static readonly TimeSpan DismissalInterval = TimeSpan.FromDays(7);

        public static PawnIoPrompt Resolve(
            PawnIoInstallationState? state,
            DateTimeOffset? dismissedUntilUtc,
            DateTimeOffset now)
        {
            var status = state?.Status ?? PawnIoInstallationStatus.Unknown;
            if (status == PawnIoInstallationStatus.NotInstalled)
            {
                if (dismissedUntilUtc is { } until && until > now)
                    return new PawnIoPrompt(string.Empty, false, false, false, false);

                return new PawnIoPrompt(
                    "CPU temperature needs the PawnIO driver. Install opens the official PawnIO setup program, verifies its SHA-256 and Authenticode signature, and asks Windows for administrator approval. Choose the official edition. A reboot may be required, and installation does not guarantee a temperature reading.",
                    true, true, true, false);
            }

            if (status == PawnIoInstallationStatus.Installed)
            {
                return new PawnIoPrompt(
                    "PawnIO registration was detected. This does not confirm that the driver is ready or that CPU temperature is available.",
                    true, false, false, true);
            }

            return new PawnIoPrompt(string.Empty, false, false, false, false);
        }

        public static DateTimeOffset DismissUntil(DateTimeOffset now) => now + DismissalInterval;
    }
}
