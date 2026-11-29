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

# Issue #15 point 1: $ErrorActionPreference='Stop' ne gère pas les natifs,
# dotnet publish peut échouer silencieusement. On check $LASTEXITCODE.
function Invoke-Publish([string]$Project, [string]$OutDir) {
    Write-Host "Publish $Project -> $OutDir"
    & dotnet publish $Project -c Release -r win-x64 --self-contained false -o $OutDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish a echoue pour $Project (code $LASTEXITCODE)"
    }
}

Write-Host "windows-child-friend - installation" -ForegroundColor Cyan
Write-Host "Repo    : $RepoRoot"
Write-Host "Install : $InstallDir"
Write-Host ""

if (-not $SkipBuild) {
    Write-Host "1. Publish TimeKeeper.Service ..."
    Invoke-Publish "$RepoRoot\src\TimeKeeper.Service\TimeKeeper.Service.csproj" "$InstallDir\Service"

    Write-Host "2. Publish UserAgent.App ..."
    Invoke-Publish "$RepoRoot\src\UserAgent.App\UserAgent.App.csproj" "$InstallDir\UserAgent"

    Write-Host "3. Publish ParentConfig.App ..."
    Invoke-Publish "$RepoRoot\src\ParentConfig.App\ParentConfig.App.csproj" "$InstallDir\ParentConfig"
}

$servicePath = Join-Path $InstallDir "Service\TimeKeeper.Service.exe"
$userAgentExe = Join-Path $InstallDir "UserAgent\UserAgent.App.exe"
$parentExe    = Join-Path $InstallDir "ParentConfig\ParentConfig.App.exe"

# Issue #15 point 1 (suite): verifier les TROIS executables, pas que celui du service.
foreach ($exe in @($servicePath, $userAgentExe, $parentExe)) {
    if (-not (Test-Path $exe)) {
        Write-Error "Executable manquant apres publish : $exe"
        exit 1
    }
}

# Issue #15 point 2: ACL restrictive sur %ProgramData%\windows-child-friend\.
# Par defaut, BUILTIN\Users peut LIRE la base — hash du PIN, regles, historique.
$dataDir = Join-Path $env:ProgramData "windows-child-friend"
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
try {
    $acl = Get-Acl $dataDir
    $acl.SetAccessRuleProtection($true, $false)  # couper l heritage
    foreach ($rule in @($acl.Access)) {
        $acl.RemoveAccessRule($rule) | Out-Null
    }
    foreach ($who in @('NT AUTHORITY\SYSTEM', 'BUILTIN\Administrators')) {
        $fsar = New-Object System.Security.AccessControl.FileSystemAccessRule(
            $who, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $acl.AddAccessRule($fsar) | Out-Null
    }
    Set-Acl $dataDir $acl
    Write-Host "   ACL restrictive posee sur $dataDir (SYSTEM + Admins uniquement)."
} catch {
    Write-Warning "Impossible de poser l ACL sur ${dataDir}: $($_.Exception.Message)"
}

Write-Host "4. Enregistrement du Service Windows '$ServiceName' ..."
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "   Service existant detecte, on l'arrete et le reenregistre."
    try { Stop-Service -Name $ServiceName -Force -ErrorAction Stop } catch { }
    sc.exe delete "$ServiceName" | Out-Null
    # Issue #15 point 4: attendre la vraie disparition (marked for deletion
    # si services.msc est ouvert) au lieu d'un Start-Sleep arbitraire.
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
    }
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        throw "Le service '$ServiceName' n a pas pu etre supprime (console services.msc ouverte ?)"
    }
}
sc.exe create "$ServiceName" binPath= "`"$servicePath`"" start= auto | Out-Null
if ($LASTEXITCODE -ne 0) { throw "sc.exe create a echoue (code $LASTEXITCODE)" }
sc.exe description "$ServiceName" "windows-child-friend TimeKeeper - controle local du temps d ecran" | Out-Null

# Issue #15 point 3: politique de redemarrage automatique. Un service tue
# silencieusement est le pire mode de defaillance pour un controle parental.
sc.exe failure "$ServiceName" reset= 86400 actions= restart/5000/restart/10000/restart/30000 | Out-Null
sc.exe failureflag "$ServiceName" 1 | Out-Null

Write-Host "5. Demarrage du service ..."
Start-Service -Name $ServiceName
Start-Sleep -Seconds 1

Write-Host "6. Enregistrement HKLM Run pour UserAgent (tous utilisateurs) ..."
$runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
Set-ItemProperty -Path $runKey -Name "windows-child-friend UserAgent" -Value "`"$userAgentExe`""

Write-Host "7. Raccourci ParentConfig dans le menu Demarrer (All Users) ..."
$startMenu = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs"
$shortcut = Join-Path $startMenu "windows-child-friend - Parent.lnk"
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
