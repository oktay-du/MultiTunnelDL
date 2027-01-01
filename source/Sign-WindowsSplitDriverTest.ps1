param(
    [string]$Driver = (Join-Path $PSScriptRoot 'dist/WindowsSplitDriver/MultiTunnelDL-Split.sys'),
    [string]$Destination = (Join-Path $PSScriptRoot 'dist/WindowsSplitDriver/TestSigned'),
    [string]$KitVersion = '10.0.26100.0'
)
$ErrorActionPreference = 'Stop'
$signtool = Join-Path ${env:ProgramFiles(x86)} "Windows Kits/10/bin/$KitVersion/x64/signtool.exe"
if (!(Test-Path -LiteralPath $signtool -PathType Leaf)) { throw 'SignTool is missing from the Windows SDK.' }
$source = (Resolve-Path -LiteralPath $Driver).ProviderPath
$destinationPath = [IO.Path]::GetFullPath($Destination)
$signed = Join-Path $destinationPath 'MultiTunnelDL-Split-Test.sys'
$public = Join-Path $destinationPath 'MultiTunnelDL-Split-Test.cer'
if ([string]::Equals($source, $signed, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Select the unsigned input file. Input and output must be different.'
}
New-Item -ItemType Directory -Force -Path $destinationPath | Out-Null
$staged = Join-Path $destinationPath ("MultiTunnelDL-Split-" + [Guid]::NewGuid().ToString('N') + '.sys')
$certificate = $null
try {
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=MultiTunnelDL Split Driver Test Only' `
        -CertStoreLocation 'Cert:/CurrentUser/My' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 `
        -KeyExportPolicy NonExportable -NotAfter ([DateTime]::Now.AddDays(90))
    Copy-Item -LiteralPath $source -Destination $staged
    & $signtool sign /fd SHA256 /s My /sha1 $certificate.Thumbprint $staged
    if ($LASTEXITCODE -ne 0) { throw 'SignTool could not embed the test signature.' }

    $signature = Get-AuthenticodeSignature -LiteralPath $staged
    if ($signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint -or
        $signature.Status -in @('NotSigned', 'HashMismatch', 'NotSupportedFileFormat', 'Incompatible')) {
        throw 'The embedded signature does not correspond to the generated test certificate.'
    }

    [IO.File]::WriteAllBytes($public, $certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    Move-Item -LiteralPath $staged -Destination $signed -Force
    [pscustomobject]@{
        Driver = $signed
        PublicCertificate = $public
        Signer = $certificate.Subject
        WindowsTrustStatus = $signature.Status
        SHA256 = (Get-FileHash -LiteralPath $signed -Algorithm SHA256).Hash
    }
}
finally {
    if ($certificate) {
        $certificatePath = 'Cert:/CurrentUser/My/' + $certificate.Thumbprint
        Remove-Item -LiteralPath $certificatePath -DeleteKey
    }
    if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
}
