<#
  install.ps1 - windows-child-friend
  Lancer depuis une console PowerShell *admin* a la racine du repo :
      PS> .\installer\install.ps1
  Publie les projets en release, copie dans %ProgramFiles%\windows-child-friend\,
  enregistre le service TimeKeeper, et ajoute UserAgent a HKLM Run.
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = (Resolve-Path "$PSScriptRoot\..").Path,
    [string]$InstallDir = "$env:ProgramFiles\windows-child-friend",
    [string]$ServiceName = "windows-child-friend TimeKeeper",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"

function Test-Admin {
    $current = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    return $current.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Error "Ce script doit etre lance en tant qu'administrateur."
    exit 1
}

Write-Host "windows-child-friend - installation" -ForegroundColor Cyan
Write-Host "Repo    : $RepoRoot"
Write-Host "Install : $InstallDir"
Write-Host ""

if (-not $SkipBuild) {
    Write-Host "1. Publish TimeKeeper.Service ..."
    dotnet publish "$RepoRoot\src\TimeKeeper.Service\TimeKeeper.Service.csproj" -c Release -r win-x64 --self-contained false -o "$InstallDir\Service" | Out-Null

    Write-Host "2. Publish UserAgent.App ..."
    dotnet publish "$RepoRoot\src\UserAgent.App\UserAgent.App.csproj" -c Release -r win-x64 --self-contained false -o "$InstallDir\UserAgent" | Out-Null

    Write-Host "3. Publish ParentConfig.App ..."
    dotnet publish "$RepoRoot\src\ParentConfig.App\ParentConfig.App.csproj" -c Release -r win-x64 --self-contained false -o "$InstallDir\ParentConfig" | Out-Null
}

$servicePath = Join-Path $InstallDir "Service\TimeKeeper.Service.exe"
if (-not (Test-Path $servicePath)) {
    Write-Error "Le service n'a pas ete publie : $servicePath introuvable. Relance sans -SkipBuild."
    exit 1
}

Write-Host "4. Enregistrement du Service Windows '$ServiceName' ..."
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "   Service existant detecte, on l'arrete et le reenregistre."
    try { Stop-Service -Name $ServiceName -Force -ErrorAction Stop } catch { }
    sc.exe delete "$ServiceName" | Out-Null
    Start-Sleep -Seconds 1
}
sc.exe create "$ServiceName" binPath= "`"$servicePath`"" start= auto | Out-Null
sc.exe description "$ServiceName" "windows-child-friend TimeKeeper - controle local du temps d ecran" | Out-Null
Write-Host "5. Demarrage du service ..."
Start-Service -Name $ServiceName
Start-Sleep -Seconds 1

Write-Host "6. Enregistrement HKLM Run pour UserAgent (tous utilisateurs) ..."
$runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
$userAgentExe = Join-Path $InstallDir "UserAgent\UserAgent.App.exe"
Set-ItemProperty -Path $runKey -Name "windows-child-friend UserAgent" -Value "`"$userAgentExe`""

Write-Host "7. Raccourci ParentConfig dans le menu Demarrer (All Users) ..."
$startMenu = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs"
$shortcut = Join-Path $startMenu "windows-child-friend - Parent.lnk"
$parentExe = Join-Path $InstallDir "ParentConfig\ParentConfig.App.exe"
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = $parentExe
$lnk.WorkingDirectory = (Split-Path $parentExe)
$lnk.IconLocation = $parentExe
$lnk.Save()

Write-Host ""
Write-Host "Installation OK." -ForegroundColor Green
Write-Host ""
Write-Host "Prochaines etapes :"
Write-Host "  - Lance 'windows-child-friend - Parent' depuis le menu Demarrer : a la 1re ouverture tu choisis le PIN."
Write-Host "  - Demande a chaque enfant de se deconnecter et de se reconnecter pour que le UserAgent demarre dans sa session."
Write-Host "  - Les logs du service sont dans %ProgramData%\windows-child-friend\logs\ ; ceux du UserAgent dans %LocalAppData%\windows-child-friend\useragent.log"
Write-Host ""
Write-Host "Prerequis documente AD-14 : chaque enfant doit etre un compte Windows *Standard* (non-admin)."
