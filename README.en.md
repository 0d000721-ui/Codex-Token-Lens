# Codex Token Lens

[简体中文](README.md) · [繁體中文](README.zh-TW.md) · **English** · [日本語](README.ja.md) · [한국어](README.ko.md)

Track Codex token usage, cache hit rate, time to first token, and output speed on Windows. The card below a reply shows totals for the conversation or the current turn. Use the desktop dashboard to explore usage by conversation, turn, date, model, or individual call.

[Download v1.2.2 for Windows x64](https://github.com/0d000721-ui/Codex-Token-Lens/releases/latest) · [Installation guide in Chinese](安装与管理.md) · [Dashboard and build guide in Chinese](看板使用与编译.md) · [License](LICENSE)

![Card settings and preview with sample data](docs/en/settings.png)

## Install or update

You'll need Windows x64, .NET Framework 4.8, and the Microsoft Edge WebView2 Runtime. Cards use the Node.js runtime bundled with Codex when available. If you use the system copy of Node.js, we recommend version 22 or later. Reading compressed logs on the card requires Node.js with Zstandard support. Without it, the card counts only uncompressed logs.

1. Download `Codex-Token-Lens-Setup-x64.exe`. The installer is unsigned. You can verify its SHA-256 checksum on the release page.
2. Before updating, close the dashboard. Right-click the orange speech bubble in the system tray and select **Exit**. Closing the manager window leaves the previous version running in the tray.
3. Double-click the installer. It installs the card and dashboard for your Windows account, then tries to open the ChatGPT desktop app.
4. Start a new conversation in the Codex desktop app and send a message. Eligible replies show a usage card with conversation totals by default.

## Language and settings

The language menu is always visible next to the gear in the upper-right corner of both the manager and the dashboard. They share one setting. Choose Auto to follow the Windows regional format, or select 简体中文, 繁體中文, English, 日本語, or 한국어. New installations default to Auto. Updates preserve your saved language and card settings. Upgrades from early Chinese releases without a language setting keep Simplified Chinese (`zh-CN`).

Your choice applies to the interface, tray menu, and new cards. It leaves the conversation language and text on existing cards unchanged.

- Click the gear to turn cards on or off, choose the default scope, switch to compact mode, or pick which metrics to show. Save your changes to apply them to new cards. Glass effects require the optional DreamSkin extension.
- Closing the manager hides it in the system tray. Double-click the orange speech bubble to restore it. Right-click to open settings, the dashboard, or ChatGPT. Cards still work after you quit the manager.
- Run the installer with `--manage` to bring the manager to the foreground. If the manager isn't running, the installer installs or repairs the components first. Use `--settings` to open card settings for an existing installation. Neither option opens ChatGPT automatically.

## Dashboard

Filter by date and model, then select a conversation to see individual calls. You can export filtered turns and calls to CSV.

![Dashboard with sample data](docs/en/dashboard.png)

| Metric | How it's calculated |
| --- | --- |
| Cache hit rate | Cached input tokens divided by all input tokens. |
| Duration | Sum of turn durations, including tool waits and excluding idle time between turns. Parallel turns count separately. |
| Time to first token | Completed turns use logged times. For an active turn, the estimate uses the start of the first assistant message. Only logged times count toward the average. |
| Text tokens per second | Total assistant text tokens divided by the corresponding seconds, using only messages with valid start and end times. |
| Average output tokens per second | Estimated from request and tool return times. Includes reasoning tokens and skips identifiable tool waits and individual intervals over five minutes. |

![Turn details with sample data](docs/en/turns.png)

## Privacy and limitations

- Token Lens counts only readable JSONL logs and compressed archives in the current local `CODEX_HOME` directory. No API key is required. Totals may include multiple accounts and subagents. Deleted logs and cloud-only activity may be missing. Check your provider's records for billing and subscription limits.
- Cards appear only in interactive main conversations in the Codex desktop app for Windows. They require Codex global instructions, permission to run tools, a writable visualization directory, and support for inline visualizations. Each turn may add one local tool call. Cards capture usage before the reply and never refresh. Standard ChatGPT conversations on the web and mobile don't support these cards.
- Keep logs, backups, installation records, exports, and screenshots with conversation titles private.

## Local changes and removal

The installer updates global instructions and tools under `CODEX_HOME`, which defaults to `%USERPROFILE%\.codex`. It installs the dashboard under `%LOCALAPPDATA%\CodexTokenLens`. If it finds DreamSkin, it also maintains styles for usage cards.

To uninstall, open the installation controls in the manager. For command-line removal, close the dashboard and select **Exit** in the tray menu first. Then run the installer with `--uninstall`. Removal preserves logs, existing snapshots, backups, user-modified files, runtime files, and indexes.

## Build from source

Download `Codex-Token-Lens-v1.2.2-source.zip` from the [v1.2.2 release](https://github.com/0d000721-ui/Codex-Token-Lens/releases/tag/v1.2.2). Compare its SHA-256 checksum with the matching entry in `SHA256SUMS.txt` before extracting it. Open Windows PowerShell in the source root and run the following command.

```powershell
& .\src\build.ps1
```

The build creates `outputs\Codex用量-一键安装.exe` and `outputs\Codex用量.exe` without installing them. See the [test instructions in Chinese](安装与管理.md#测试). To build, install, and open ChatGPT, double-click `从源码编译并运行.cmd` in the project root.

## License and third-party components

[MIT + NO CLAUDE (MITNC-1.0)](LICENSE) covers the project's original work. It excludes Anthropic, its affiliates, and other parties defined in the license. The exclusion covers crawling, development, and training, among other uses. Other users may use, modify, distribute, and sell the work under the license terms. Keep the notices and exclusion clause intact.

These restrictions make the project source-available. It does not meet the OSI Open Source Definition. The license alone cannot block access to public content. [View the license template](https://github.com/the-shop/mitnc/blob/v1.0/LICENSE).

Third-party components retain their own terms. See the [Zstandard license](src/ZstdLicense.txt), [WebView2 license](src/webview/LICENSE.txt), and [WebView2 notices](src/webview/NOTICE.txt). This independent community project has no affiliation with OpenAI or Microsoft.
