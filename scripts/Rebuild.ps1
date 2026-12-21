param([string]$Destination = "$PSScriptRoot\build")
$ErrorActionPreference = 'Stop'
function Invoke-Checked([string]$command, [string[]]$arguments) {
    & $command @arguments
    if ($LASTEXITCODE) { throw "$command failed with exit code $LASTEXITCODE" }
}
Get-Content "$PSScriptRoot\SHA256SUMS" | ForEach-Object {
    $hash, $file = $_ -split '  ', 2
    if ((Get-FileHash "$PSScriptRoot\$file").Hash -ne $hash) { throw "Checksum mismatch for $file" }
}
if (Test-Path $Destination) { throw 'Choose a new, empty build path.' }
$dir = (New-Item -ItemType Directory -Path $Destination).FullName
Set-Location $dir
New-Item -ItemType Directory sdk,node,pnpm,src | Out-Null
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\sdk.zip",'-C','sdk')
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\node.zip",'-C','node','--strip-components','1')
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\pnpm.tgz",'-C','pnpm','--strip-components','1')
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\cache.tar")
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\metadata.tgz")
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\source.tar",'-C','src')
'@echo off','"%~dp0node.exe" "%~dp0..\pnpm\bin\pnpm.mjs" %*' | Set-Content node/pnpm.cmd -Encoding ascii
$env:DOTNET_ROOT = "$dir\sdk"
$env:DOTNET_CLI_HOME = "$dir\home"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = "$dir\packages"
$env:pnpm_config_store_dir = "$dir\store"
$env:pnpm_config_cache_dir = "$dir\pnpm-cache"
$env:pnpm_config_offline = 'true'
$env:pnpm_config_verify_deps_before_run = 'false'
$env:ELECTRON_BUILDER_CACHE = "$dir\builder"
$env:Path = "$dir\node;$dir\sdk;$env:SystemRoot\System32;$env:SystemRoot;$env:SystemRoot\System32\WindowsPowerShell\v1.0"
Set-Location src
Invoke-Checked dotnet @('restore','tests','--locked-mode','--source',"$dir\feed",'-p:NuGetAudit=false')
Invoke-Checked pnpm @('install','--offline','--frozen-lockfile')
Invoke-Checked tar.exe @('-xf',"$PSScriptRoot\electron.tgz",'-C','node_modules/electron')
Invoke-Checked dotnet @('test','tests','--no-restore')
Invoke-Checked pnpm @('test')
Invoke-Checked pnpm @('installer')
Set-Location $PSScriptRoot
