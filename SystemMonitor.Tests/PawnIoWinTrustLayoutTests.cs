using System;
using System.IO;
using System.Runtime.InteropServices;
using System_Monitor.Services;
using Xunit;

namespace SystemMonitor.Tests;

/// <summary>
/// Layout tests for the hand-written WINTRUST_DATA / WINTRUST_FILE_INFO
/// structs. Expected sizes/offsets are derived from the documented
/// wintrust.h layout and verified against Marshal.SizeOf/OffsetOf on the
/// running architecture (x64 in CI/dev; x86 values asserted conditionally).
/// </summary>
public sealed class PawnIoWinTrustLayoutTests
{
    [Fact]
    public void WinTrustData_SizeMatchesSdkLayout()
    {
        var size = Marshal.SizeOf<TrustedDownloader.WINTRUST_DATA>();
        if (IntPtr.Size == 8)
            Assert.Equal(88, size);
        else
            Assert.Equal(52, size);
    }

    [Fact]
    public void WinTrustFileInfo_SizeMatchesSdkLayout()
    {
        var size = Marshal.SizeOf<TrustedDownloader.WINTRUST_FILE_INFO>();
        if (IntPtr.Size == 8)
            Assert.Equal(32, size);
        else
            Assert.Equal(16, size);
    }

    [Fact]
    public void WinTrustData_OffsetsMatchSdkLayout()
    {
        // x64 offsets: cbStruct 0, pPolicyCallbackData 8, pSIPClientData 16,
        // dwUIChoice 24, fdwRevocationChecks 28, dwUnionChoice 32, pFile 40,
        // dwStateAction 48, hWVTStateData 56, pwszURLReference 64,
        // dwProvFlags 72, dwUIContext 76, pSignatureSettings 80.
        // x86 offsets: cbStruct 0, pPolicyCallbackData 4, pSIPClientData 8,
        // dwUIChoice 12, fdwRevocationChecks 16, dwUnionChoice 20, pFile 24,
        // dwStateAction 28, hWVTStateData 32, pwszURLReference 36,
        // dwProvFlags 40, dwUIContext 44, pSignatureSettings 48.
        if (IntPtr.Size == 8)
        {
            Assert.Equal(0, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.cbStruct)));
            Assert.Equal(8, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pPolicyCallbackData)));
            Assert.Equal(16, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pSIPClientData)));
            Assert.Equal(24, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUIChoice)));
            Assert.Equal(28, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.fdwRevocationChecks)));
            Assert.Equal(32, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUnionChoice)));
            Assert.Equal(40, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pFile)));
            Assert.Equal(48, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwStateAction)));
            Assert.Equal(56, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.hWVTStateData)));
            Assert.Equal(64, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pwszURLReference)));
            Assert.Equal(72, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwProvFlags)));
            Assert.Equal(76, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUIContext)));
            Assert.Equal(80, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pSignatureSettings)));
        }
        else
        {
            Assert.Equal(0, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.cbStruct)));
            Assert.Equal(4, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pPolicyCallbackData)));
            Assert.Equal(8, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pSIPClientData)));
            Assert.Equal(12, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUIChoice)));
            Assert.Equal(16, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.fdwRevocationChecks)));
            Assert.Equal(20, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUnionChoice)));
            Assert.Equal(24, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pFile)));
            Assert.Equal(28, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwStateAction)));
            Assert.Equal(32, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.hWVTStateData)));
            Assert.Equal(36, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pwszURLReference)));
            Assert.Equal(40, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwProvFlags)));
            Assert.Equal(44, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.dwUIContext)));
            Assert.Equal(48, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_DATA>(nameof(TrustedDownloader.WINTRUST_DATA.pSignatureSettings)));
        }
    }

    [Fact]
    public void WinTrustFileInfo_OffsetsMatchSdkLayout()
    {
        // x64: cbStruct 0, pcwszFilePath 8, hFile 16, pgKnownSubject 24.
        // x86: cbStruct 0, pcwszFilePath 4, hFile 8, pgKnownSubject 12.
        if (IntPtr.Size == 8)
        {
            Assert.Equal(0, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.cbStruct)));
            Assert.Equal(8, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.pcwszFilePath)));
            Assert.Equal(16, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.hFile)));
            Assert.Equal(24, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.pgKnownSubject)));
        }
        else
        {
            Assert.Equal(0, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.cbStruct)));
            Assert.Equal(4, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.pcwszFilePath)));
            Assert.Equal(8, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.hFile)));
            Assert.Equal(12, (int)Marshal.OffsetOf<TrustedDownloader.WINTRUST_FILE_INFO>(nameof(TrustedDownloader.WINTRUST_FILE_INFO.pgKnownSubject)));
        }
    }
}

