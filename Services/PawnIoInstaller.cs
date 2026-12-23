using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using System_Monitor.Models;

namespace System_Monitor.Services
{
    /// <summary>
    /// Coordinates the download, verification, and launch of the PawnIO installer.
    ///
    /// Responsibilities are separated into:
    /// - Download transport (ITrustedDownloader abstraction, default uses HttpClient)
    /// - File integrity and signature verification
    /// - Installer launch (elevated, via IProcessRunner abstraction)
    /// - Post-install dependency checking (via PawnIoInstallationChecker)
    ///
    /// Does NOT handle the machine-wide setup coordination (mutex, state machine),
    /// which is the responsibility of CpuTemperatureSetupCoordinator.
    /// Does NOT execute an installer if verification fails or is unknown.
    /// </summary>
    public sealed class PawnIoInstaller : IPawnIoInstaller
    {
        private readonly ITrustedDownloader _downloader;
        private readonly IProcessRunner _processRunner;
        private readonly TrustedPawnIoInstaller _descriptor;

        /// <summary>
        /// Creates the installer with explicit dependencies for testing.
        /// The <paramref name="installationChecker"/> parameter is retained for
        /// constructor compatibility but is not used by this class — post-install
        /// verification is the coordinator's responsibility.
        /// </summary>
        public PawnIoInstaller(
            TrustedPawnIoInstaller descriptor,
            ITrustedDownloader downloader,
            IProcessRunner processRunner)
        {
            _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
            _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        }

        /// <summary>
        /// Creates the installer with the default production dependencies.
        /// The caller supplies the trusted descriptor (pinned URL, hash, signer policy).
        /// </summary>
        public PawnIoInstaller(TrustedPawnIoInstaller descriptor)
            : this(descriptor, new TrustedDownloader(), new SystemProcessRunner())
        {
        }

        /// <summary>
        /// Downloads the installer, verifies integrity/signature, launches it
        /// as Administrator, and waits for completion.
        ///
        /// Does NOT verify post-install state — the caller (coordinator)
        /// is responsible for rechecking dependency state after the installer exits.
        /// </summary>
        /// <param name="installerPath">Ignored on first call; download transport manages the path.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Result of the installer launch step.</returns>
        public async Task<PawnIoInstallerLaunchResult> LaunchAsync(
            string installerPath,
            CancellationToken cancellationToken = default)
        {
            // Step 1: Download and verify
            var downloadResult = await _downloader.DownloadAndVerifyAsync(
                _descriptor.Url,
                _descriptor.ExpectedSha256,
                _descriptor.SignerPolicy,
                _descriptor.ExpectedSignerSubject,
                cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                return new PawnIoInstallerLaunchResult
                {
                    Outcome = PawnIoInstallerOutcome.Cancelled,
                    FailureReason = "Download cancelled by user",
                    CompletedAt = DateTimeOffset.UtcNow,
                    WasCancelled = true,
                };
            }

            if (downloadResult.Outcome != PawnIoDownloadOutcome.Verified ||
                downloadResult.FilePath is null)
            {
                return new PawnIoInstallerLaunchResult
                {
                    Outcome = MapDownloadFailure(downloadResult),
                    FailureReason = downloadResult.FailureReason,
                    CompletedAt = DateTimeOffset.UtcNow,
                    WasCancelled = downloadResult.WasCancelled,
                    DownloadOutcome = downloadResult.Outcome,
                };
            }

            // Step 2: Launch the installer as Administrator.
            // The PawnIO installer is a GUI wizard with no documented silent switches.
            // The user must select "Official edition" manually.
            // The verified file's open handle (when provided) is held for the
            // whole launch so the bytes verified cannot be replaced before
            // the elevated process starts; it is disposed in the finally
            // block below, after RunElevatedAsync returns.
            PawnIoInstallerOutcome launchOutcome;
            string? failureReason = null;
            int? exitCode = null;
            try
            {
                var elevatedResult = await _processRunner.RunElevatedAsync(
                    downloadResult.FilePath!,
                    string.Empty,
                    cancellationToken);

                exitCode = elevatedResult.ExitCode;

                if (cancellationToken.IsCancellationRequested || elevatedResult.WasCancelled)
                {
                    launchOutcome = PawnIoInstallerOutcome.Cancelled;
                    failureReason = elevatedResult.FailureReason ?? "User cancelled during installer execution (UAC declined or process killed)";
                }
                else if (exitCode == 0)
                {
                    launchOutcome = PawnIoInstallerOutcome.Exited;
                }
                else if (exitCode == 3010 || elevatedResult.RebootRequired)
                {
                    // 3010 = ERROR_SUCCESS_REBOOT_REQUIRED (common Windows installer exit code)
                    launchOutcome = PawnIoInstallerOutcome.RebootRequired;
                }
                else if (exitCode == 1602)
                {
                    // 1602 = ERROR_INSTALL_USEREXIT (user cancelled)
                    launchOutcome = PawnIoInstallerOutcome.Cancelled;
                    failureReason = "User cancelled the installer";
                }
                else if (exitCode is null)
                {
                    launchOutcome = PawnIoInstallerOutcome.LaunchFailed;
                    failureReason = elevatedResult.FailureReason ?? "Installer process could not be started";
                }
                else
                {
                    launchOutcome = PawnIoInstallerOutcome.Indeterminate;
                    failureReason = $"Installer exited with code {exitCode}";
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                launchOutcome = PawnIoInstallerOutcome.LaunchFailed;
                failureReason = $"Elevation denied or unavailable: {ex.Message}";
            }
            catch (OperationCanceledException)
            {
                launchOutcome = PawnIoInstallerOutcome.Cancelled;
                failureReason = "Operation cancelled";
            }
            catch (Exception ex)
            {
                launchOutcome = PawnIoInstallerOutcome.LaunchFailed;
                failureReason = $"Failed to launch installer: {ex.Message}";
            }
            finally
            {
                // Release the verified handle now that the elevated process
                // has started (or launch has failed). Disposal must precede
                // deletion so the file is not locked.
                try { downloadResult.VerifiedStream?.Dispose(); } catch { }
            }

            // Clean up the downloaded file — it is owned by this operation.
            // We do NOT clean up files we didn't create.
            try
            {
                if (File.Exists(downloadResult.FilePath))
                    File.Delete(downloadResult.FilePath);
            }
            catch (Exception ex)
            {
                // Best-effort cleanup; don't mask the installer outcome.
                DiagnosticLog.Shared.Warning(
                    "PawnIO",
                    "cleanup",
                    "failed",
                    detail: ex.Message);
            }

            return new PawnIoInstallerLaunchResult
            {
                Outcome = launchOutcome,
                ExitCode = exitCode,
                FailureReason = failureReason,
                RebootRequired = launchOutcome == PawnIoInstallerOutcome.RebootRequired,
                CompletedAt = DateTimeOffset.UtcNow,
                WasCancelled = launchOutcome == PawnIoInstallerOutcome.Cancelled,
            };
        }

        private static PawnIoInstallerOutcome MapDownloadFailure(PawnIoDownloadResult result)
        {
            return result.Outcome switch
            {
                PawnIoDownloadOutcome.HashMismatch => PawnIoInstallerOutcome.Indeterminate,
                PawnIoDownloadOutcome.SignatureRejected => PawnIoInstallerOutcome.Indeterminate,
                PawnIoDownloadOutcome.DownloadError => PawnIoInstallerOutcome.LaunchFailed,
                PawnIoDownloadOutcome.Cancelled => PawnIoInstallerOutcome.Cancelled,
                _ => PawnIoInstallerOutcome.LaunchFailed,
            };
        }
    }

