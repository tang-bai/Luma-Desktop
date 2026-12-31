#requires -Version 7.0
param([switch]$NoRestore, [switch]$PrepareOnly)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $tools = Join-Path $PSScriptRoot '.tools'
    $out = Join-Path $PSScriptRoot 'dist'
    New-Item -ItemType Directory -Force $tools,$out | Out-Null
    function Confirm-Artifact($file,$sha) {
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $sha) {
            throw "Unexpected SHA256 for $file. Verify the upstream version."
        }
    }
    function Get-Artifact($url,$file,$sha) {
        if (!(Test-Path -LiteralPath $file)) {
            curl.exe -fsSL --retry 3 $url -o "$file.tmp"
            if ($LASTEXITCODE) { throw "Download failed for $file" }
            Confirm-Artifact "$file.tmp" $sha
            Move-Item -LiteralPath "$file.tmp" -Destination $file
        }
        Confirm-Artifact $file $sha
    }
    function Expand-Tool($zip,$destination) {
        New-Item -ItemType Directory -Force $destination | Out-Null
        tar.exe -xf $zip -C $destination
        if ($LASTEXITCODE) { throw "Extraction failed for $zip" }
    }

    $dotnet = "$tools\dotnet.exe"
    if (!(Test-Path $dotnet)) {
        Get-Artifact 'https://dotnetcli.blob.core.windows.net/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' "$tools\sdk.zip" 'D88229E853E254122027AF63A802D62BBC70E3E83779B1A7ADFEBB00DEF9C794'
        Expand-Tool "$tools\sdk.zip" $tools
    }
    $iscc = "$tools\is\tools\ISCC.exe"
    if (!(Test-Path $iscc)) {
        Get-Artifact 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' "$tools\is.zip" 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
        Expand-Tool "$tools\is.zip" "$tools\is"
    }
    Confirm-Artifact $iscc '0A8757031B33777E4C9CBFFEE40F11A5062B36D25CBE144C1DB73B6102B80AD7'
    if (!(Test-Path "$tools\mpv\libmpv-2.dll")) {
        Get-Artifact 'https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261210/mpv-dev-x86_64-20261210-git-afd386480c.7z' "$tools\mpv.7z" '9F7CB0C52E4E1297AA5AB2E33FE59273B81646A8D93B9361042D8D4C875D3AF5'
        Get-Artifact 'https://github.com/ip7z/7zip/releases/download/26.04/7zr.exe' "$tools\7zr.exe" '256FECA8E274E5DA655E2A284FABAFD9F554365EB164862089DACD4E8276D282'
        & "$tools\7zr.exe" x "$tools\mpv.7z" "-o$tools\mpv" -y
        if ($LASTEXITCODE) { throw '7zr failed' }
    }
    Confirm-Artifact "$tools\mpv\libmpv-2.dll" '0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A'
    if ($PrepareOnly) { return }

    $version = ([xml](Get-Content src/Luma.csproj -Raw)).Project.PropertyGroup.Version
    $name = "Luma-$version"
    $stage = Join-Path $tools ("build-" + [guid]::NewGuid().ToString("N"))
    $app = "$stage\Luma"
    $code = "$stage\source"
    New-Item -ItemType Directory -Force $app,"$code\src","$code\tests" | Out-Null
    if (!$NoRestore) {
        & $dotnet restore src/Luma.csproj --locked-mode -r win-x64 -p:SelfContained=true
        if ($LASTEXITCODE) {throw 'Restore failed'}
    }
    & $dotnet publish src/Luma.csproj --no-restore -c Release -r win-x64 --self-contained true -p:DebugType=None -o $app
    if ($LASTEXITCODE) {throw 'Publish failed'}
    $shaders = "$app\assets\a4k"
    $pin = [regex]::Match((Get-Content src/VideoEnhancer.cs -Raw),'ManifestHash="([A-F0-9]{64})"').Groups[1].Value
    Confirm-Artifact "$shaders\SHA256SUMS.txt" $pin
    foreach ($line in Get-Content "$shaders\SHA256SUMS.txt") {
        $sha,$file = $line -split '  '
        Confirm-Artifact "$shaders\$file" $sha
    }
    foreach ($file in 'Luma.exe','Luma.dll','luma.ico','libmpv-2.dll','coreclr.dll','libSkiaSharp.dll','logo.png','SQLitePCLRaw.provider.winsqlite3.dll') {
        if (!(Test-Path "$app\$file")) { throw "Missing publish item $file" }
    }
    Copy-Item LICENSE,README.md,packaging/THIRD-PARTY.md,packaging/SOURCE-OFFER.md $app
    Copy-Item packaging/licenses "$app\licenses" -Recurse
    Copy-Item "$tools\is\tools\license.txt" "$app\licenses\InnoSetup.txt"
    $assets = Get-Content src/obj/project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $cache = @($assets.packageFolders.Keys)[0]
    $deps = Get-Content "$app\Luma.deps.json" -Raw | ConvertFrom-Json -AsHashtable
    $inventory = foreach($key in $deps.libraries.Keys) {
        $id,$v = $key.Split('/')
        if ($id -eq 'Luma') { continue }
        $id = $id -replace '^runtimepack\.',''
        $package = Join-Path $cache "$id\$v"
        if (!(Test-Path $package)) { throw "Missing runtime dependency $id $v" }
        foreach ($doc in (Get-ChildItem -File $package | Where-Object Name -Match '^(LICENSE|LICENCE|COPYING|NOTICE|THIRD-PARTY)')) {
            Copy-Item $doc.FullName "$app\licenses\$id-$($doc.Name)"
        }
        $metadata = ([xml](Get-Content -Raw "$package\$id.nuspec")).package.metadata
        $lic = $metadata.SelectSingleNode("*[local-name()='license']")
        "$id $v $(${lic}?.InnerText) https://www.nuget.org/packages/$id/$v"
    }
    $inventory | Set-Content "$app\licenses\NuGet.txt" -Encoding utf8
    $manifest = @(
        "Luma Desktop $version Build Manifest",
        "Build Date (UTC): $([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'))",
        "Runtime Identifier: win-x64 (self-contained)",
        "",
        "Core Binary SHA-256:"
    ) + @(foreach ($bin in 'Luma.exe','Luma.dll','libmpv-2.dll') {
        "$((Get-FileHash -LiteralPath "$app\$bin" -Algorithm SHA256).Hash)  $bin"
    }) + @(
        "",
        "Bundled License & Notice Files:"
    ) + @(Get-ChildItem -File "$app\licenses" | Sort-Object Name | ForEach-Object { $_.Name })
    $manifest | Set-Content "$app\licenses\BUILD-MANIFEST.txt" -Encoding utf8
    foreach ($req in 'LICENSE','README.md','THIRD-PARTY.md','SOURCE-OFFER.md','licenses\NuGet.txt','licenses\BUILD-MANIFEST.txt','licenses\InnoSetup.txt','licenses\mpv-LICENSE.GPL.txt','licenses\ffmpeg-GPLv3.txt','licenses\IJG.txt') {
        if (!(Test-Path -LiteralPath "$app\$req")) { throw "Missing required distribution file $req" }
    }
    Copy-Item LICENSE,README.md,build.ps1 $code
    foreach ($doc in '开发计划.md','开发路线复核.md','安卓界面对照.md','mpv画质增强实施流程.md') { if (Test-Path $doc) { Copy-Item $doc $code } }
    New-Item -ItemType Directory -Force "$code\src\assets" | Out-Null
    Copy-Item src/assets/a4k "$code\src\assets\a4k" -Recurse
    if (Test-Path src/assets/fonts) { Copy-Item src/assets/fonts "$code\src\assets\fonts" -Recurse }
    Copy-Item packaging $code -Recurse
    Copy-Item src/*.cs,src/app.manifest,src/Luma.csproj,src/luma.ico,src/logo.png,src/packages.lock.json "$code\src"
    Get-ChildItem tests -File | Where-Object Extension -In '.py','.ps1','.cs','.md' | Copy-Item -Destination "$code\tests"
    $sourceZip = "$name-source.zip"
    $appZip = "$name-win-x64-portable.zip"
    $setup = "$name-win-x64-Setup.exe"
    [System.IO.Compression.ZipFile]::CreateFromDirectory($code,"$stage\$sourceZip")
    [System.IO.Compression.ZipFile]::CreateFromDirectory($app,"$stage\$appZip",[System.IO.Compression.CompressionLevel]::Fastest,$true)
    & $iscc /Q "/DAppVersion=$version" "/DAppFiles=$app" "/O$stage" "$PSScriptRoot\packaging\Luma.iss"
    if ($LASTEXITCODE) { throw 'Installer compilation failed' }
    $hashes = foreach ($file in $sourceZip,$appZip,$setup) {
        Copy-Item -LiteralPath "$stage\$file" -Destination "$out\$file" -Force
        "$((Get-FileHash -LiteralPath "$out\$file").Hash)  $file"
    }
    $hashes | Set-Content -Encoding ascii "$out\SHA256SUMS.txt"
    $hashes | Set-Content -Encoding ascii "$out\$name-SHA256SUMS.txt"
    $hashes
    "Unpacked build: $app"
} finally {
    Pop-Location
}




