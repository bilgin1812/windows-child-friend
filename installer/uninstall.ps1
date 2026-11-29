<#
  uninstall.ps1 — windows-child-friend
  Lancer depuis une console PowerShell *admin* :
      PS> .\installer\uninstall.ps1 [-PurgeData]
  -PurgeData supprime aussi %ProgramData%\windows-child-friend\ (base, logs).
#>
[CmdletBinding()]
param(
    [string]$InstallDir = "$env:ProgramFiles\windows-child-friend",
    [string]$ServiceName = "windows-child-friend TimeKeeper",
    [switch]$PurgeData
)

$ErrorActionPreference = "Continue"

function Test-Admin {
    $current = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    return $current.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Error "Ce script doit être lancé en tant qu'administrateur."
    exit 1
}

Write-Host "windows-child-friend — désinstallation" -ForegroundColor Cyan

Write-Host "1. Arrêt du service ..."
try { Stop-Service -Name $ServiceName -Force -ErrorAction Stop } catch { }

Write-Host "2. Suppression du service ..."
sc.exe delete "$ServiceName" | Out-Null

Write-Host "3. Retrait du UserAgent de HKLM Run ..."
$runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
Remove-ItemProperty -Path $runKey -Name "windows-child-friend UserAgent" -ErrorAction SilentlyContinue

Write-Host "4. Suppression du raccourci ..."
Remove-Item "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\windows-child-friend — Parent.lnk" -Force -ErrorAction SilentlyContinue

Write-Host "5. Suppression des binaires ..."
Remove-Item -Recurse -Force $InstallDir -ErrorAction SilentlyContinue

if ($PurgeData) {
    Write-Host "6. Purge des données (DB, logs) ..." -ForegroundColor Yellow
    Remove-Item -Recurse -Force "$env:ProgramData\windows-child-friend" -ErrorAction SilentlyContinue
}

# UserAgent log est per-user, on laisse — l'utilisateur peut le supprimer lui-même.
Write-Host ""
Write-Host "Désinstallation terminée." -ForegroundColor Green
if (-not $PurgeData) {
    Write-Host "La base de données et les logs sont conservés dans %ProgramData%\windows-child-friend\. Relance avec -PurgeData pour tout supprimer."
}
