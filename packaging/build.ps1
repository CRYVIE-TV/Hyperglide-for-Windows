# Builds the release and its installer: artifacts\release\Hyperglide-<version>-setup.exe
# -Certificate: a code signing certificate this PC trusts, for a build that may operate administrator windows (UIAccess), here only.
param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$inno = '6.7.3'
$innoHash = 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4' # Of the whole package: what lies beside the compiler goes into the installer.
$out = "$root\artifacts\release"; $app = $Certificate ? "$out\app-this-pc" : "$out\app"
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
$more = @()
if ($Certificate) {
    $manifest = "$root\artifacts\app.uiaccess.manifest"
    $text = (Get-Content "$root\src\Hyperglide.App\app.manifest" -Raw).Replace('uiAccess="false"', 'uiAccess="true"')
    if ($text -notmatch 'uiAccess="true"') { throw 'no uiAccess in app.manifest' }
    Set-Content $manifest $text -NoNewline
    $more = @("-p:HyperglideManifest=$manifest")
}
dotnet publish "$root\src\Hyperglide.App" -c Release -r win-x64 --self-contained true -p:SelfContained=true -p:DebugType=none --artifacts-path "$root\artifacts\$($Certificate ? 'publish-this-pc' : 'publish')" @more -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'publish failed' }
# Whisper.net brings the libraries of every system.
Get-ChildItem "$app\runtimes" -Recurse -Directory | Where-Object Name -Match '^(linux|osx|macos|android|ios|win-(arm64|x86))' | ForEach-Object { if (Test-Path $_.FullName) { Remove-Item $_.FullName -Recurse -Force } }
Copy-Item "$root\LICENSE", "$root\THIRD_PARTY_NOTICES.md" $app
if ($Certificate) {
    foreach ($exe in "$app\Hyperglide.exe", "$app\Hyperglide.Start.exe", "$app\Hyperglide.Avatar.exe") {
        $signed = Set-AuthenticodeSignature $exe $Certificate -HashAlgorithm SHA256
        if ($signed.SignerCertificate.Thumbprint -ne $Certificate.Thumbprint) { throw "signing failed: $($signed.StatusMessage)" }
    }
}
$tool = "$root\artifacts\tools\innosetup-$inno"
if (-not (Test-Path $tool)) {
    New-Item -ItemType Directory -Force $tool | Out-Null
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$inno/tools.innosetup.$inno.nupkg" -OutFile "$tool.zip"
    if ((Get-FileHash "$tool.zip").Hash -ne $innoHash) { Remove-Item "$tool.zip", $tool -Recurse -Force; throw 'The Inno Setup package is not the expected one.' }
    Expand-Archive "$tool.zip" $tool
}
$iscc = (Get-ChildItem $tool -Recurse -Filter ISCC.exe | Select-Object -First 1).FullName
$signature = Get-AuthenticodeSignature $iscc
"ISCC signature: $($signature.Status) $($signature.SignerCertificate.Subject)"
if ($signature.Status -ne 'Valid') { throw 'The Inno Setup compiler is not signed as expected.' }
$local = $Certificate ? @("/DAdministratorWindows") : @()
& $iscc /Qp @local "/DVersion=$version" "/DSource=$app" "/DOutput=$out" "$PSScriptRoot\hyperglide.iss"
if ($LASTEXITCODE) { throw 'installer failed' }
Get-Item "$out\Hyperglide-$version$($Certificate ? '-this-pc' : '')-setup.exe" | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB) } }, @{ n = 'SHA256'; e = { (Get-FileHash $_).Hash } } | Format-List
