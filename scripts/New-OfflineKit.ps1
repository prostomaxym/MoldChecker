param([switch]$Reuse, [switch]$SourceOnly)
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$root = (Get-Location).Path
$tools = "$root\.tools"
$kit = "$root\offline-kit"
New-Item -ItemType Directory -Force $tools, $kit | Out-Null

function Invoke-Checked([string]$command, [string[]]$arguments) {
    & $command @arguments
    if ($LASTEXITCODE) { throw "$command failed with exit code $LASTEXITCODE" }
}

if (!$Reuse) {
    $sdk = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
    $node = (Get-Content .node-version -Raw).Trim()
    $pnpm = (Get-Content package.json -Raw | ConvertFrom-Json).packageManager.Split('@')[1]
    $metadata = Invoke-RestMethod https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json
    $file = $metadata.releases.sdks | Where-Object version -eq $sdk |
        ForEach-Object files | Where-Object { $_.rid -eq 'win-x64' -and $_.url.EndsWith('.zip') } | Select-Object -First 1
    Invoke-WebRequest $file.url -OutFile "$tools\sdk.zip"
    if ((Get-FileHash "$tools\sdk.zip" -Algorithm SHA512).Hash -ne $file.hash) { throw 'SDK checksum' }
    $archive = "node-v$node-win-x64.zip"
    $base = "https://nodejs.org/dist/v$node"
    Invoke-WebRequest "$base/$archive" -OutFile "$tools\node.zip"
    $hashes = (Invoke-WebRequest "$base/SHASUMS256.txt").Content
    if ($hashes -notmatch "$((Get-FileHash "$tools\node.zip").Hash)\s+$archive") { throw 'Node checksum' }
    $package = (Invoke-RestMethod "https://registry.npmjs.org/pnpm/$pnpm").dist
    Invoke-WebRequest $package.tarball -OutFile "$tools\pnpm.tgz"
    $digest = [Security.Cryptography.SHA512]::Create().ComputeHash([IO.File]::ReadAllBytes("$tools\pnpm.tgz"))
    if ("sha512-$([Convert]::ToBase64String($digest))" -cne $package.integrity) { throw 'pnpm checksum' }
    $env:NUGET_PACKAGES = "$tools\packages"
    $env:pnpm_config_store_dir = "$tools\store"
    $env:pnpm_config_cache_dir = "$tools\pnpm-cache"
    $env:ELECTRON_BUILDER_CACHE = "$tools\builder"
    Invoke-Checked dotnet @('restore','tests','--locked-mode')
    Invoke-Checked pnpm @('install','--frozen-lockfile')
    Invoke-Checked pnpm @('installer')
}

if (!$SourceOnly) {
    foreach ($name in 'sdk.zip','node.zip','pnpm.tgz') {
        Copy-Item "$tools\$name" $kit
    }
    $feed = New-Item -ItemType Directory -Force "$tools\feed"
    Get-ChildItem "$tools\packages" -Recurse -File -Filter *.nupkg | Copy-Item -Destination $feed.FullName
    Invoke-Checked tar.exe @('-cf',"$kit\cache.tar",'-C',$tools,'feed','store/v11/files','store/v11/index.db','builder')
    Invoke-Checked tar.exe @('-czf',"$kit\electron.tgz",'-C','node_modules/electron','dist','path.txt')
}
Invoke-Checked tar.exe @('-czf',"$kit\metadata.tgz",'-C',$tools,'pnpm-cache')
$source = @('package.json','pnpm-lock.yaml','pnpm-workspace.yaml','.node-version','global.json','Directory.Build.props',
    'MoldChecker.slnx','tsconfig.json','index.html','vite.config.ts','electron-builder.yml','desktop','ui','LICENSE','README.md',
    'server/MoldChecker.csproj','server/packages.lock.json','tests/Tests.csproj','tests/packages.lock.json')
$source += Get-ChildItem server/*.cs,tests/*.cs | ForEach-Object { Resolve-Path $_.FullName -Relative }
Invoke-Checked tar.exe (@('-cf',"$kit\source.tar") + $source)
Copy-Item scripts/Rebuild.ps1 $kit
Get-ChildItem $kit -File | Where-Object Name -ne 'SHA256SUMS' | ForEach-Object {
    "$((Get-FileHash $_.FullName).Hash)  $($_.Name)"
} | Set-Content "$kit\SHA256SUMS" -Encoding ascii
