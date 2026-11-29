using System;

namespace System_Monitor.Models
{
    /// <summary>
    /// Policy for validating the Authenticode signature of the PawnIO installer.
    /// </summary>
    public enum SignerValidationPolicy
    {
        /// <summary>Require a valid Authenticode signature from the expected signer.</summary>
        RequireSigned,

        /// <summary>Only verify the SHA-256 hash — no signature check.</summary>
        HashOnly,
    }

    /// <summary>
    /// Trusted descriptor for the PawnIO installer download and launch.
    ///
    /// Contains the approved URL, expected version, SHA-256 hash, and
    /// signer-validation policy. These values are pinned (hardcoded) and
    /// must not be inferred from runtime data.
    ///
    /// The SHA-256 hash matches the official 2.2.0 release metadata as
    /// reported by the GitHub release API (https://api.github.com/repos/namazso/PawnIO.Setup/releases/tags/2.2.0).
    /// The signer subject (E=admin@namazso.eu, CN=namazso.eu, O=namazso, L=Debrecen, C=HU)
    /// and thumbprint (F380DCC9F706E2756A5047B832FFE719E1BC35F5) were observed
    /// on the local fixture (build/pawnio_install/PawnIO_setup.exe) but have
    /// not been confirmed by the vendor.
    /// </summary>
    public sealed record TrustedPawnIoInstaller
    {
        /// <summary>The exact version this descriptor is for.</summary>
        public string Version { get; init; } = string.Empty;

        /// <summary>
        /// The approved download URL on the official GitHub releases page.
        /// Pinned: https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe
        /// </summary>
        public string Url { get; init; } = string.Empty;

        /// <summary>
        /// Expected SHA-256 hash of the downloaded file.
        /// Pinned value: 1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032
        ///
        /// Provenance: matches the official GitHub release asset digest for 2.2.0.
        /// </summary>
        public string ExpectedSha256 { get; init; } = string.Empty;

        /// <summary>
        /// Expected Authenticode signer subject.
        /// Pinned value: E=admin@namazso.eu, CN=namazso.eu, O=namazso, L=Debrecen, C=HU
        ///
        /// Provenance: observed on the local fixture; not confirmed by the vendor.
        /// </summary>
        public string ExpectedSignerSubject { get; init; } = string.Empty;

        /// <summary>The signer validation policy to apply.</summary>
        public SignerValidationPolicy SignerPolicy { get; init; }

        /// <summary>
        /// The filename to extract from the URL for the downloaded file.
        /// </summary>
        public string FileName => System.IO.Path.GetFileName(new Uri(Url).AbsolutePath);
    }
}
