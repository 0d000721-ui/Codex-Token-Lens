<!-- codex-token-widget:start -->
### 本机 Codex 桌面对话用量
用户希望每个对话都显示用量。仅在 Windows Codex 桌面端的交互式主对话、当前线程有可写的 visualizations 目录且支持内嵌可视化时，在每轮最终回复前用 PowerShell 执行一次本机统计命令。

```powershell
$tlHome = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $env:USERPROFILE '.codex' }
$tlNode = $env:CODEX_MCP_NODE_PATH
if (!$tlNode -or !(Test-Path -LiteralPath $tlNode -PathType Leaf)) { $tlNode = (Get-Command node.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }
if ($tlNode) { & $tlNode (Join-Path $tlHome 'tools\codex-token-widget\usage.cjs') }
```

若命令成功且输出一行 visualize… 引用，将这行按原样单独附在答案下方，展示「对话累计 / 本轮」卡片。不要复述数字。若没有输出、工具受限、用户要求停用或指定严格输出格式，则跳过。子代理、自动任务和其他应用不使用此设置。
<!-- codex-token-widget:end -->
