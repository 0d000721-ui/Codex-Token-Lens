# Codex Token Lens

在 Windows 上查看本机 Codex 的 Token 用量、缓存命中率、首 Token 延迟和输出速度。每轮回复下方可显示一张用量卡，桌面看板可以按会话、轮次、日期、模型或单次调用查看明细。

[下载 Windows x64 安装包](https://github.com/0d000721-ui/Codex-Token-Lens/releases/latest) · [安装与卸载](安装与管理.md) · [看板使用与编译](看板使用与编译.md) · [许可证](LICENSE)

![用量卡预览，使用示例数据和内置背景](docs/settings.png)

## 快速开始

1. 从 Releases 下载 `Codex-Token-Lens-Setup-x64.exe`。安装包尚未进行代码签名，发布页提供 SHA-256 校验值。更新前请先关闭看板，在托盘菜单里退出旧版管理器。
2. 双击安装包。它会在当前用户的 Codex 配置中加入用量卡指令，安装本地看板，然后尝试打开 ChatGPT 桌面端。如只想查看安装管理界面，可使用 `--manage`，此参数也会安装或修复组件。
3. 在 Codex 桌面端新建对话。卡片默认显示对话累计，点击「本轮」查看这轮任务的用量。点击看板或管理器右上角的齿轮调整显示内容，或右键托盘中的橙色气泡。

需要 Windows x64、.NET Framework 4.8 和 Microsoft Edge WebView2 运行时。卡片使用 Codex 内置的 Node.js，缺失时尝试系统的 Node.js，建议使用 22 或更新版本。DreamSkin 是可选的外观扩展。

## 看板

![桌面看板的示例数据](docs/dashboard.png)

| 指标 | 计算方式 |
| --- | --- |
| 缓存命中率 | 命中缓存的输入 Token 总数除以全部输入 Token 数。 |
| 耗时 | 各轮实际时长相加，包含工具等待，不含轮次之间的空闲。并行任务按各自时长计算。 |
| 首 Token | 完成后读取日志的首 Token 用时。进行中的轮次以首条助手消息开始时间估算，平均值只使用日志原生记录。 |
| 正文 TPS | 有有效起止时间的助手正文 Token 总数除以对应总秒数。 |
| 平均输出 TPS | 根据请求和工具返回的时间估算，包含推理输出，剔除可识别的工具等待和超过 5 分钟的单次区间。 |

![轮次明细的示例数据](docs/turns.png)

## 数据与限制

- 统计来自本机可读的 JSONL 日志及压缩归档。可能跨账号并包含子代理活动。实际账单和订阅额度请以服务方记录为准。
- 对话卡依赖 Codex 的全局指令和内嵌可视化能力，每轮可能增加一次本地工具调用。卡片是回复前的快照，已生成的快照不会回填。普通 ChatGPT 聊天无法通过本工具获得模型内部统计。
- 安装器会更新 `CODEX_HOME` 下的全局指令及工具目录。发现 DreamSkin 时还会维护用量卡专属样式。可通过「管理安装」卸载。卸载后会保留历史记录、已有快照和备份。
- 统计不需要 API 密钥。请勿把真实日志、导出表、安装记录或含会话标题的截图提交到公开仓库。

## 从源码构建

在 Windows PowerShell 中运行以下命令。第一条只编译，不安装。

```powershell
& .\src\build.ps1
```

生成的安装程序和独立看板位于 `outputs`。如需编译后直接安装并打开 ChatGPT，可双击根目录的「从源码编译并运行.cmd」。测试步骤见[安装与管理](安装与管理.md#测试)。

## 许可与第三方组件

项目原创部分采用 [MIT + NO CLAUDE（MITNC-1.0）](LICENSE)。该许可明确排除 Anthropic、相关关联方及受其控制或代表其行事的特定主体，包括对项目的爬取、开发和训练等用途。其他使用者可在遵守许可条件的前提下使用、修改、发布和商用。请保留许可文本和排除条款。

这是有主体限制的源码可用许可，不符合 OSI 的开源定义。许可声明本身不能从技术上阻止访问公开内容。[许可模板来源](https://github.com/the-shop/mitnc/blob/v1.0/LICENSE)。

第三方组件继续按各自许可分发。见 [Zstandard 许可](src/ZstdLicense.txt)、[WebView2 许可](src/webview/LICENSE.txt)和 [WebView2 通知](src/webview/NOTICE.txt)。本项目由社区独立开发，与 OpenAI 和 Microsoft 无隶属关系。
