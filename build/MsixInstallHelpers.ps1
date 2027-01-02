function Get-MsixSignerCertificate {
    param([Parameter(Mandatory = $true)][string] $PackagePath)

    # SignedCms is part of System.Security in Windows PowerShell 5.1. PowerShell
    # 7 uses the standalone Pkcs assembly instead.
    if ($PSVersionTable.PSEdition -eq "Desktop") {
        Add-Type -AssemblyName System.Security
    }
    else {
        Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $signatureEntry = $zip.Entries | Where-Object { $_.FullName -eq "AppxSignature.p7x" } | Select-Object -First 1
        if (-not $signatureEntry) {
            throw "AppxSignature.p7x is missing from $PackagePath."
        }

        $signatureStream = $signatureEntry.Open()
        try {
            $signatureBytes = New-Object byte[] ([int]$signatureEntry.Length)
            $offset = 0
            while ($offset -lt $signatureBytes.Length) {
                $read = $signatureStream.Read($signatureBytes, $offset, $signatureBytes.Length - $offset)
                if ($read -le 0) { break }
                $offset += $read
            }
        }
        finally { $signatureStream.Dispose() }

        $cms = New-Object System.Security.Cryptography.Pkcs.SignedCms
        try {
            $cms.Decode($signatureBytes)
        }
        catch {
            # Some AppxSignature.p7x variants prepend a four-byte package
            # signature header before the DER-encoded CMS message.
            if ($signatureBytes.Length -le 4) { throw }
            $cms = New-Object System.Security.Cryptography.Pkcs.SignedCms
            $cmsBytes = New-Object byte[] ($signatureBytes.Length - 4)
            [Array]::Copy($signatureBytes, 4, $cmsBytes, 0, $cmsBytes.Length)
            $cms.Decode($cmsBytes)
        }
        if ($cms.SignerInfos.Count -eq 0 -or -not $cms.SignerInfos[0].Certificate) {
            throw "Cannot determine the signing certificate from $PackagePath."
        }
        return $cms.SignerInfos[0].Certificate
    }
    finally { $zip.Dispose() }
}

