@echo off
rem Cutline - double-click to build. Output: App\Cutline.exe and App\cutline-cli.exe  Log: build.log
rem Builds even while Cutline is running: the running exe is renamed to .old first.
rem ffmpeg and the AI tools are copied from deps\ (not in git; without ffmpeg the app downloads it itself).
setlocal
cd /d "%~dp0"
set "OUT=%~dp0App"
set "LOG=%~dp0build.log"

echo Building Cutline...
echo [%date% %time%] Build.cmd > "%LOG%"
if not exist "%OUT%" mkdir "%OUT%"

for %%E in (Cutline cutline-cli) do (
  if exist "%OUT%\%%E.exe" (
    del /q "%OUT%\%%E.old.exe" >nul 2>&1
    ren "%OUT%\%%E.exe" "%%E.old.exe" >nul 2>&1
  )
)

dotnet publish "%~dp0Cutline.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "%OUT%" -nologo %* >> "%LOG%" 2>&1
if errorlevel 1 goto fail
rem the CLI is published into its own folder (publishing it next to the app would replace Cutline.exe)
set "CLIOUT=%~dp0obj\cli-publish"
if exist "%CLIOUT%" rmdir /s /q "%CLIOUT%"
dotnet publish "%~dp0cli\CutlineCli.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "%CLIOUT%" -nologo %* >> "%LOG%" 2>&1
if errorlevel 1 goto fail
copy /y "%CLIOUT%\cutline-cli.exe" "%OUT%\" >> "%LOG%" 2>&1
if errorlevel 1 goto fail
del /q "%OUT%\*.runtimeconfig.json" "%OUT%\*.deps.json" >nul 2>&1

if exist "%~dp0deps\ffmpeg\ffmpeg.exe" robocopy "%~dp0deps\ffmpeg" "%OUT%\ffmpeg" /E /XO /NJH /NJS /NP >> "%LOG%" 2>&1
if exist "%~dp0deps\ai" robocopy "%~dp0deps\ai" "%OUT%\ai" /E /XO /NJH /NJS /NP >> "%LOG%" 2>&1
copy /y "%~dp0AGENTS.md" "%OUT%\" >nul
copy /y "%~dp0CLAUDE.md" "%OUT%\" >nul
copy /y "%~dp0THIRD_PARTY_NOTICES.txt" "%OUT%\" >nul
copy /y "%~dp0LICENSE" "%OUT%\LICENSE.txt" >nul

echo.
echo DONE: %OUT%\Cutline.exe
echo [%date% %time%] DONE >> "%LOG%"
endlocal
timeout /t 4 >nul
exit /b 0

:fail
rem build failed: bring the previous exe back
for %%E in (Cutline cutline-cli) do (
  if not exist "%OUT%\%%E.exe" if exist "%OUT%\%%E.old.exe" ren "%OUT%\%%E.old.exe" "%%E.exe" >nul 2>&1
)
echo.
echo ERROR: build failed. Details: build.log
echo [%date% %time%] ERROR >> "%LOG%"
endlocal
pause
exit /b 1
