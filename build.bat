@echo off
chcp 65001 >nul
setlocal
rem 一键构建本地音乐播放器（.NET Framework 4.8 + WebView2）
rem 在源码目录运行，生成可直接运行的 dist\MusicPlayer.exe。

set "ROOT=%~dp0"
set "ROOT=%ROOT:~0,-1%"
set "OUTDIR=%ROOT%\dist"
set "OUT=%OUTDIR%\MusicPlayer.exe"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if not exist "%CSC%" (
  echo [错误] 未找到 .NET Framework 4.8 编译器：
  echo        %CSC%
  echo        请安装 .NET Framework 4.8 后重试。
  exit /b 1
)

if not exist "%ROOT%\WebView2Loader.dll" (
  echo 未找到 WebView2 依赖库，正在自动下载 ...
  powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\setup-deps.ps1"
  if errorlevel 1 (
    echo [失败] WebView2 依赖下载失败，请检查网络后重试。
    exit /b 1
  )
)

if not exist "%OUTDIR%" mkdir "%OUTDIR%"

echo 正在编译 MusicPlayer.exe ...
"%CSC%" -nologo -target:winexe -platform:x64 -optimize+ ^
  -out:"%OUT%" ^
  -win32icon:"%ROOT%\app.ico" ^
  -win32manifest:"%ROOT%\app.manifest" ^
  -r:System.dll -r:System.Core.dll -r:System.Drawing.dll ^
  -r:System.Windows.Forms.dll -r:System.Web.Extensions.dll ^
  -r:"%ROOT%\Microsoft.Web.WebView2.Core.dll" ^
  -r:"%ROOT%\Microsoft.Web.WebView2.WinForms.dll" ^
  "%ROOT%\Config.cs" "%ROOT%\Metadata.cs" "%ROOT%\Library.cs" ^
  "%ROOT%\HttpServer.cs" "%ROOT%\Program.cs"

if errorlevel 1 (
  echo.
  echo [失败] 编译未通过，请检查上面的错误信息。
  exit /b 1
)

rem 组装可运行包：exe + 图标 + 运行库 + 界面
copy /y "%ROOT%\app.ico" "%OUTDIR%\" >nul
copy /y "%ROOT%\WebView2Loader.dll" "%OUTDIR%\" >nul
copy /y "%ROOT%\Microsoft.Web.WebView2.Core.dll" "%OUTDIR%\" >nul
copy /y "%ROOT%\Microsoft.Web.WebView2.WinForms.dll" "%OUTDIR%\" >nul
if exist "%OUTDIR%\ui" rmdir /s /q "%OUTDIR%\ui"
xcopy "%ROOT%\ui" "%OUTDIR%\ui\" /E /I /Y >nul

echo.
echo [成功] 已生成：%OUT%
echo 双击 dist\MusicPlayer.exe 即可运行；音乐默认扫描 dist\音乐库 与系统“音乐”文件夹。
exit /b 0
