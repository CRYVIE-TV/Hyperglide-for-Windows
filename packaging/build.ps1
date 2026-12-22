# Builds the release and its installer: artifacts\release\Hyperglide-<version>-setup.exe
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$inno = '6.7.3'
$out = "$root\artifacts\release"; $app = "$out\app"
$version = ([xml](Get-Content "$root\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$root\src\Hyperglide.App" -c Release -r win-x64 --self-contained true -p:SelfContained=true -p:DebugType=none --artifacts-path "$root\artifacts\publish" -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'publish failed' }
# Whisper.net brings the libraries of every system.
Get-ChildItem "$app\runtimes" -Recurse -Directory | Where-Object Name -Match '^(linux|osx|macos|android|ios|win-(arm64|x86))' | ForEach-Object { if (Test-Path $_.FullName) { Remove-Item $_.FullName -Recurse -Force } }
Copy-Item "$root\LICENSE", "$root\THIRD_PARTY_NOTICES.md" $app
$tool = "$root\artifacts\tools\innosetup-$inno"
if (-not (Test-Path $tool)) {
    New-Item -ItemType Directory -Force $tool | Out-Null
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$inno/tools.innosetup.$inno.nupkg" -OutFile "$tool.zip"
    Expand-Archive "$tool.zip" $tool
}
$iscc = (Get-ChildItem $tool -Recurse -Filter ISCC.exe | Select-Object -First 1).FullName
$signature = Get-AuthenticodeSignature $iscc
"ISCC signature: $($signature.Status) $($signature.SignerCertificate.Subject)"
if ($signature.Status -ne 'Valid') { throw 'The Inno Setup compiler is not signed as expected.' }
& $iscc /Qp "/DVersion=$version" "/DSource=$app" "/DOutput=$out" "$PSScriptRoot\hyperglide.iss"
if ($LASTEXITCODE) { throw 'installer failed' }
Get-Item "$out\Hyperglide-$version-setup.exe" | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB) } }, @{ n = 'SHA256'; e = { (Get-FileHash $_).Hash } } | Format-List
