# Installs Hyperglide on THIS PC so that it can also read and operate windows that run as administrator (UIAccess).
# Windows grants that only to a program that is signed by someone this PC trusts and lies in Program Files. So this makes a certificate
# for signing programs only, signs the build with it, deletes its private key (nobody can sign anything else with it), and asks Windows
# once to trust the certificate and to install. Run it again for every update. Undo: uninstall Hyperglide and remove
# "Hyperglide on this PC" from the trusted root certificates of the computer (certlm.msc).
# With -Previous it puts back the build that was installed before the last one, without building. Settings and data stay; Settings > Control goes back to an earlier copy of those.
#Requires -Version 7
param([switch]$Previous)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$subject = 'CN=Hyperglide on this PC'
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
$setup = "$root\artifacts\release\Hyperglide-$version-this-pc-setup.exe"
$public = "$root\artifacts\release\Hyperglide-$version-this-pc.cer"
$before = "$root\artifacts\previous"

if ($Previous) {
    ($setup, $public) = ("$before\setup.exe", "$before\signer.cer")
    if (-not (Test-Path $setup) -or -not (Test-Path $public)) { throw 'there is no previous build' }
}
else {
# What is installed now, to go back to. Only a build that Windows really runs: every build has a certificate of its own, so that finds it whatever its version.
$running = Get-AuthenticodeSignature "$env:ProgramFiles\Hyperglide\Hyperglide.exe" -ErrorAction SilentlyContinue
if ($running.SignerCertificate) {
    $signer = Get-ChildItem "$root\artifacts\release\Hyperglide-*-this-pc.cer" -ErrorAction SilentlyContinue | Where-Object {
        [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadCertificateFromFile($_.FullName).Thumbprint -eq $running.SignerCertificate.Thumbprint } | Select-Object -First 1
    $installer = $signer ? ($signer.FullName -replace '\.cer$', '-setup.exe') : $null
    if ($installer -and (Test-Path $installer)) {
        New-Item -ItemType Directory $before -Force | Out-Null
        Copy-Item $installer "$before\setup.exe" -Force
        Copy-Item $signer.FullName "$before\signer.cer" -Force
    }
    else { Write-Warning "The installer of the installed build isn't in artifacts\release: -Previous keeps going back to $((Test-Path "$before\setup.exe") ? 'an older build' : 'nothing')." }
}

$certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyUsage DigitalSignature -TextExtension '2.5.29.19={critical}{text}ca=false' -NotAfter (Get-Date).AddYears(10)
try {
    & "$PSScriptRoot\build.ps1" -Certificate $certificate
    [IO.File]::WriteAllBytes($public, $certificate.RawData)
}
finally {
    Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
    # Windows keeps a copy of a new self-signed certificate among the intermediate ones.
    Get-ChildItem Cert:\CurrentUser\CA | Where-Object Thumbprint -eq $certificate.Thumbprint | Remove-Item
}
}

# What runs as administrator comes from a folder only administrators can change, and only if it is still what was built here.
# Only what Windows itself brings: a module folder of the user's must not be searched.
$asAdministrator = @"
`$ErrorActionPreference = 'Stop'
`$env:PSModulePath = "`$env:SystemRoot\System32\WindowsPowerShell\v1.0\Modules"
`$at = Join-Path `$env:ProgramFiles 'Hyperglide-setup'
`$stage = 21
function Read-Hash(`$file) { `$s = [IO.File]::OpenRead(`$file); try { [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash(`$s)).Replace('-', '') } finally { `$s.Dispose() } }
`$store = New-Object Security.Cryptography.X509Certificates.X509Store 'Root', 'LocalMachine'
try {
    if (Test-Path -LiteralPath `$at) { Remove-Item -LiteralPath `$at -Recurse -Force }
    New-Item -ItemType Directory `$at | Out-Null
    `$stage = 22
    Copy-Item -LiteralPath '$($setup.Replace("'", "''"))' "`$at\setup.exe"
    Copy-Item -LiteralPath '$($public.Replace("'", "''"))' "`$at\signer.cer"
    `$stage = 23
    if ((Read-Hash "`$at\setup.exe") -ne '$((Get-FileHash $setup).Hash)' -or (Read-Hash "`$at\signer.cer") -ne '$((Get-FileHash $public).Hash)') { throw 'changed' }
    `$stage = 24
    `$signer = New-Object Security.Cryptography.X509Certificates.X509Certificate2 "`$at\signer.cer"
    `$store.Open('ReadWrite')
    `$store.Add(`$signer)
    `$stage = 25
    `$done = (Start-Process "`$at\setup.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru).ExitCode
    if (`$done -ne 0) { throw 'setup' }
    `$stage = 26
    foreach (`$c in @(`$store.Certificates)) { if (`$c.Subject -eq '$subject' -and `$c.Thumbprint -ne `$signer.Thumbprint) { `$store.Remove(`$c) } }
    `$stage = 0
}
catch { if (`$stage -eq 25) { `$store.Remove(`$signer) } }
finally { `$store.Close(); Remove-Item -LiteralPath `$at -Recurse -Force -ErrorAction SilentlyContinue }
exit `$stage
"@
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($asAdministrator))
$shell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$elevated = Start-Process $shell "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand $encoded" -Verb RunAs -Wait -PassThru
if ($elevated.ExitCode -ne 0) { throw "the installation failed ($($elevated.ExitCode))" }

$installed = "$env:ProgramFiles\Hyperglide\Hyperglide.exe"
$signature = Get-AuthenticodeSignature $installed
if ($signature.Status -ne 'Valid') { throw "Windows doesn't trust the signature: $($signature.StatusMessage)" }
# The copy for this user only has served its time. Settings and data stay where they are.
$old = "$env:LOCALAPPDATA\Programs\Hyperglide\unins000.exe"
if (Test-Path $old) { Start-Process $old '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait }
# Through the helper: from a terminal that runs as administrator, Hyperglide would become one too.
& "$env:ProgramFiles\Hyperglide\Hyperglide.Start.exe" --shell "" $installed "" --login | Out-Null
if ($LASTEXITCODE) { throw "Hyperglide couldn't be started ($LASTEXITCODE)" }
"Installed $installed, signed by $($signature.SignerCertificate.Subject) ($($signature.SignerCertificate.Thumbprint))"
