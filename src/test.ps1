$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /unsafe /optimize+ /codepage:65001 /r:System.Web.Extensions.dll /out:tests.exe Tests.cs Meter.cs CacheTests.cs
    if($LASTEXITCODE){throw 'Compilation failed'}
    & .\tests.exe
    if($LASTEXITCODE){throw 'Tests failed'}
} finally {
    Pop-Location
}