/// <summary>
/// A <see cref="FactAttribute"/> that skips with a reason when not running
/// on Windows, or when the real PawnIO installer cannot be located
/// (neither <c>SYSTEMMONITOR_PAWNIO_SETUP</c> nor
/// <c>build/pawnio_install/PawnIO_setup.exe</c> under the repo root).
/// </summary>
public sealed class PawnIoSetupFactAttribute : FactAttribute
{
    public PawnIoSetupFactAttribute()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Skip = "WinVerifyTrust integration test requires Windows.";
        }
        else if (PawnIoWinTrustIntegrationTests.ResolveSetupPath() is null)
        {
            Skip = "PawnIO_setup.exe not found (set SYSTEMMONITOR_PAWNIO_SETUP or place it at build/pawnio_install/PawnIO_setup.exe).";
        }
    }
}

/// <summary>
/// Windows-only integration tests against the real PawnIO installer.
/// Exact WinVerifyTrust codes (winerror.h): real = 0 (ERROR_SUCCESS),
/// tampered = 0x80096010 (TRUST_E_BAD_DIGEST),
/// unsigned = 0x800B0100 (TRUST_E_NOSIGNATURE).
/// </summary>
public sealed class PawnIoWinTrustIntegrationTests
{
    internal static string? ResolveSetupPath()
    {
        var env = Environment.GetEnvironmentVariable("SYSTEMMONITOR_PAWNIO_SETUP");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;

        // Walk up from the test assembly location to find the repo root
        // (the directory containing build/pawnio_install/PawnIO_setup.exe).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "build", "pawnio_install", "PawnIO_setup.exe");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return null;
    }

    private static string RequireSetupPath() =>
        ResolveSetupPath() ?? throw new InvalidOperationException(
            "PawnIO_setup.exe not found; the PawnIoSetupFact attribute should have skipped this test.");

    // Revocation checking (WTD_REVOKE_WHOLECHAIN) needs network access to
    // CRL/OCSP endpoints; exclude with --filter "Category!=OnlineRevocation"
    // when offline. Offline failure surfaces as a revocation HRESULT in
    // Detail, distinguishable from signature errors.
    [PawnIoSetupFact]
    [Trait("Category", "OnlineRevocation")]
    public void RealInstaller_VerifiesSuccessfully()
    {
        var path = RequireSetupPath();

        // Signer identity must match the pinned descriptor subject, not
        // just be a valid signature.
        var result = TrustedDownloader.VerifyAuthenticodeSignature(
            path, "E=admin@namazso.eu, CN=namazso.eu, O=namazso, L=Debrecen, C=HU");
        Assert.True(result.IsValid, $"Expected valid signature with matching signer, got HRESULT 0x{result.HResult:X8}: {result.Detail}");
        Assert.Equal(0, result.HResult);
    }

    [PawnIoSetupFact]
    public void TamperedCopy_FailsVerification()
    {
        var path = RequireSetupPath();

        var tampered = Path.Combine(Path.GetTempPath(), $"PawnIO_tampered_{Guid.NewGuid():N}.exe");
        try
        {
            File.Copy(path, tampered);
            // Flip a byte in the middle of the file (inside signed content).
            using (var fs = new FileStream(tampered, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                fs.Seek(fs.Length / 2, SeekOrigin.Begin);
                var b = fs.ReadByte();
                fs.Seek(-1, SeekOrigin.Current);
                fs.WriteByte((byte)(b ^ 0xFF));
            }

            var result = TrustedDownloader.VerifyAuthenticodeSignature(tampered, null);
            Assert.False(result.IsValid, $"Expected tampered file to fail, got HRESULT 0x{result.HResult:X8}");
            // TRUST_E_BAD_DIGEST (winerror.h).
            Assert.Equal(unchecked((int)0x80096010), result.HResult);
        }
        finally
        {
            try { if (File.Exists(tampered)) File.Delete(tampered); } catch { }
        }
    }

    [PawnIoSetupFact]
    public void UnsignedFile_FailsVerification()
    {
        _ = RequireSetupPath();

        // Use a copy of a known-unsigned PE: this test assembly is built
        // locally without Authenticode signing (NotSigned). The .NET test
        // host (testhost.exe) is Microsoft-signed, so it cannot be used.
        var unsigned = Path.Combine(Path.GetTempPath(), $"PawnIO_unsigned_{Guid.NewGuid():N}.exe");
        try
        {
            var asmPath = typeof(PawnIoWinTrustIntegrationTests).Assembly.Location;
            if (!string.IsNullOrEmpty(asmPath) && File.Exists(asmPath))
            {
                File.Copy(asmPath, unsigned, overwrite: true);
            }
            else
            {
                File.WriteAllBytes(unsigned, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });
            }

            var result = TrustedDownloader.VerifyAuthenticodeSignature(unsigned, null);
            Assert.False(result.IsValid, $"Expected unsigned file to fail, got HRESULT 0x{result.HResult:X8}");
            // TRUST_E_NOSIGNATURE (winerror.h).
            Assert.Equal(unchecked((int)0x800B0100), result.HResult);
        }
        finally
        {
            try { if (File.Exists(unsigned)) File.Delete(unsigned); } catch { }
        }
    }
}
