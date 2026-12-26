#requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$SetupExe)
$ErrorActionPreference = 'Stop'
if (-not [IO.Path]::IsPathRooted($SetupExe) -or -not (Test-Path -LiteralPath $SetupExe -PathType Leaf)) {
    throw 'Supply the absolute path to the compiled setup EXE.'
}
$utf8 = [Text.UTF8Encoding]::new($false)
$tempBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testName = 'TokenLens test ' + [Guid]::NewGuid().ToString('N')
$root = [IO.Path]::Combine($tempBase, $testName)
$saved = @{}
foreach ($key in 'CODEX_HOME','TOKENLENS_TEST_DREAMSKIN','CODEX_MCP_NODE_PATH','CODEX_THREAD_ID','CODEX_SESSION_ID') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}
function Assert-SetupResult([bool]$Pass, [string]$Check) {
    if (-not $Pass) { throw "Setup smoke test failed: $Check" }
}
function Invoke-FixtureSetup([string]$Action, [int]$Transparency=-1, [switch]$ExpectFailure) {
    foreach ($value in $env:CODEX_HOME,$env:TOKENLENS_TEST_DREAMSKIN) {
        Assert-SetupResult ([IO.Path]::IsPathRooted($value) -and [IO.Path]::GetFullPath($value).StartsWith(
            $root + '\', [StringComparison]::OrdinalIgnoreCase)) 'fixture must be under unique temporary directory'
    }
    Assert-SetupResult ($env:CODEX_HOME -ceq $codexDir -and $env:TOKENLENS_TEST_DREAMSKIN -ceq $skinDir) 'unexpected environment'
    $options = @($Action,'--quiet')
    if ($Transparency -ge 0) { $options += @('--transparency', [string]$Transparency) }
    $p = Start-Process -WindowStyle Hidden -FilePath $SetupExe -ArgumentList $options -WorkingDirectory $root -Wait -PassThru
    Assert-SetupResult (($p.ExitCode -ne 0) -eq $ExpectFailure.IsPresent) "$Action returned $($p.ExitCode)"
}
function Assert-SetupFlags([string]$File,[string]$Begin,[string]$End,[int]$Count) {
    $text = if ([IO.File]::Exists($File)) { [IO.File]::ReadAllText($File) } else { '' }
    foreach ($flag in $Begin,$End) {
        Assert-SetupResult ([regex]::Matches($text, [regex]::Escape($flag)).Count -eq $Count) "expected $Count occurrences of $flag"
    }
    if ($Count) { Assert-SetupResult ($text.IndexOf($Begin) -lt $text.IndexOf($End)) "invalid marker order in $File" }
}
function Test-InstalledCard {
    if (-not $env:CODEX_MCP_NODE_PATH) { Write-Warning 'No Node executable found. Skipping card render.'; return }
    $id = [Guid]::NewGuid().ToString()
    $env:CODEX_THREAD_ID = $id
    $env:CODEX_SESSION_ID = $id
    $vis = Join-Path $codexDir "visualizations\2026\01\01\$id"
    $logDir = Join-Path $codexDir 'sessions\2026\01\01'
    [void][IO.Directory]::CreateDirectory($vis)
    [void][IO.Directory]::CreateDirectory($logDir)
    $lines = @(
        '{"timestamp":"2026-01-01T00:00:00Z","type":"event_msg","payload":{"type":"task_started","turn_id":"a"}}'
        '{"timestamp":"2026-01-01T00:00:02Z","type":"token_usage_record","payload":{"turn_id":"a","thread_id":"ID","response_id":"first","usage":{"input_tokens":200,"cached_input_tokens":150,"output_tokens":120}}}'
        '{"timestamp":"2026-01-01T00:10:00Z","type":"event_msg","payload":{"type":"task_started","turn_id":"b"}}'
        '{"timestamp":"2026-01-01T00:10:02Z","type":"token_usage_record","payload":{"turn_id":"b","thread_id":"ID","response_id":"next","usage":{"input_tokens":100,"cached_input_tokens":75,"output_tokens":40}}}'
    )
    $fixture = Join-Path $logDir "rollout-2026-01-01T00-00-00-$id.jsonl"
    [IO.File]::WriteAllText($fixture, ($lines -join [Environment]::NewLine).Replace('"ID"', '"' + $id + '"'), $utf8)
    $output = Join-Path $root 'render.txt'
    $scriptPath = Join-Path $toolDir 'usage.cjs'
    $p = Start-Process -WindowStyle Hidden -FilePath $env:CODEX_MCP_NODE_PATH -ArgumentList ('"' + $scriptPath + '"') -WorkingDirectory $root -RedirectStandardOutput $output -Wait -PassThru
    Assert-SetupResult ($p.ExitCode -eq 0) 'Node renderer failed'
    $card = @(Get-ChildItem -LiteralPath $vis -File -Filter '*.html')
    Assert-SetupResult ($card.Count -eq 1 -and [IO.File]::ReadAllText($output).Contains($card[0].Name)) 'card reference'
    $html = [IO.File]::ReadAllText($card[0].FullName)
    $text = [regex]::Replace($html, '<[^>]+>', ' ')
    Assert-SetupResult ($text -match '40\.0\s*TPS' -and $text -match '20\.0\s*TPS' -and $text.Contains('75.00%')) 'thread TPS, turn TPS, cache hit rate'
    Assert-SetupResult ($html -notmatch 'NaN|undefined|\{\{') 'invalid card values'
    Write-Output 'PASS synthetic card rendering with correct thread and turn TPS'
}
try {
    [void][IO.Directory]::CreateDirectory($root)
    if (-not $env:CODEX_MCP_NODE_PATH -or -not [IO.File]::Exists($env:CODEX_MCP_NODE_PATH)) {
        $env:CODEX_MCP_NODE_PATH = (Get-Command node.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    }
    $env:CODEX_HOME = Join-Path $root 'profile'
    $env:TOKENLENS_TEST_DREAMSKIN = Join-Path $root 'skin'
    $routing = Join-Path $root 'LaunchTests.exe'
    $options = @('/nologo','/platform:x64','/codepage:65001',
        '/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll',
        "$PSScriptRoot\Setup.cs","$PSScriptRoot\LaunchTests.cs","$PSScriptRoot\..\LensLanguage.cs","$PSScriptRoot\..\NativeText.cs","/res:$SetupExe,payload.Codex用量.exe")
    foreach ($name in 'widget.html','panel.html','usage.cjs','instructions.md','host.css') {
        $options += "/res:$PSScriptRoot\..\widget\$name,payload.$name"
    }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" '/main:TokenLensSetup.WindowsUI' "/out:$routing" @options
    Assert-SetupResult ($LASTEXITCODE -eq 0) 'routing test compilation'
    & $routing
    Assert-SetupResult ($LASTEXITCODE -eq 0) 'routing test'
    foreach ($case in 'fresh','existing','override','malformed','copy','rename','reinstall','invalid','encoding') {
        $area = Join-Path $root "$case 测试"
        $codexDir = Join-Path $area '.codex'
        $skinDir = Join-Path $area 'CodexDreamSkin'
        $env:CODEX_HOME = $codexDir
        $env:TOKENLENS_TEST_DREAMSKIN = $skinDir
        $toolDir = Join-Path $codexDir 'tools\codex-token-widget'
        $agents = Join-Path $codexDir 'AGENTS.md'
        $override = Join-Path $codexDir 'AGENTS.override.md'
        $record = Join-Path $toolDir 'install-state.json'
        $language = Join-Path $toolDir 'language.txt'
        $css = Join-Path $skinDir 'engine\assets\dream-skin.css'
        $otherRule = '<!-- pstack:auto:start -->' + [Environment]::NewLine + '保留既有项目指令' + [Environment]::NewLine + '<!-- pstack:auto:end -->'
        $otherStyle = '/* 用户样式 */ .custom {opacity:.81}'
        [void][IO.Directory]::CreateDirectory($codexDir)
        if ($case -eq 'malformed') {
            $broken = $otherRule + [Environment]::NewLine + '<!-- codex-token-widget:start -->'
            [IO.File]::WriteAllText($agents,$broken,$utf8)
            Invoke-FixtureSetup '--install' -ExpectFailure
            Assert-SetupResult ([IO.File]::ReadAllText($agents) -ceq $broken) 'overwrote malformed directives'
            Assert-SetupResult (-not [IO.File]::Exists((Join-Path $toolDir 'usage.cjs'))) 'partial installation after malformed marker'
            Write-Output 'PASS malformed marker rejected without partial install'
            continue
        }
        if ($case -in 'copy','rename','reinstall','invalid','encoding') {
            [IO.File]::WriteAllText($agents,$otherRule,[Text.UTF8Encoding]::new($true))
            $before = (Get-FileHash -LiteralPath $agents).Hash
            Invoke-FixtureSetup '--install'
            if ($case -eq 'invalid') {
                $good = [IO.File]::ReadAllText($record)
                $partial = $good | ConvertFrom-Json
                $partial.Files.PSObject.Properties.Remove('usage.cjs')
                foreach ($bad in '{}',($partial | ConvertTo-Json -Depth 6)) {
                    [IO.File]::WriteAllText($record,$bad,$utf8)
                    Invoke-FixtureSetup '--uninstall' -ExpectFailure
                    Invoke-FixtureSetup '--install' -ExpectFailure
                    Assert-SetupResult ([IO.File]::ReadAllText($record) -ceq $bad) 'overwrote invalid record'
                }
                [IO.File]::WriteAllText($record,$good,$utf8)
                [IO.File]::WriteAllText($override,'<!-- codex-token-widget:end -->',$utf8)
                Invoke-FixtureSetup '--uninstall' -ExpectFailure
                $example = '保留示例 <!-- codex-token-widget:start --> 内文 <!-- codex-token-widget:end -->'
                [IO.File]::WriteAllText($override,$example,$utf8)
                Invoke-FixtureSetup '--uninstall' -ExpectFailure
                Assert-SetupResult ([IO.File]::ReadAllText($override) -ceq $example) 'inline marker example changed'
                Assert-SetupFlags $agents '<!-- codex-token-widget:start -->' '<!-- codex-token-widget:end -->' 1
                Assert-SetupResult ([IO.File]::Exists((Join-Path $toolDir 'usage.cjs')) -and [IO.File]::Exists($language)) 'partial removal'
                [IO.File]::Delete($override)
            } elseif ($case -eq 'encoding') {
                [IO.File]::WriteAllText($record,[IO.File]::ReadAllText($record),[Text.UTF8Encoding]::new($true))
                Invoke-FixtureSetup '--install'
                [IO.File]::WriteAllText($record,[IO.File]::ReadAllText($record),[Text.UTF8Encoding]::new($true))
                [IO.File]::WriteAllText($language,'ja',[Text.Encoding]::Unicode)
                Invoke-FixtureSetup '--uninstall'
                Assert-SetupResult (![IO.File]::Exists($language)) 'supported UTF-16 language left behind'
                Invoke-FixtureSetup '--install'
                [IO.File]::WriteAllBytes($language,[byte[]]@(255,254,255))
                $unknown = (Get-FileHash -LiteralPath $language).Hash
            } elseif ($case -eq 'rename') {
                Move-Item -LiteralPath $agents -Destination $override
            } else {
                Copy-Item -LiteralPath $agents -Destination $override
                if ($case -eq 'reinstall') {
                    Invoke-FixtureSetup '--install'
                    Assert-SetupFlags $agents '<!-- codex-token-widget:start -->' '<!-- codex-token-widget:end -->' 0
                    Assert-SetupFlags $override '<!-- codex-token-widget:start -->' '<!-- codex-token-widget:end -->' 1
                    Move-Item -LiteralPath $override -Destination $agents -Force
                }
            }
            Invoke-FixtureSetup '--uninstall'
            Assert-SetupResult (![IO.File]::Exists($record) -and ![IO.File]::Exists((Join-Path $toolDir 'usage.cjs'))) 'uninstall incomplete'
            if ($case -eq 'encoding') { Assert-SetupResult ((Get-FileHash -LiteralPath $language).Hash -eq $unknown) 'unknown language file overwritten' }
            if ($case -ne 'rename') { Assert-SetupResult ((Get-FileHash -LiteralPath $agents).Hash -eq $before) 'original rules changed' }
            if ($case -in 'copy','rename') { Assert-SetupResult ((Get-FileHash -LiteralPath $override).Hash -eq $before) 'copied rules changed' }
            Write-Output "PASS $case lifecycle"
            continue
        }
        if ($case -eq 'override') {
            $globalDoc = $agents
            [IO.File]::WriteAllText($globalDoc,'未启用的全局规则',$utf8)
            $agents = Join-Path $codexDir 'AGENTS.override.md'
            [IO.File]::WriteAllText($agents,$otherRule,[Text.UTF8Encoding]::new($true))
            $overrideHash = (Get-FileHash -LiteralPath $agents).Hash
        }
        if ($case -eq 'existing') {
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($css))
            [IO.File]::WriteAllText($agents,$otherRule,$utf8)
            [IO.File]::WriteAllText($css,$otherStyle,$utf8)
        }
        $required = 'usage.cjs','widget.html','panel.html'
        $oldBoard=Join-Path $toolDir 'Codex用量.exe'
        $apps=Join-Path $area 'CodexTokenLens\apps'
        foreach ($run in 1,2) {
            if($case -eq 'existing' -and $run -eq 2){
                Move-Item -LiteralPath $installedBoard -Destination $oldBoard
            }
            if ($case -eq 'existing' -and $run -eq 1) { Invoke-FixtureSetup '--install' -Transparency 65 }
            else { Invoke-FixtureSetup '--install' }
            foreach ($file in $required) {
                Assert-SetupResult ((Get-Item -LiteralPath (Join-Path $toolDir $file)).Length -gt 0) "missing $file"
            }
            $boards=@(Get-ChildItem -LiteralPath $apps -Recurse -File -Filter 'Codex用量.exe')
            Assert-SetupResult ($boards.Count -eq 1 -and !(Test-Path -LiteralPath $oldBoard)) 'dashboard not relocated out of the Codex profile'
            $installedBoard=$boards[0].FullName
            Assert-SetupFlags $agents '<!-- codex-token-widget:start -->' '<!-- codex-token-widget:end -->' 1
            Assert-SetupResult ([IO.File]::ReadAllText($agents).Contains('usage.cjs')) 'missing usage command'
            if ($case -eq 'existing') {
                Assert-SetupFlags $css '/* BEGIN local Codex Token Lens glass v1 */' '/* END local Codex Token Lens glass v1 */' 1
                Assert-SetupResult ([IO.File]::ReadAllText($agents).Contains($otherRule)) 'existing directives changed'
                $style = [IO.File]::ReadAllText($css)
                Assert-SetupResult ($style.Contains($otherStyle)) 'existing CSS changed'
                Assert-SetupResult ($style -match '--tl-tint:\s*var\(--ds-panel,\s*Canvas\)' -and
                    $style -match '--tl-sheet:\s*color-mix\(in srgb,\s*var\(--tl-tint\) 35%, transparent\)' -and
                    $style -match '--tl-filter:\s*blur\(15px\);' -and
                    $style -notmatch '(?s)\[data-theme="dark"\][^{]*\{[^}]*--tl-(?:sheet|tint|filter):') "theme panel color or transparency lost on install $run"
            } else {
                Assert-SetupResult (-not [IO.File]::Exists($css)) 'created a DreamSkin CSS file without DreamSkin'
            }
        }
        if ($case -eq 'existing') {
            Test-InstalledCard
            $test = Join-Path $root 'Appearance.exe'
            $source = Join-Path $root 'Appearance.cs'
            [IO.File]::WriteAllText($source,@'
using System;
using System.IO;
namespace TokenLensSetup {
static class AppearanceTest {
    static int Main(string[] args){
        string css=args[0],record=args[1];
        var setup=new Setup();
        if(Path.Combine(setup.Folder,"install-state.json")!=record||
           Path.Combine(Environment.GetEnvironmentVariable("TOKENLENS_TEST_DREAMSKIN"),@"engine\assets\dream-skin.css")!=css)return 1;
        setup.LoadSettings();
        if(!setup.Glass)return 2;
        string dir=Path.Combine(Environment.GetEnvironmentVariable("TOKENLENS_TEST_DREAMSKIN"),"active-theme");
        Directory.CreateDirectory(dir);
        string theme=Path.Combine(dir,"theme.json"),panel,scheme;
        File.WriteAllText(theme,"{\"id\":\"sky\",\"ui\":\"full\",\"colors\":{\"panel\":\"#DdF3fF\"}}",System.Text.Encoding.UTF8);
        if(setup.Preview(out panel,out scheme)!=""||panel!="#DdF3fF"||scheme!="light")return 7;
        setup.SaveAppearance(65);
        var light=File.ReadAllText(css);
        if(!light.Contains("data-theme=\"dark\"][data-dream-theme-id=\"sky\"]"))return 10;
        File.WriteAllText(theme,"{\"id\":\"night\",\"colors\":{\"background\":\"#131313\"}}");
        setup.Preview(out panel,out scheme);
        if(panel!=null||scheme!="dark")return 11;
        setup.SaveAppearance(65);
        var dark=File.ReadAllText(css);
        if(!dark.Contains("data-theme=\"light\"][data-dream-theme-id=\"night\"]")||dark.Contains("\"sky\""))return 12;
        File.WriteAllBytes(Path.Combine(dir,"art.png"),new byte[]{1,2,3});
        foreach(string fields in new[]{"\"ui\":\"full\",\"colors\":{\"panel\":\"#abc\"}",
            "\"id\":\"invalid]\",\"colors\":{\"background\":\"#131313\"}",
            "\"ui\":\"wallpaper-only\",\"colors\":{\"panel\":\"#DdF3fF\"}","\"colors\":{\"panel\":\"#DdF3fF\"}"}){
            File.WriteAllText(theme,"{\"image\":\"art.png\","+fields+"}");
            if(setup.Preview(out panel,out scheme)!="data:image/png;base64,AQID"||panel!=null||scheme!=null)return 8;
        }
        File.Move(css,css+".hold");
        if(setup.Preview(out panel,out scheme)!=""||panel!=null||scheme!=null)return 9;
        setup.SaveCard(setup.Card,65);
        if(setup.Glass)return 3;
        string prior=File.ReadAllText(record);
        try{setup.SaveAppearance(50);return 4;}catch(InvalidOperationException){}
        if(setup.Glass||setup.Percent!=65||File.Exists(css)||File.ReadAllText(record)!=prior)return 5;
        File.Move(css+".hold",css);
        setup.SaveAppearance(50);
        return setup.Glass&&setup.Percent==50&&File.ReadAllText(css).Contains("50%, transparent")?0:6;
    }
}
}
'@,$utf8)
            & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" '/main:TokenLensSetup.AppearanceTest' "/out:$test" @options $source
            Assert-SetupResult ($LASTEXITCODE -eq 0) 'appearance test compilation'
            & $test $css $record
            Assert-SetupResult ($LASTEXITCODE -eq 0) "appearance test returned $LASTEXITCODE"
            Write-Output 'PASS preview panel color and fallback, appearance rejected without CSS and recovered after restore'
            [IO.File]::AppendAllText($agents,'后添加的规则',$utf8)
            [IO.File]::AppendAllText($css,'.after {opacity:.61}',$utf8)
        }
        Invoke-FixtureSetup '--uninstall'
        Assert-SetupResult (!(Test-Path -LiteralPath $installedBoard)) 'uninstall left dashboard'
        Assert-SetupFlags $agents '<!-- codex-token-widget:start -->' '<!-- codex-token-widget:end -->' 0
        Assert-SetupFlags $css '/* BEGIN local Codex Token Lens glass v1 */' '/* END local Codex Token Lens glass v1 */' 0
        if ($case -eq 'override') {
            Assert-SetupResult ([IO.File]::ReadAllText($globalDoc) -ceq '未启用的全局规则') 'inactive AGENTS.md changed'
            Assert-SetupResult ((Get-FileHash -LiteralPath $agents).Hash -eq $overrideHash) 'override contents or UTF-8 BOM lost'
        }
        foreach ($file in $required) {
            Assert-SetupResult (-not [IO.File]::Exists((Join-Path $toolDir $file))) "uninstall left $file"
        }
        if ($case -eq 'existing') {
            $text = [IO.File]::ReadAllText($agents)
            $style = [IO.File]::ReadAllText($css)
            Assert-SetupResult ($text -ceq ($otherRule+[Environment]::NewLine+'后添加的规则')) 'uninstall joined two instruction lines'
            Assert-SetupResult ($style -ceq ($otherStyle+"`n"+'.after {opacity:.61}')) 'uninstall joined two CSS lines'
            if ($env:CODEX_MCP_NODE_PATH) { Assert-SetupResult ([IO.File]::Exists((Join-Path $codexDir "sessions\2026\01\01\rollout-2026-01-01T00-00-00-$env:CODEX_THREAD_ID.jsonl"))) 'uninstall removed session log' }
        }
        Write-Output "PASS $case install, reinstall, uninstall"
    }
} finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key],'Process') }
    if (Test-Path -LiteralPath $root -PathType Container) {
        $item = Get-Item -LiteralPath $root
        if ($item.FullName -ceq [IO.Path]::Combine($tempBase,$testName) -and
            $item.Name -cmatch '^TokenLens test [a-f0-9]{32}$' -and
            -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
        }
    }
}
