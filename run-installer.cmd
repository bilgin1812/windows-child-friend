@echo off
REM run-installer.cmd - windows-child-friend
REM Double-clique pour construire et lancer l'installer.
REM Necessite .NET 10 SDK installe (sinon : https://dotnet.microsoft.com/download/dotnet/10.0).

setlocal

echo.
echo === windows-child-friend : build de l'installer ===
echo.

pushd "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERREUR] .NET SDK introuvable. Installe .NET 10 SDK :
    echo    https://dotnet.microsoft.com/download/dotnet/10.0
    pause
    popd
    exit /b 1
)

dotnet publish src\Installer\Installer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish\installer
if errorlevel 1 (
    echo.
    echo [ERREUR] La publication de l'installer a echoue. Voir ci-dessus.
    pause
    popd
    exit /b 2
)

echo.
echo Installer construit : publish\installer\windows-child-friend-install.exe
echo.
echo Lancement de l'installer (demande UAC admin) ...
echo.

start "" "publish\installer\windows-child-friend-install.exe"

popd
endlocal
