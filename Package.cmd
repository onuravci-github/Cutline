@echo off
rem Cutline - builds the installer with the Creaps Installer: Dist\Cutline-0.0.3-Setup.exe (+ .sha256)  Log: package.log
rem The app and cutline-cli are published separately (Release, no test code, no pdb) into Dist\publish;
rem ffmpeg and the AI tools come from deps\ (Installer\manifest.json "include").
setlocal
cd /d "%~dp0"
set "PUB=%~dp0Dist\publish"
set "LOG=%~dp0package.log"
if not exist "%~dp0deps\ffmpeg\ffmpeg.exe" (echo ERROR: deps\ffmpeg\ffmpeg.exe is missing. See README: Building from source. & goto failed)
set "PACK=%CREAPS_PACK%"
if "%PACK%"=="" set "PACK=%~dp0..\CreapsInstaller\Dist\creaps-pack.exe"
if not exist "%PACK%" (echo ERROR: creaps-pack.exe not found. Run CreapsInstaller\Package.cmd first or set CREAPS_PACK. & goto failed)

echo Packaging Cutline...
echo [%date% %time%] Package.cmd > "%LOG%"
if exist "%PUB%" rmdir /s /q "%PUB%"
if exist "%~dp0Dist\publish-cli" rmdir /s /q "%~dp0Dist\publish-cli"
dotnet publish "%~dp0Cutline.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:NoTests=true -p:DebugType=none -o "%PUB%" -nologo >> "%LOG%" 2>&1 || goto failed
dotnet publish "%~dp0cli\CutlineCli.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:NoTests=true -p:DebugType=none -o "%~dp0Dist\publish-cli" -nologo >> "%LOG%" 2>&1 || goto failed
copy /y "%~dp0Dist\publish-cli\cutline-cli.exe" "%PUB%\" >> "%LOG%" 2>&1 || goto failed
copy /y "%~dp0AGENTS.md" "%PUB%\" >nul
copy /y "%~dp0CLAUDE.md" "%PUB%\" >nul
copy /y "%~dp0THIRD_PARTY_NOTICES.txt" "%PUB%\" >nul
copy /y "%~dp0LICENSE" "%PUB%\LICENSE.txt" >nul
"%PACK%" Installer\manifest.json --out Dist >> "%LOG%" 2>&1 || goto failed
echo DONE: Dist folder
echo [%date% %time%] DONE >> "%LOG%"
goto end
:failed
echo FAILED - see package.log
echo [%date% %time%] FAILED >> "%LOG%"
:end
if "%~1"=="" pause
