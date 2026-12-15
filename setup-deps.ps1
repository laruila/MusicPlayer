# 下载 WebView2 SDK 并解压出构建/运行所需的 DLL。
# 首次执行后，本目录会生成：
#   Microsoft.Web.WebView2.Core.dll
#   Microsoft.Web.WebView2.WinForms.dll
#   WebView2Loader.dll
$ErrorActionPreference = 'Stop'

$version = '1.0.4402.50'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$nupkg = Join-Path $env:TEMP "microsoft.web.webview2.$version.nupkg"
$extract = Join-Path $env:TEMP "microsoft.web.webview2.$version"

if (-not (Test-Path $nupkg)) {
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
    Write-Host "正在下载 WebView2 SDK $version ..."
    Invoke-WebRequest -Uri $url -OutFile $nupkg -UseBasicParsing
}

if (Test-Path $extract) { Remove-Item -Recurse -Force $extract }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::ExtractToDirectory($nupkg, $extract)

Copy-Item (Join-Path $extract 'lib\net462\Microsoft.Web.WebView2.Core.dll') $root -Force
Copy-Item (Join-Path $extract 'lib\net462\Microsoft.Web.WebView2.WinForms.dll') $root -Force
Copy-Item (Join-Path $extract 'build\native\x64\WebView2Loader.dll') $root -Force

Write-Host "依赖已准备完成。"
