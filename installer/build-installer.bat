@echo off
setlocal

REM =========================================================
REM YTDownloader 發布腳本
REM 用法: build-installer.bat [版本號]
REM 範例: build-installer.bat 0.0.0
REM
REM 選用 Authenticode 簽章:
REM   set SIGN_CERT_PATH=C:\certs\code-signing.pfx
REM   set SIGN_CERT_PASSWORD=your-password
REM   build-installer.bat 0.0.0
REM =========================================================

SET VERSION=%1
IF "%VERSION%"=="" SET VERSION=0.0.0
SET ASSEMBLY_VERSION=%VERSION%.0

SET PROJECT_ROOT=%~dp0..
SET PUBLISH_DIR=%PROJECT_ROOT%\publish
SET INSTALLER_DIR=%~dp0
SET APP_EXE=%PUBLISH_DIR%\YTDownloader.exe
SET SETUP_EXE=%INSTALLER_DIR%Output\YTDownloader_Setup_v%VERSION%.exe

echo [1/3] 清理並發布 .NET 專案 (版本: %VERSION%)
dotnet publish "%PROJECT_ROOT%\YTDownloader\YTDownloader.csproj" ^
    -c Release ^
    -r win-x64 ^
    --self-contained true ^
    -p:PublishSingleFile=false ^
    -p:Version=%VERSION% ^
    -p:AssemblyVersion=%ASSEMBLY_VERSION% ^
    -p:FileVersion=%ASSEMBLY_VERSION% ^
    -p:InformationalVersion=%VERSION% ^
    -o "%PUBLISH_DIR%"

IF ERRORLEVEL 1 (
    echo [錯誤] dotnet publish 失敗
    exit /b 1
)

IF DEFINED SIGN_CERT_PATH (
    echo [2/4] 簽署應用程式 exe...
    CALL :SignFile "%APP_EXE%"
    IF ERRORLEVEL 1 exit /b 1
) ELSE (
    echo [2/4] 未設定 SIGN_CERT_PATH，略過應用程式 exe 簽章
)

echo [3/4] 執行 Inno Setup 打包...

REM 嘗試找到 Inno Setup 編譯器
SET ISCC="C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
IF NOT EXIST %ISCC% SET ISCC="C:\Program Files\Inno Setup 6\ISCC.exe"
IF NOT EXIST %ISCC% (
    echo [錯誤] 找不到 Inno Setup，請確認已安裝 Inno Setup 6
    echo 下載網址: https://jrsoftware.org/isdl.php
    exit /b 1
)

%ISCC% /DAppVersion=%VERSION% "%INSTALLER_DIR%setup.iss"

IF ERRORLEVEL 1 (
    echo [錯誤] Inno Setup 打包失敗
    exit /b 1
)

IF DEFINED SIGN_CERT_PATH (
    echo [4/4] 簽署安裝檔...
    CALL :SignFile "%SETUP_EXE%"
    IF ERRORLEVEL 1 exit /b 1
) ELSE (
    echo [4/4] 未設定 SIGN_CERT_PATH，略過安裝檔簽章
)

echo 完成！
echo 安裝檔位置: %SETUP_EXE%

endlocal
exit /b 0

:SignFile
SET FILE_TO_SIGN=%~1
SET SIGNTOOL=signtool.exe

where %SIGNTOOL% >nul 2>nul
IF ERRORLEVEL 1 (
    echo [錯誤] 找不到 signtool.exe，請安裝 Windows SDK 或 Developer Command Prompt
    exit /b 1
)

IF NOT EXIST "%SIGN_CERT_PATH%" (
    echo [錯誤] 找不到簽章憑證: %SIGN_CERT_PATH%
    exit /b 1
)

IF "%SIGN_CERT_PASSWORD%"=="" (
    %SIGNTOOL% sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f "%SIGN_CERT_PATH%" "%FILE_TO_SIGN%"
) ELSE (
    %SIGNTOOL% sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /f "%SIGN_CERT_PATH%" /p "%SIGN_CERT_PASSWORD%" "%FILE_TO_SIGN%"
)

IF ERRORLEVEL 1 (
    echo [錯誤] 簽章失敗: %FILE_TO_SIGN%
    exit /b 1
)

exit /b 0
