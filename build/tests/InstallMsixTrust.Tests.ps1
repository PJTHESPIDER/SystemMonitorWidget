. (Join-Path (Split-Path -Parent $PSScriptRoot) "MsixInstallHelpers.ps1")

Describe "MSIX signing-certificate trust guard" {
    $signer = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2

    It "never removes or installs when the signer is untrusted" {
        Mock Test-MsixSigningCertificateTrusted { return $false }
        Mock Get-AppxPackage { return [pscustomobject]@{ PackageFullName = "test_package" } }
        Mock Remove-AppxPackage {}
        Mock Add-AppxPackage {}

        $thrownMessage = $null
        try {
            Invoke-MsixPackageReplacement -PackagePath "candidate.msix" -PackageName "test.package" `
                -SigningCertificate $signer -InstallCertPath "install-cert.ps1" -OutputFolder "msix-output"
        }
        catch { $thrownMessage = $_.Exception.Message }
        $thrownMessage | Should Match 'not trusted on this machine'

        Assert-MockCalled Test-MsixSigningCertificateTrusted -Times 1
        Assert-MockCalled Remove-AppxPackage -Times 0
        Assert-MockCalled Add-AppxPackage -Times 0
    }

    It "removes the installed package and proceeds when the signer is trusted" {
        Mock Test-MsixSigningCertificateTrusted { return $true }
        Mock Get-AppxPackage { return [pscustomobject]@{ PackageFullName = "test.package_1.0.0.0_x64__test" } }
        Mock Remove-AppxPackage {}
        Mock Add-AppxPackage {}

        Invoke-MsixPackageReplacement -PackagePath "candidate.msix" -PackageName "test.package" `
            -SigningCertificate $signer -InstallCertPath "install-cert.ps1" -OutputFolder "msix-output"

        Assert-MockCalled Test-MsixSigningCertificateTrusted -Times 1
        Assert-MockCalled Remove-AppxPackage -Times 1
        Assert-MockCalled Add-AppxPackage -Times 1
    }

    It "accepts a valid CA chain when the signer leaf is not in TrustedPeople" {
        Test-MsixSignerTrustState -SignerThumbprint "ca-signer" -TrustedPeopleThumbprints @() `
            -ChainTrusted $true | Should Be $true
    }

    It "accepts a signer explicitly trusted in LocalMachine TrustedPeople" {
        Test-MsixSignerTrustState -SignerThumbprint "trusted-signer" `
            -TrustedPeopleThumbprints @("trusted-signer") -ChainTrusted $false | Should Be $true
    }

    It "loads the signing assembly and reads the signer from the real MSIX" {
        $packagePath = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) `
            "build/msix-output/SystemMonitor.msix"
        (Test-Path -LiteralPath $packagePath) | Should Be $true

        $realSigner = Get-MsixSignerCertificate -PackagePath $packagePath
        $realSigner | Should Not BeNullOrEmpty
        $realSigner.Subject | Should Match "CN=Developer"
    }

    It "rejects an expired certificate even if it appears in TrustedPeople" {
        $now = [DateTime]::UtcNow
        Test-CertificateProfileValidForCodeSigning -NotBefore $now.AddDays(-10) `
            -NotAfter $now.AddDays(-1) -HasEkuExtension $true `
            -EnhancedKeyUsageOids @("1.3.6.1.5.5.7.3.3") | Should Be $false
    }

    It "rejects a currently valid certificate whose EKU excludes code signing" {
        $now = [DateTime]::UtcNow
        Test-CertificateProfileValidForCodeSigning -NotBefore $now.AddDays(-1) `
            -NotAfter $now.AddDays(10) -HasEkuExtension $true `
            -EnhancedKeyUsageOids @("1.3.6.1.5.5.7.3.1") | Should Be $false
    }
}
