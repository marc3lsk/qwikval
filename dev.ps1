<#
.SYNOPSIS
  Builds and starts qwikval in development mode.
.DESCRIPTION
  Default: debug build + run.
  -Watch   : rebuild and restart on every source change (dotnet watch).
  -DataDir : use this data folder instead of %APPDATA%\qwikval (sets QWIKVAL_HOME). A test instance with its
             own folder runs next to the installed qwikval (window title "qwikval [<folder>]"); its hotkeys
             fail while the installed one holds them.
  Without -DataDir every running qwikval is stopped first (one instance per user).
  Extra arguments after -- are passed to qwikval, e.g. --background.
.EXAMPLE
  .\dev.ps1
  .\dev.ps1 -Watch
  .\dev.ps1 -DataDir $env:TEMP\qtest
#>
[CmdletBinding()]
param(
    [switch]$Watch,
    [string]$DataDir,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArgs
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "'dotnet' not found. Install the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10"
}

$project = 'src\QwikVal\QwikVal.csproj'
$appArgs = @($AppArgs | Where-Object { $_ -ne '--' })

if ($DataDir) {
    New-Item -ItemType Directory -Force $DataDir | Out-Null
    $env:QWIKVAL_HOME = (Resolve-Path $DataDir).Path
    Write-Host "> data folder: $env:QWIKVAL_HOME" -ForegroundColor Cyan
} else {
    Remove-Item Env:QWIKVAL_HOME -ErrorAction SilentlyContinue
    # one instance per user: a second start would only show the running one
    Get-Process qwikval -ErrorAction SilentlyContinue | ForEach-Object {
        Write-Warning "qwikval is already running (PID $($_.Id), $($_.Path)) - stopping it."
        Stop-Process -Id $_.Id -Force
    }
}

if ($Watch) {
    Write-Host '> dotnet watch (Ctrl+C to stop)' -ForegroundColor Cyan
    dotnet watch --project $project run -- @appArgs
} else {
    Write-Host '> dotnet run' -ForegroundColor Cyan
    dotnet run --project $project -- @appArgs
}
exit $LASTEXITCODE
