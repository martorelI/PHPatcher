<#
.SYNOPSIS
    Registers a Windows scheduled task that runs a PHPatcher update of a PHP project every week.

.DESCRIPTION
    The task runs "phpatcher-cli deps --scheduled": an unattended run is limited to the Patch level (or to None
    if DefaultLevel is "none" in settings.json). Minor and Major always need someone to start them on purpose.
    The record of each run stays in the Runs folder next to phpatcher-cli.exe (or in DataFolder).

.EXAMPLE
    .\register-scheduled-task.ps1 -Project D:\sites\shop -Cli C:\Tools\PHPatcher\phpatcher-cli.exe

.EXAMPLE
    # Also keep the PHP of the machine on the newest release of its branch (backup of the previous version):
    .\register-scheduled-task.ps1 -Project D:\sites\shop -PhpFolder C:\php
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $Project,
    [string] $Cli = (Join-Path $PSScriptRoot 'phpatcher-cli.exe'),
    [string] $PhpFolder,
    [string] $TaskName = ('PHPatcher - ' + (Split-Path $Project -Leaf)),
    [System.DayOfWeek] $Day = [System.DayOfWeek]::Monday,
    [string] $At = '03:17',
    [string] $User = "$env:USERDOMAIN\$env:USERNAME"
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Cli)) { throw "phpatcher-cli.exe not found: $Cli" }
if (-not (Test-Path (Join-Path $Project 'composer.json'))) { throw "There is no composer.json in $Project" }

$cliFolder = Split-Path $Cli -Parent
$actions = @(
    New-ScheduledTaskAction -Execute $Cli -WorkingDirectory $cliFolder `
        -Argument ('deps --project "{0}" --scheduled --yes --triggered-by "scheduled task {1}"' -f $Project, $TaskName)
)
if ($PhpFolder) {
    # Patch only; --stop-processes stops php-cgi / Apache if they use the folder, so schedule it in a maintenance window.
    $actions += New-ScheduledTaskAction -Execute $Cli -WorkingDirectory $cliFolder `
        -Argument ('php update --folder "{0}" --level patch --scheduled --yes --stop-processes --triggered-by "scheduled task {1}"' -f $PhpFolder, $TaskName)
}

$trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek $Day -At $At
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Hours 3) -StartWhenAvailable -MultipleInstances IgnoreNew
$principal = New-ScheduledTaskPrincipal -UserId $User -LogonType S4U -RunLevel Highest

Register-ScheduledTask -TaskName $TaskName -Action $actions -Trigger $trigger -Settings $settings -Principal $principal `
    -Description 'PHPatcher: unattended Patch update (composer.json / composer.lock validated before applying).' -Force | Out-Null
Write-Host "Scheduled task '$TaskName' registered: every $Day at $At."
