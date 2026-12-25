param([switch]$Launch)
$ErrorActionPreference='Stop'
$outputDir=[IO.Path]::GetFullPath("$PSScriptRoot\..\outputs")
[void][IO.Directory]::CreateDirectory($outputDir)
if (!(Test-Path -LiteralPath "$PSScriptRoot\meter.ico")) { & "$PSScriptRoot\New-Icon.ps1" }

Push-Location -LiteralPath $PSScriptRoot
try {
    $core='webview\lib\net462\Microsoft.Web.WebView2.Core.dll'
    $forms='webview\lib\net462\Microsoft.Web.WebView2.WinForms.dll'
    $target="$outputDir\Codex用量.exe"
    $opts=@('/nologo','/unsafe','/platform:x64','/optimize+','/codepage:65001','/target:winexe','/win32icon:meter.ico',"/out:$target",'/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/r:$core","/r:$forms",
     "/res:$core,Microsoft.Web.WebView2.Core.dll","/res:$forms,Microsoft.Web.WebView2.WinForms.dll",
     '/res:webview\runtimes\win-x64\native\WebView2Loader.dll,WebView2Loader.dll','/res:libzstd.dll,libzstd.dll','/res:ZstdLicense.txt,ZstdLicense','/res:webview\LICENSE.txt,WVLicense','/res:webview\NOTICE.txt,WVNotice',
     '/res:..\LICENSE,ProjectLicense','/res:index.html,ui','Meter.cs','App.cs','LensLanguage.cs','NativeText.cs')
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @opts
    if($LASTEXITCODE){throw 'Compilation failed'}
    Get-Item -LiteralPath $target |Select-Object Name,Length

    $setup="$outputDir\Codex用量-一键安装.exe"
    $bundle=@('/nologo','/platform:x64','/optimize+','/codepage:65001','/target:winexe','/win32icon:meter.ico',"/out:$setup",
     '/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
     "/r:$core","/r:$forms","/res:$core,payload.Microsoft.Web.WebView2.Core.dll","/res:$forms,payload.Microsoft.Web.WebView2.WinForms.dll",
     '/res:webview\runtimes\win-x64\native\WebView2Loader.dll,payload.WebView2Loader.dll',
     '/res:..\LICENSE,ProjectLicense','/res:installer\manage.html,payload.manage.html',"/res:$target,payload.Codex用量.exe",'installer\Setup.cs','installer\Manager.cs','LensLanguage.cs','NativeText.cs')
    foreach($name in @('widget.html','panel.html','usage.cjs','instructions.md','host.css')){
     $bundle+="/res:widget\$name,payload.$name"
    }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @bundle
    if($LASTEXITCODE){throw 'Setup compilation failed'}
    Get-Item -LiteralPath $setup |Select-Object Name,Length
    if($Launch){Start-Process -FilePath $setup}
} finally {
    Pop-Location
}