function Get-LocalMachineTrustedPeopleThumbprints {
    $trustedPeople = New-Object System.Security.Cryptography.X509Certificates.X509Store(
        [System.Security.Cryptography.X509Certificates.StoreName]::TrustedPeople,
        [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    try {
        $trustedPeople.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
        return @($trustedPeople.Certificates | ForEach-Object { $_.Thumbprint })
    }
    finally { $trustedPeople.Close() }
}

function Test-CertificateProfileValidForCodeSigning {
    param([Parameter(Mandatory = $true)]
        [DateTime] $NotBefore,
        [DateTime] $NotAfter,
        [bool] $HasEkuExtension,
        [string[]] $EnhancedKeyUsageOids = @()
    )

    $now = [DateTime]::UtcNow
    if ($now -lt $NotBefore.ToUniversalTime() -or $now -gt $NotAfter.ToUniversalTime()) {
        return $false
    }

    # An absent EKU extension means no purpose restriction. If an EKU is
    # present, it must explicitly allow code signing.
    if ($HasEkuExtension -and $EnhancedKeyUsageOids -notcontains "1.3.6.1.5.5.7.3.3") {
        return $false
    }

    return $true
}

function Test-CertificateValidForCodeSigning {
    param([Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate)

    $ekuExtension = $Certificate.Extensions |
        Where-Object { $_.Oid.Value -eq "2.5.29.37" } |
        Select-Object -First 1
    $ekuOids = @()
    if ($ekuExtension) {
        $eku = [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]$ekuExtension
        $ekuOids = @($eku.EnhancedKeyUsages | ForEach-Object { $_.Value })
    }

    return Test-CertificateProfileValidForCodeSigning `
        -NotBefore $Certificate.NotBefore -NotAfter $Certificate.NotAfter `
        -HasEkuExtension ($null -ne $ekuExtension) -EnhancedKeyUsageOids $ekuOids
}

function New-MsixMachineCertificateChain {
    # The Boolean constructor selects the LocalMachine chain engine. Without
    # it, X509Chain can honor roots trusted only by the current user, while
    # MSIX deployment still rejects the package on this machine.
    return [System.Security.Cryptography.X509Certificates.X509Chain]::new($true)
}

function Test-CertificateChainTrusted {
    param([Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate)

    if (-not (Test-CertificateValidForCodeSigning -Certificate $Certificate)) { return $false }

    $chain = New-MsixMachineCertificateChain
    try {
        $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
        [void]$chain.ChainPolicy.ApplicationPolicy.Add("1.3.6.1.5.5.7.3.3") # Code signing
        return $chain.Build($Certificate)
    }
    finally { $chain.Dispose() }
}

function Test-MsixSigningCertificateTrusted {
    param(
        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
        [string[]] $TrustedPeopleThumbprints
    )

    # Validate the signer itself before either trust route. In particular,
    # TrustedPeople membership must not let expired or wrong-EKU signers pass.
    if (-not (Test-CertificateValidForCodeSigning -Certificate $Certificate)) { return $false }

    if (-not $PSBoundParameters.ContainsKey("TrustedPeopleThumbprints")) {
        $TrustedPeopleThumbprints = Get-LocalMachineTrustedPeopleThumbprints
    }
    $chainTrusted = $false
    if ($TrustedPeopleThumbprints -notcontains $Certificate.Thumbprint) {
        # A normal CA-issued signing certificate is trusted through its chain;
        # the leaf certificate need not itself be copied into TrustedPeople.
        $chainTrusted = Test-CertificateChainTrusted -Certificate $Certificate
    }

    return Test-MsixSignerTrustState -SignerThumbprint $Certificate.Thumbprint `
        -TrustedPeopleThumbprints $TrustedPeopleThumbprints -ChainTrusted $chainTrusted
}

function Test-MsixSignerTrustState {
    param(
        [Parameter(Mandatory = $true)][string] $SignerThumbprint,
        [string[]] $TrustedPeopleThumbprints = @(),
        [bool] $ChainTrusted = $false
    )

    return ($TrustedPeopleThumbprints -contains $SignerThumbprint) -or $ChainTrusted
}

function Assert-MsixSigningCertificateTrusted {
    param(
        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
        [Parameter(Mandatory = $true)][string] $InstallCertPath,
        [Parameter(Mandatory = $true)][string] $OutputFolder
    )

    if (-not (Test-MsixSigningCertificateTrusted -Certificate $Certificate)) {
        throw "Package signing certificate $($Certificate.Thumbprint) is not trusted on this machine (not found in LocalMachine\TrustedPeople and no valid code-signing chain).`nFix: Open PowerShell as Administrator and run:`n  & `"$InstallCertPath`" -OutputFolder `"$OutputFolder`""
    }
}

function Invoke-MsixPackageReplacement {
    param(
        [Parameter(Mandatory = $true)][string] $PackagePath,
        [Parameter(Mandatory = $true)][string] $PackageName,
        [Parameter(Mandatory = $true)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2] $SigningCertificate,
        [Parameter(Mandatory = $true)][string] $InstallCertPath,
        [Parameter(Mandatory = $true)][string] $OutputFolder
    )

    # This assertion must remain ahead of all package removal calls: a failed
    # trust check must never strand the user without the installed package.
    Assert-MsixSigningCertificateTrusted -Certificate $SigningCertificate `
        -InstallCertPath $InstallCertPath -OutputFolder $OutputFolder
    Write-Host "Package signing certificate is trusted on this machine."

    $existing = Get-AppxPackage -Name $PackageName -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host "Removing existing package: $($existing.PackageFullName)"
        try {
            Remove-AppxPackage -Package $existing.PackageFullName -ErrorAction Stop
        }
        catch {
            throw "Remove-AppxPackage failed: $($_.Exception.Message)"
        }
        Write-Host "Removed."
    }

    try {
        Add-AppxPackage -Path $PackagePath -ErrorAction Stop
    }
    catch {
        throw "Add-AppxPackage failed: $($_.Exception.Message)"
    }
}