    /// <summary>
    /// Default implementation of ITrustedDownloader. Downloads a file from a URL,
    /// verifies its SHA-256 hash, and validates the Authenticode signature if required.
    /// Downloads to a per-user private directory (not shared %TEMP%). Does not execute the file.
    /// </summary>
    public sealed class TrustedDownloader : ITrustedDownloader
    {
        /// <summary>
        /// Base directory for all PawnIO downloads: a per-user private
        /// directory under %LOCALAPPDATA% (falling back to %TEMP% only when
        /// LOCALAPPDATA is unavailable). A unique subdirectory is created
        /// per download operation to isolate concurrent downloads.
        /// </summary>
        private static readonly string BaseDownloadDir = ResolveBaseDownloadDir();

        private static string ResolveBaseDownloadDir()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
                return Path.Combine(localAppData, "SystemMonitor", "PawnIO");
            return Path.Combine(Path.GetTempPath(), "SystemMonitor-PawnIO");
        }

        /// <summary>
        /// Maximum accepted download size. The PawnIO installer is about
        /// 3.3 MB; 16 MiB gives generous headroom for future versions while
        /// bounding disk exhaustion from a hostile or broken endpoint.
        /// Enforced both from Content-Length and on bytes actually read.
        /// </summary>
        public const long MaxDownloadBytes = 16L * 1024 * 1024;

        /// <summary>Overall download timeout (headers + body).</summary>
        public static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

        private const int MaxRedirects = 5;

        // One shared client for the process lifetime: connection pooling
        // without per-call socket exhaustion. Redirects are followed
        // manually (AllowAutoRedirect = false) so every hop can be
        // required to be HTTPS.
        private static readonly HttpClient SharedClient = new HttpClient(
            new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AllowAutoRedirect = false,
            })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        private readonly HttpClient _httpClient;
        private readonly bool _ownsClient;
        private readonly TimeSpan _timeout;
        private readonly long _maxBytes;

        /// <summary>Creates the downloader with the shared production client.</summary>
        public TrustedDownloader()
            : this(SharedClient, ownsClient: false, DownloadTimeout, MaxDownloadBytes)
        {
        }

        /// <summary>
        /// Creates the downloader with an explicit handler (tests inject a
        /// fake <see cref="HttpMessageHandler"/>; no network is used).
        /// </summary>
        public TrustedDownloader(HttpMessageHandler handler, TimeSpan? timeout = null, long? maxBytes = null)
            : this(new HttpClient(handler ?? throw new ArgumentNullException(nameof(handler)))
            {
                Timeout = Timeout.InfiniteTimeSpan,
            }, ownsClient: true, timeout ?? DownloadTimeout, maxBytes ?? MaxDownloadBytes)
        {
        }

        private TrustedDownloader(HttpClient httpClient, bool ownsClient, TimeSpan timeout, long maxBytes)
        {
            _httpClient = httpClient;
            _ownsClient = ownsClient;
            _timeout = timeout;
            _maxBytes = maxBytes;
        }

