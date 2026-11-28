@echo off
setlocal EnableDelayedExpansion
chcp 65001 >nul

:: ============================================================
:: BINANCE BOT - DEPLOY (theo mẫu Ecosystem: build -> zip -> scp -> remote-update.ps1)
:: Api (ASP.NET, Windows Service) + Frontend (Next.js standalone, NSSM).
:: ĐIỀN các giá trị SERVER_* bên dưới trước khi chạy.
:: ============================================================

set SCRIPT_DIR=%~dp0
set ROOT_DIR=%SCRIPT_DIR%..
set SERVER_IP=171.244.49.31
set SERVER_USER=Administrator
set SSH_KEY=%USERPROFILE%\.ssh\ecosystem_deploy
set REMOTE_DIR=C:/BinanceBot
set SSH_OPTS=-o BatchMode=yes -o StrictHostKeyChecking=accept-new -o ConnectTimeout=15 -o ServerAliveInterval=10 -o ServerAliveCountMax=6
set TAR=%SystemRoot%\System32\tar.exe
set DEPLOY_TMP=%SCRIPT_DIR%_staging
if not exist "%DEPLOY_TMP%" mkdir "%DEPLOY_TMP%"

set TARGET=%~1
if "%TARGET%"=="" set TARGET=all
set DO_API=0
set DO_FE=0
if /i "%TARGET%"=="all" ( set DO_API=1 & set DO_FE=1 ) ^
else if /i "%TARGET%"=="api" ( set DO_API=1 ) ^
else if /i "%TARGET%"=="fe" ( set DO_FE=1 ) ^
else ( echo [LOI] Muc tieu khong hop le: %TARGET% ^(all ^| api ^| fe^) & goto :error )

if "%SERVER_IP%"=="YOUR_SERVER_IP" ( echo [LOI] Chua dien SERVER_IP trong deploy.bat & goto :error )

echo ============================================================
echo  DEPLOY: %TARGET% -^> %SERVER_IP%   %DATE% %TIME%
echo ============================================================

:: ---------------- BUOC 1: BUILD + ZIP ----------------
if "%DO_API%"=="1" (
    echo [API] dotnet publish Release...
    dotnet publish "%ROOT_DIR%\backend\src\BinanceBot.Api\BinanceBot.Api.csproj" -c Release -o "%DEPLOY_TMP%\api_pub" --no-self-contained
    if errorlevel 1 ( echo [LOI] Build Api that bai & goto :error )
    del /Q "%DEPLOY_TMP%\api_pub\appsettings.Development.json" >nul 2>&1
    del /Q "%DEPLOY_TMP%\api_pub\*.pdb" >nul 2>&1
    if exist "%DEPLOY_TMP%\api.zip" del /Q "%DEPLOY_TMP%\api.zip"
    "%TAR%" -a -cf "%DEPLOY_TMP%\api.zip" -C "%DEPLOY_TMP%\api_pub" .
    rmdir /s /q "%DEPLOY_TMP%\api_pub"
    if not exist "%DEPLOY_TMP%\api.zip" ( echo [LOI] Nen api.zip that bai & goto :error )
    echo [API] Zip xong.
)

if "%DO_FE%"=="1" (
    echo [FE] npm ci + build standalone...
    pushd "%ROOT_DIR%\frontend"
    call npm ci
    if errorlevel 1 ( popd & echo [LOI] npm ci that bai & goto :error )
    if exist ".next" rmdir /s /q ".next"
    call npm run build
    if errorlevel 1 ( popd & echo [LOI] Build FrontEnd that bai & goto :error )
    popd
    if not exist "%ROOT_DIR%\frontend\.next\standalone\server.js" ( echo [LOI] Khong co server.js standalone & goto :error )
    set FE_STAGE=%DEPLOY_TMP%\fe_stage
    if exist "!FE_STAGE!" rmdir /s /q "!FE_STAGE!"
    xcopy "%ROOT_DIR%\frontend\.next\standalone" "!FE_STAGE!\" /E /I /Q /Y /H >nul
    xcopy "%ROOT_DIR%\frontend\.next\static" "!FE_STAGE!\.next\static\" /E /I /Q /Y >nul
    if exist "%ROOT_DIR%\frontend\public" xcopy "%ROOT_DIR%\frontend\public" "!FE_STAGE!\public\" /E /I /Q /Y >nul
    if exist "%DEPLOY_TMP%\fe.zip" del /Q "%DEPLOY_TMP%\fe.zip"
    "%TAR%" -a -cf "%DEPLOY_TMP%\fe.zip" -C "!FE_STAGE!" .
    rmdir /s /q "!FE_STAGE!"
    if not exist "%DEPLOY_TMP%\fe.zip" ( echo [LOI] Nen fe.zip that bai & goto :error )
    echo [FE] Zip xong.
)

:: ---------------- BUOC 2: COPY LEN SERVER ----------------
call :ssh "powershell -NoProfile -Command \"New-Item -ItemType Directory -Force 'C:\BinanceBot' | Out-Null\""
if "%DO_API%"=="1" ( call :scp "%DEPLOY_TMP%\api.zip" "%SERVER_USER%@%SERVER_IP%:%REMOTE_DIR%/api.zip" || goto :error )
if "%DO_FE%"=="1"  ( call :scp "%DEPLOY_TMP%\fe.zip"  "%SERVER_USER%@%SERVER_IP%:%REMOTE_DIR%/fe.zip"  || goto :error )
call :scp "%SCRIPT_DIR%remote-update.ps1" "%SERVER_USER%@%SERVER_IP%:%REMOTE_DIR%/remote-update.ps1" || goto :error

:: ---------------- BUOC 3: THUC THI TREN SERVER ----------------
set REMOTE_TARGETS=
if "%DO_API%"=="1" set REMOTE_TARGETS=!REMOTE_TARGETS!api,
if "%DO_FE%"=="1" set REMOTE_TARGETS=!REMOTE_TARGETS!fe,
call :ssh "powershell -NoProfile -ExecutionPolicy Bypass -File C:\BinanceBot\remote-update.ps1 -Targets !REMOTE_TARGETS!"
if errorlevel 1 ( echo [LOI] Thuc thi tren server that bai & goto :error )

echo ============================================================
echo  DEPLOY HOAN TAT: %TARGET%
echo ============================================================
if exist "%DEPLOY_TMP%" rmdir /s /q "%DEPLOY_TMP%" >nul 2>&1
endlocal & exit /b 0

:scp
scp -i "%SSH_KEY%" -O %SSH_OPTS% "%~1" "%~2"
if errorlevel 1 ( echo [LOI] scp that bai: %~1 & exit /b 1 )
exit /b 0

:ssh
ssh -i "%SSH_KEY%" %SSH_OPTS% %SERVER_USER%@%SERVER_IP% %~1
exit /b %errorlevel%

:error
echo [THAT BAI] Xem loi phia tren.
if exist "%DEPLOY_TMP%" rmdir /s /q "%DEPLOY_TMP%" >nul 2>&1
pause
endlocal & exit /b 1