        /// <summary>
        /// Downloads the file, verifies the SHA-256 hash, and optionally checks
        /// the Authenticode signature.
        ///
        /// Fail-closed: only an explicitly accepted result (hash matches AND
        /// signature valid + signer matches) permits proceeding to elevation.
        /// Any verification error results in SignatureRejected with the file deleted.
        /// </summary>
        public async Task<PawnIoDownloadResult> DownloadAndVerifyAsync(
            string url,
            string expectedSha256,
            SignerValidationPolicy signerPolicy,
            string? expectedSignerSubject,
            CancellationToken cancellationToken = default)
        {
            string? operationDir = null;
            string? filePath = null;
            long? bytesDownloaded = null;
            FileStream? fileStream = null;

            try
            {
                // Create a unique per-operation directory to isolate this
                // download from concurrent operations and prior runs.
                operationDir = Path.Combine(BaseDownloadDir, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(operationDir);

                void CleanupOperationDir()
                {
                    if (operationDir is not null && Directory.Exists(operationDir))
                        try { Directory.Delete(operationDir, true); } catch { }
                }

                // Set directory ACL: only the current user has access.
                // On Windows, Directory.CreateDirectory inherits the parent's
                // ACL. We explicitly set a restrictive ACL to prevent other
                // users (including low-privilege service accounts) from
                // reading or replacing the file after download.
                // Defence in depth only — the single open handle (below) is
                // the primary verify-to-launch protection. A failed ACL step
                // is logged and aborts the install (fail-closed).
                try
                {
                    var dirInfo = new DirectoryInfo(operationDir);
                    dirInfo.SetAccessControl(CreateRestrictedDirectorySecurity());
                }
                catch (Exception ex)
                {
                    DiagnosticLog.Shared.Warning(
                        "PawnIO",
                        "download-acl",
                        "failed",
                        detail: ex.GetType().Name);
                    try { Directory.Delete(operationDir, true); } catch { }
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = "Failed to secure download directory (ACL)",
                        FilePath = null,
                        BytesDownloaded = null,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                var fileName = Path.GetFileName(new Uri(url).AbsolutePath);
                if (string.IsNullOrEmpty(fileName))
                    fileName = "PawnIO_setup.exe";

                // Path.Combine with the operation directory. Path.GetFileName on
                // the URL prevents directory traversal via the URL path.
                filePath = Path.Combine(operationDir, Path.GetFileName(fileName));

                // Guard against path traversal: ensure the resolved path is
                // within the operation directory.
                var fullPath = Path.GetFullPath(filePath);
                if (!fullPath.StartsWith(Path.GetFullPath(operationDir + Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                {
                    CleanupOperationDir();
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = "Invalid file path derived from URL",
                        FilePath = null,
                        BytesDownloaded = null,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                // HTTPS only, including every redirect hop. Redirects are
                // followed manually so a downgrade to HTTP is rejected.
                var requestUri = new Uri(url);
                if (!string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    CleanupOperationDir();
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = "Download URL must use HTTPS",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                // Overall timeout via a linked token; caller cancellation
                // still wins and is reported as Cancelled (see catch below).
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_timeout);
                var downloadToken = timeoutCts.Token;

                HttpResponseMessage? response = null;
                try
                {
                    for (var redirectCount = 0; ; redirectCount++)
                    {
                        response = await _httpClient.GetAsync(
                            requestUri,
                            HttpCompletionOption.ResponseHeadersRead,
                            downloadToken);

                        if (response.StatusCode is System.Net.HttpStatusCode.MovedPermanently
                            or System.Net.HttpStatusCode.Found
                            or System.Net.HttpStatusCode.SeeOther
                            or System.Net.HttpStatusCode.TemporaryRedirect
                            or System.Net.HttpStatusCode.PermanentRedirect)
                        {
                            var location = response.Headers.Location;
                            response.Dispose();
                            response = null;

                            if (location is null || redirectCount >= MaxRedirects)
                            {
                                CleanupOperationDir();
                                return new PawnIoDownloadResult
                                {
                                    Outcome = PawnIoDownloadOutcome.DownloadError,
                                    FailureReason = "Too many redirects",
                                    FilePath = null,
                                    BytesDownloaded = bytesDownloaded,
                                    CompletedAt = DateTimeOffset.UtcNow,
                                    WasCancelled = false,
                                };
                            }

                            requestUri = new Uri(requestUri, location);
                            if (!string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                            {
                                CleanupOperationDir();
                                return new PawnIoDownloadResult
                                {
                                    Outcome = PawnIoDownloadOutcome.DownloadError,
                                    FailureReason = "Redirect to non-HTTPS URL rejected",
                                    FilePath = null,
                                    BytesDownloaded = bytesDownloaded,
                                    CompletedAt = DateTimeOffset.UtcNow,
                                    WasCancelled = false,
                                };
                            }
                            continue;
                        }
                        break;
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Our timeout fired, not the caller's token.
                    response?.Dispose();
                    CleanupOperationDir();
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = $"Download timed out after {_timeout.TotalSeconds:F0}s",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                using var finalResponse = response!;

                if (!finalResponse.IsSuccessStatusCode)
                {
                    CleanupOperationDir();
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = $"HTTP {(int)finalResponse.StatusCode}: {finalResponse.ReasonPhrase}",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = cancellationToken.IsCancellationRequested,
                    };
                }

                // Reject oversize by header before writing anything.
                var contentLength = finalResponse.Content.Headers.ContentLength;
                if (contentLength is { } declared && declared > _maxBytes)
                {
                    CleanupOperationDir();
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = $"Download exceeds maximum size ({declared} > {_maxBytes} bytes)",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                // Phase 1 — write the body with an exclusive write stream
                // while hashing incrementally and enforcing the size cap on
                // bytes actually read (covers missing/lying Content-Length).
                // Any failure deletes the partial file.
                //
                // The write handle is then closed and replaced by a final
                // Read/FileShare.Read handle (phase 2). A ReadWrite handle
                // held across launch would block CreateProcess with
                // ERROR_SHARING_VIOLATION (the loader needs write/delete
                // sharing to map the image); a Read handle does not.
                string streamedHash;
                using (var writeStream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (var contentStream = await finalResponse.Content.ReadAsStreamAsync(downloadToken))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), downloadToken)) > 0)
                    {
                        total += read;
                        if (total > _maxBytes)
                        {
                            try { File.Delete(filePath); } catch { }
                            CleanupOperationDir();
                            return new PawnIoDownloadResult
                            {
                                Outcome = PawnIoDownloadOutcome.DownloadError,
                                FailureReason = $"Download exceeds maximum size ({_maxBytes} bytes)",
                                FilePath = null,
                                BytesDownloaded = total,
                                CompletedAt = DateTimeOffset.UtcNow,
                                WasCancelled = false,
                            };
                        }
                        incremental.AppendData(buffer, 0, read);
                        await writeStream.WriteAsync(buffer.AsMemory(0, read), downloadToken);
                    }
                    bytesDownloaded = total;
                    streamedHash = Convert.ToHexString(incremental.GetHashAndReset()).ToLowerInvariant();
                    await writeStream.FlushAsync(downloadToken);
                }

                // Phase 2 — open the final read handle. This is THE handle
                // held from verification through launch: re-hash through it,
                // pass it as hFile to WinVerifyTrust, and keep it open until
                // the elevated process has started. FileShare.Read denies
                // other writers, so verified bytes cannot be replaced.
                fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

                string actualHash;
                using (var sha = SHA256.Create())
                {
                    var hashBytes = await sha.ComputeHashAsync(fileStream, cancellationToken);
                    actualHash = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
                }

                // Step 1: Verify SHA-256 hash against the trusted descriptor.
                // Both the streamed hash and the re-hash through the final
                // handle must match the pin; any mismatch aborts.
                if (!string.Equals(actualHash, streamedHash, StringComparison.Ordinal)
                    || !string.Equals(actualHash, expectedSha256?.ToLowerInvariant(), StringComparison.Ordinal))
                {
                    // Hash mismatch — delete the file (fail-closed: no unverified file persists).
                    fileStream.Dispose();
                    fileStream = null;
                    try { File.Delete(filePath); } catch { }
                    CleanupOperationDir();

                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.HashMismatch,
                        FailureReason = $"SHA-256 mismatch: expected {expectedSha256}, got {actualHash}",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                // Step 2: Verify Authenticode signature if required by the policy,
                // passing the same open handle as hFile.
                if (signerPolicy == SignerValidationPolicy.RequireSigned)
                {
                    var handle = fileStream.SafeFileHandle.DangerousGetHandle();
                    var sigResult = VerifyAuthenticodeSignature(filePath, handle, expectedSignerSubject);
                    if (!sigResult.IsValid)
                    {
                        // Signature rejected — delete the file (fail-closed).
                        fileStream.Dispose();
                        fileStream = null;
                        try { File.Delete(filePath); } catch { }
                        CleanupOperationDir();

                        return new PawnIoDownloadResult
                        {
                            Outcome = PawnIoDownloadOutcome.SignatureRejected,
                            FailureReason = sigResult.Detail,
                            FilePath = null,
                            BytesDownloaded = bytesDownloaded,
                            CompletedAt = DateTimeOffset.UtcNow,
                            WasCancelled = false,
                        };
                    }
                }

                // Both checks passed — return the verified file path AND the
                // still-open handle. Ownership of the stream transfers to the
                // caller (PawnIoInstaller), which keeps it open until the
                // elevated process has started, then disposes and deletes.
                var verifiedStream = fileStream;
                fileStream = null;
                return new PawnIoDownloadResult
                {
                    Outcome = PawnIoDownloadOutcome.Verified,
                    FilePath = filePath,
                    VerifiedStream = verifiedStream,
                    FailureReason = null,
                    BytesDownloaded = bytesDownloaded,
                    CompletedAt = DateTimeOffset.UtcNow,
                    WasCancelled = false,
                };
            }
            catch (OperationCanceledException)
            {
                // Clean up partial download
                fileStream?.Dispose();
                if (filePath is not null && File.Exists(filePath))
                    try { File.Delete(filePath); } catch { }
                if (operationDir is not null && Directory.Exists(operationDir))
                    try { Directory.Delete(operationDir, true); } catch { }

                if (!cancellationToken.IsCancellationRequested)
                {
                    // The download timeout fired, not the caller's token.
                    return new PawnIoDownloadResult
                    {
                        Outcome = PawnIoDownloadOutcome.DownloadError,
                        FailureReason = $"Download timed out after {_timeout.TotalSeconds:F0}s",
                        FilePath = null,
                        BytesDownloaded = bytesDownloaded,
                        CompletedAt = DateTimeOffset.UtcNow,
                        WasCancelled = false,
                    };
                }

                return new PawnIoDownloadResult
                {
                    Outcome = PawnIoDownloadOutcome.Cancelled,
                    FailureReason = "Download cancelled",
                    FilePath = null,
                    BytesDownloaded = bytesDownloaded,
                    CompletedAt = DateTimeOffset.UtcNow,
                    WasCancelled = true,
                };
            }
            catch (Exception ex)
            {
                fileStream?.Dispose();
                if (filePath is not null && File.Exists(filePath))
                    try { File.Delete(filePath); } catch { }
                if (operationDir is not null && Directory.Exists(operationDir))
                    try { Directory.Delete(operationDir, true); } catch { }

                return new PawnIoDownloadResult
                {
                    Outcome = PawnIoDownloadOutcome.DownloadError,
                    FailureReason = ex.Message,
                    FilePath = null,
                    BytesDownloaded = bytesDownloaded,
                    CompletedAt = DateTimeOffset.UtcNow,
                    WasCancelled = false,
                };
            }
        }

        /// <summary>
        /// Creates a <see cref="DirectorySecurity"/> that grants full control
        /// only to the current user and removes all inherited access. This
        /// prevents other users or service accounts from reading or replacing
        /// the downloaded file after verification completes.
        /// </summary>
        /// <remarks>
        /// Defence in depth only: the single open file handle held from
        /// download through launch is the primary verify-to-launch
        /// protection. If setting this ACL fails, the caller logs the
        /// failure and aborts the install (fail-closed).
        /// </remarks>
        private static System.Security.AccessControl.DirectorySecurity CreateRestrictedDirectorySecurity()
        {
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            if (sid is null)
                return new System.Security.AccessControl.DirectorySecurity();

            var acl = new System.Security.AccessControl.DirectorySecurity();
            acl.SetOwner(sid);
            // Grant full control to the current user only.
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var rule = new System.Security.AccessControl.FileSystemAccessRule(
                sid,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Allow);
            acl.AddAccessRule(rule);
            return acl;
        }

        #region WinVerifyTrust P/Invoke

        // WinVerifyTrust action GUID for generic Authenticode verification.
        // WINTRUST_ACTION_GENERIC_VERIFY_V2 verifies the Authenticode signature
        // on a PE file, checking hash integrity, signature validity, chain
        // trust, and revocation status.
        // Ref: https://learn.microsoft.com/en-us/windows/win32/api/wintrust/nf-wintrust-winverifytrust
        // {00AAC56B-CD44-11D0-8CC2-00C04FC295EE} per softpub.h.
        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 =
            new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

        // WinVerifyTrust HRESULTs. Values verified against winerror.h
        // (Windows SDK 10.0.18362.0, shared/winerror.h):
        //   TRUST_E_PROVIDER_UNKNOWN        0x800B0001
        //   TRUST_E_SUBJECT_FORM_UNKNOWN    0x800B0003
        //   TRUST_E_NOSIGNATURE             0x800B0100
        //   TRUST_E_BAD_DIGEST              0x80096010
        //   TRUST_E_CERT_SIGNATURE          0x80096004
        //   TRUST_E_BASIC_CONSTRAINTS       0x80096019
        //   CERT_E_EXPIRED                  0x800B0101
        //   CERT_E_UNTRUSTEDROOT            0x800B0109
        //   CERT_E_CHAINING                 0x800B010A
        //   CERT_E_REVOKED                  0x800B010C
        //   CERT_E_CN_NO_MATCH              0x800B010F
        //   CERT_E_UNTRUSTEDCA              0x800B0112
        private const int ERROR_SUCCESS = 0;
        private const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
        private const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
        private const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
        private const int TRUST_E_BAD_DIGEST = unchecked((int)0x80096010);
        private const int TRUST_E_CERT_SIGNATURE = unchecked((int)0x80096004);
        private const int TRUST_E_BASIC_CONSTRAINTS = unchecked((int)0x80096019);
        private const int CERT_E_EXPIRED = unchecked((int)0x800B0101);
        private const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109);
        private const int CERT_E_CHAINING = unchecked((int)0x800B010A);
        private const int CERT_E_REVOKED = unchecked((int)0x800B010C);
        private const int CERT_E_CN_NO_MATCH = unchecked((int)0x800B010F);
        private const int CERT_E_UNTRUSTEDCA = unchecked((int)0x800B0112);

        // WTD_ constants (wintrust.h). Values are the documented SDK constants:
        // WTD_UI_ALL = 1, WTD_UI_NONE = 2; WTD_REVOKE_NONE = 0,
        // WTD_REVOKE_WHOLECHAIN = 1 (fdwRevocationChecks); WTD_CHOICE_FILE = 1;
        // WTD_STATEACTION_IGNORE = 0, WTD_STATEACTION_VERIFY = 1,
        // WTD_STATEACTION_CLOSE = 2.
        private const uint WTD_UI_NONE = 2;
        private const uint WTD_REVOKE_WHOLECHAIN = 1;
        private const uint WTD_CHOICE_FILE = 1;
        private const uint WTD_STATEACTION_VERIFY = 1;
        private const uint WTD_STATEACTION_CLOSE = 2;

        // WINTRUST_FILE_INFO — describes the file to verify (used when
        // dwUnionChoice = WTD_CHOICE_FILE). Layout per wintrust.h:
        //   DWORD cbStruct; LPCWSTR pcwszFilePath; HANDLE hFile; GUID* pgKnownSubject;
        // Ref: https://learn.microsoft.com/en-us/windows/win32/api/wintrust/ns-wintrust-wintrust_file_info
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        // WINTRUST_DATA — top-level structure passed to WinVerifyTrust.
        // Layout per wintrust.h:
        //   DWORD cbStruct; LPVOID pPolicyCallbackData; LPVOID pSIPClientData;
        //   DWORD dwUIChoice; DWORD fdwRevocationChecks; DWORD dwUnionChoice;
        //   union { WINTRUST_FILE_INFO* pFile; ... };
        //   DWORD dwStateAction; HANDLE hWVTStateData; WCHAR* pwszURLReference;
        //   DWORD dwProvFlags; DWORD dwUIContext;
        //   WINTRUST_SIGNATURE_SETTINGS* pSignatureSettings;
        // The union is represented by the single pFile pointer field; only
        // WTD_CHOICE_FILE is used here.
        // Ref: https://learn.microsoft.com/en-us/windows/win32/api/wintrust/ns-wintrust-wintrust_data
        [StructLayout(LayoutKind.Sequential)]
        internal struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", SetLastError = true, ExactSpelling = true)]
        private static extern int WinVerifyTrust(
            IntPtr hwnd,
            ref Guid actionId,
            ref WINTRUST_DATA data);

        #endregion

        /// <summary>
        /// Verifies the Authenticode signature of an executable file on Windows
        /// using WinVerifyTrust with WINTRUST_ACTION_GENERIC_VERIFY_V2.
        ///
        /// This is the production Authenticode verifier — it validates the actual
        /// signed executable, not just the certificate. It follows Microsoft's
        /// documented PE-signature verification pattern:
        /// https://learn.microsoft.com/en-us/windows/win32/seccrypto/strong-naming-and-authenticode
        ///
        /// Trust-state lifecycle:
        /// - dwStateAction is WTD_STATEACTION_VERIFY (1) for the verification
        ///   call, and WTD_STATEACTION_CLOSE (2) is always issued in a finally
        ///   block with the returned hWVTStateData, releasing provider state.
        ///   The WINTRUST_FILE_INFO structure is allocated with
        ///   Marshal.AllocHGlobal and freed in the same finally block.
        ///
        /// Validation API: WinVerifyTrust (wintrust.dll)
        /// - WINTRUST_ACTION_GENERIC_VERIFY_V2: verifies the Authenticode
        ///   signature on a PE file, checking hash integrity, signature validity,
        ///   chain trust, and revocation status.
        /// - WTD_UI_NONE: disables all interactive trust UI — verification is
        ///   silent. No certificate trust dialogs or UAC prompts are shown.
        /// - WTD_REVOKE_WHOLECHAIN (fdwRevocationChecks = 1): checks revocation
        ///   for the entire chain (online CRL/OCSP). This is fail-closed — if
        ///   revocation servers are unreachable (offline), verification fails
        ///   with a revocation error and the installer is not launched.
        ///
        /// Trust policy: only HRESULT 0 (ERROR_SUCCESS) from WinVerifyTrust
        /// is treated as a valid signature. All other HRESULTs (including
        /// TRUST_E_NOSIGNATURE, CERT_E_UNTRUSTEDROOT, etc.) are treated as
        /// verification failures.
        ///
        /// Validated-signer binding:
        /// - WinVerifyTrust validates the primary Authenticode signature against
        ///   the OS trust policy. Only ERROR_SUCCESS is accepted.
        /// - After WinVerifyTrust success, the signer DN is extracted via
        ///   LoadAuthenticodeSigner (metadata read only) and
        ///   compared to expectedSignerSubject. Whole-file SHA-256 pinning
        ///   (checked before signature verification) independently binds the
        ///   file bytes to a known artifact.
        /// - See GetSignerSubjectFromCert XML docs for multi-signature limitation.
        ///
        /// Fail-closed: only Valid + SignerMatch permits proceeding to elevation.
        ///
        /// Limitations:
        /// - Requires Windows. On non-Windows, returns SignatureRejected.
        /// - Revocation checking is online-only (WTD_REVOKE_WHOLECHAIN in
        ///   fdwRevocationChecks). If CRL/OCSP endpoints are unreachable
        ///   (offline), verification fails (fail-closed) and no launch occurs.
        /// - Does not verify timestamp info — a cert revoked after signing
        ///   is not detected via timestamp. See GetSignerSubjectFromCert docs.
        /// - Does not validate certificate thumbprint; DN matching only.
        /// - If multiple signatures are present, WinVerifyTrust validates the
        ///   primary signature. The signer DN is extracted from the same cert
        ///   context. Whole-file SHA-256 pinning provides the primary artifact
        ///   binding.
        /// - Tests cannot exercise real Authenticode verification (no controlled
        ///   signed fixture; tests run on non-Windows CI). All signature outcome
        ///   tests use FakeTrustedDownloader to simulate results.
        /// </summary>
        internal static (bool IsValid, string Detail, X509SignatureStatus Status, int HResult) VerifyAuthenticodeSignature(
            string filePath,
            string? expectedSignerSubject)
        {
            // Authenticode verification requires the Windows WinVerifyTrust API.
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return (false, "Authenticode signature verification requires Windows",
                    X509SignatureStatus.VerificationError, unchecked((int)0x80070032));
            }

            if (!File.Exists(filePath))
            {
                return (false, $"File not found: {filePath}",
                    X509SignatureStatus.VerificationError, unchecked((int)0x80070002));
            }

            return VerifyAuthenticodeSignature(filePath, IntPtr.Zero, expectedSignerSubject);
        }

        internal static (bool IsValid, string Detail, X509SignatureStatus Status, int HResult) VerifyAuthenticodeSignature(
            string filePath,
            IntPtr fileHandle,
            string? expectedSignerSubject)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return (false, "Authenticode signature verification requires Windows",
                    X509SignatureStatus.VerificationError, unchecked((int)0x80070032));
            }

            var fileData = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath,
                hFile = fileHandle,
                pgKnownSubject = IntPtr.Zero,
            };

            // Allocate unmanaged memory for WINTRUST_FILE_INFO so WinVerifyTrust
            // can read it through the pFile union pointer. The memory must
            // remain valid for the duration of the WinVerifyTrust calls.
            var fileDataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            IntPtr stateHandle = IntPtr.Zero;
            try
            {
                Marshal.StructureToPtr(fileData, fileDataPtr, fDeleteOld: false);

                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    pPolicyCallbackData = IntPtr.Zero,
                    pSIPClientData = IntPtr.Zero,
                    dwUIChoice = WTD_UI_NONE,
                    fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                    dwUnionChoice = WTD_CHOICE_FILE,
                    pFile = fileDataPtr,
                    dwStateAction = WTD_STATEACTION_VERIFY,
                    hWVTStateData = IntPtr.Zero,
                    pwszURLReference = IntPtr.Zero,
                    dwProvFlags = 0,
                    dwUIContext = 0,
                    pSignatureSettings = IntPtr.Zero,
                };

                var actionId = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                var result = WinVerifyTrust(IntPtr.Zero, ref actionId, ref data);
                stateHandle = data.hWVTStateData;

                if (result == ERROR_SUCCESS)
                {
                    // Signature is valid and trusted. Now verify the signer identity.
                    var signerSubject = GetSignerSubjectFromCert(filePath);

                    if (!string.IsNullOrEmpty(expectedSignerSubject))
                    {
                        if (!string.Equals(NormalizeSubject(signerSubject), NormalizeSubject(expectedSignerSubject), StringComparison.OrdinalIgnoreCase))
                        {
                            return (false,
                                $"Signer subject mismatch: expected '{expectedSignerSubject}', got '{signerSubject}'",
                                X509SignatureStatus.SignerMismatch, result);
                        }
                    }

                    return (true, string.Empty, X509SignatureStatus.Valid, result);
                }

                // Map HRESULT to structured status.
                var status = MapWinVerifyTrustResult(result);
                return (false, $"Signature verification failed: {GetWinVerifyTrustMessage(result)} (HRESULT 0x{result:X8})", status, result);
            }
            finally
            {
                // Always close provider state, even on failure.
                if (stateHandle != IntPtr.Zero)
                {
                    try
                    {
                        var closeData = new WINTRUST_DATA
                        {
                            cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                            pPolicyCallbackData = IntPtr.Zero,
                            pSIPClientData = IntPtr.Zero,
                            dwUIChoice = WTD_UI_NONE,
                            fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                            dwUnionChoice = WTD_CHOICE_FILE,
                            pFile = fileDataPtr,
                            dwStateAction = WTD_STATEACTION_CLOSE,
                            hWVTStateData = stateHandle,
                            pwszURLReference = IntPtr.Zero,
                            dwProvFlags = 0,
                            dwUIContext = 0,
                            pSignatureSettings = IntPtr.Zero,
                        };
                        var closeAction = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                        WinVerifyTrust(IntPtr.Zero, ref closeAction, ref closeData);
                    }
                    catch
                    {
                        // Best-effort close; do not mask the verification result.
                    }
                }

                Marshal.FreeHGlobal(fileDataPtr);
            }
        }

        /// <summary>
        /// Extracts the signer's Distinguished Name from the authenticated
        /// certificate embedded in a signed PE file.
        ///
        /// <para>
        /// This is a read-only metadata operation — it does NOT re-validate the
        /// signature chain; WinVerifyTrust has already confirmed the signature
        /// is valid and trusted at the system level.
        /// </para>
        ///
        /// <para>
        /// <strong>Validated-signer binding limitation:</strong> When a file has
        /// multiple Authenticode signatures, <c>LoadAuthenticodeSigner</c>
        /// returns the first signer certificate in the PKCS#7 store. This is not
        /// guaranteed to be the same signature that WinVerifyTrust validated as
        /// the primary signature. However, the whole-file SHA-256 pinning
        /// (checked before signature verification) independently binds the file
        /// bytes to a specific known artifact. A file that passes SHA-256
        /// pinning and WinVerifyTrust with WINTRUST_ACTION_GENERIC_VERIFY_V2
        /// is the expected artifact with a trusted signature. The signer DN
        /// check provides an additional publisher-identity confirmation layer
        /// on top of this.
        /// </para>
        ///
        /// <para>
        /// <strong>Timestamp policy:</strong> WinVerifyTrust with
        /// <c>WTD_REVOKE_WHOLECHAIN</c> evaluates revocation based on the
        /// current state of the certificate chain — it checks whether any
        /// certificate in the chain has been revoked as of the verification
        /// time. It does NOT inspect embedded timestamp information. A
        /// certificate that was valid at signing time but revoked later
        /// after the signature was created (and not timestamped) will fail
        /// revocation checking and be rejected (fail-closed). The application
        /// does not add any separate timestamp requirement — the OS trust
        /// policy's revocation evaluation is the sole timestamp-relevant check.
        /// </para>
        /// </summary>
        /// <summary>
        /// Normalizes a distinguished name for comparison: collapses all
        /// whitespace runs (including the newlines produced by
        /// <c>SubjectName.Format(true)</c>) to single spaces and removes
        /// spaces around commas, so the multi-line and single-line forms
        /// of the same DN compare equal.
        /// </summary>
        internal static string NormalizeSubject(string? subject)
        {
            if (string.IsNullOrWhiteSpace(subject))
                return string.Empty;

            var chars = new System.Text.StringBuilder(subject.Length);
            var pendingSpace = false;
            foreach (var c in subject)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = chars.Length > 0;
                    continue;
                }
                if (c == ',')
                {
                    chars.Append(',');
                    pendingSpace = false;
                    continue;
                }
                if (pendingSpace)
                {
                    chars.Append(' ');
                    pendingSpace = false;
                }
                chars.Append(c);
            }
            return chars.ToString().Trim();
        }

        private static X509Certificate2 LoadAuthenticodeSigner(string path)
        {
            if (X509Certificate2.GetCertContentType(path) != X509ContentType.Authenticode)
                throw new InvalidOperationException("File is not Authenticode-signed.");

#pragma warning disable SYSLIB0057 // No loader exists for Authenticode signers
            return new X509Certificate2(path);
#pragma warning restore SYSLIB0057
        }

        private static string GetSignerSubjectFromCert(string filePath)
        {
            try
            {
                // LoadAuthenticodeSigner extracts the embedded PKCS#7 signer
                // certificate after checking the content type. This is a
                // metadata read only — WinVerifyTrust has already validated
                // the full chain and revocation status.
                using var cert = LoadAuthenticodeSigner(filePath);
                // cert.Subject is the single-line DN form matching the
                // pinned descriptor; SubjectName.Format(true) is multi-line
                // with reversed component order and would never match.
                return cert.Subject ?? string.Empty;
            }
            catch
            {
                // If we cannot extract the signer, return empty. The signer
                // check is only performed when expectedSignerSubject is provided.
                return string.Empty;
            }
        }

        /// <summary>
        /// Maps WinVerifyTrust HRESULTs to the structured verification status.
        /// </summary>
        private static X509SignatureStatus MapWinVerifyTrustResult(int hresult)
        {
            return hresult switch
            {
                TRUST_E_NOSIGNATURE => X509SignatureStatus.NotSigned,
                TRUST_E_SUBJECT_FORM_UNKNOWN => X509SignatureStatus.NotSigned,
                TRUST_E_PROVIDER_UNKNOWN => X509SignatureStatus.VerificationError,
                TRUST_E_BAD_DIGEST => X509SignatureStatus.Invalid,
                TRUST_E_CERT_SIGNATURE => X509SignatureStatus.Invalid,
                CERT_E_UNTRUSTEDCA => X509SignatureStatus.UntrustedChain,
                CERT_E_UNTRUSTEDROOT => X509SignatureStatus.UntrustedRoot,
                CERT_E_CHAINING => X509SignatureStatus.UntrustedChain,
                CERT_E_EXPIRED => X509SignatureStatus.Invalid,
                CERT_E_REVOKED => X509SignatureStatus.Invalid,
                CERT_E_CN_NO_MATCH => X509SignatureStatus.SignerMismatch,
                TRUST_E_BASIC_CONSTRAINTS => X509SignatureStatus.Invalid,
                _ => X509SignatureStatus.VerificationError,
            };
        }

        private static string GetWinVerifyTrustMessage(int hresult)
        {
            return hresult switch
            {
                ERROR_SUCCESS => "Success",
                TRUST_E_PROVIDER_UNKNOWN => "Trust provider unknown (TRUST_E_PROVIDER_UNKNOWN)",
                TRUST_E_SUBJECT_FORM_UNKNOWN => "Subject form unknown (TRUST_E_SUBJECT_FORM_UNKNOWN)",
                TRUST_E_NOSIGNATURE => "No signature present (TRUST_E_NOSIGNATURE)",
                TRUST_E_BAD_DIGEST => "Bad digest (TRUST_E_BAD_DIGEST)",
                TRUST_E_CERT_SIGNATURE => "Certificate signature error (TRUST_E_CERT_SIGNATURE)",
                CERT_E_UNTRUSTEDCA => "Untrusted certificate authority (CERT_E_UNTRUSTEDCA)",
                CERT_E_UNTRUSTEDROOT => "Untrusted root (CERT_E_UNTRUSTEDROOT)",
                CERT_E_CHAINING => "Certificate chaining error (CERT_E_CHAINING)",
                CERT_E_EXPIRED => "Certificate expired (CERT_E_EXPIRED)",
                CERT_E_REVOKED => "Certificate revoked (CERT_E_REVOKED)",
                CERT_E_CN_NO_MATCH => "Certificate CN does not match (CERT_E_CN_NO_MATCH)",
                TRUST_E_BASIC_CONSTRAINTS => "Basic constraints error (TRUST_E_BASIC_CONSTRAINTS)",
                _ => $"HRESULT 0x{hresult:X8}",
            };
        }
    }

    /// <summary>
    /// Structured result of Authenticode signature verification.
    /// </summary>
    internal enum X509SignatureStatus
    {
        /// <summary>Signature is valid and signer matches.</summary>
        Valid,

        /// <summary>File has no embedded Authenticode signature.</summary>
        NotSigned,

        /// <summary>Signature is present but invalid (tampered or malformed).</summary>
        Invalid,

        /// <summary>Certificate chain does not root in a trusted root CA.</summary>
        UntrustedRoot,

        /// <summary>Certificate chain contains errors (expired, CTL issues, etc.).</summary>
        UntrustedChain,

        /// <summary>Certificate is valid but the signer subject does not match the expected value.</summary>
        SignerMismatch,

        /// <summary>Verification could not be completed (exception, non-Windows platform, etc.).</summary>
        VerificationError,
    }
}
