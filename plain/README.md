# Codex 额度简版 1.0.0

[下载 Windows x64 便携包](https://github.com/PatrioticAlphaCommander/codex-usage-bar/releases/download/plain-v1.0.0/codex-usage-bar-plain-1.0.0-windows-x64.zip)

先打开已登录的 Codex 桌面版，解压后双击 `bin\Codex额度简版.exe`，切回 Codex 即可看到悬浮窗。它跟随窗口移动，切到其他应用或最小化时会隐藏。只需运行这一个程序，不用安装插件或修改启动项。

![简版示例。左侧是独立运行和单行周额度，右侧是接入兼容 HUD 后的展开视图。数字均为虚构。](preview.png)

## 操作

- **单击**展开或收起，**按住左键拖动**调整位置。右键可恢复默认位置、切换单行显示或退出简版。
- **独立运行**时显示周剩余额度和本地重置时间。账号还提供 5 小时额度时，默认视图会多显示一行。单击可查看最近更新时间。
- **单行模式**只显示周额度，尺寸为 184 × 28 逻辑像素。窗口空间不足时也会尝试这种布局。
- **接入兼容 HUD** 时，默认视图为 224 × 52 逻辑像素，另有今日 Token 和 API 等效费用。单击可查看输入、输出、缓存命中率和本轮均速等明细。费用是美元估算，均速单位为 Token/秒，含工具等待。

右侧示例需要另行运行提供 `codex-hud-live-status-v1` 和 `codex-hud-usage-v3` 数据的 HUD。本包和主线顶部额度条 1.0.10 都不提供这个数据源。**单独下载简版即可使用左侧的额度显示**。

## 数据与隐私

- 需要 Windows x64、.NET Framework 4.8 和可用的 Codex 桌面版。独立模式通过 Codex 自带的 CLI 查询 `account/rateLimits/read`，也可以用环境变量 `CODEX_CLI_PATH` 指定 CLI。正常查询间隔约 45 秒。仅匹配 300 和 10080 分钟窗口，周剩余取整数。数据缺失显示“—”，上次结果和等待刷新会明确标注。
- 兼容 HUD 运行时，简版只读同一 Codex 窗口的本地汇总和窗口布局，避免重复查询。汇总持续不可用时恢复独立查询。简版不扫描会话日志，不写入原版用量账本，也不发起模型推理请求。
- 窗口位置和单行偏好保存在 `%LOCALAPPDATA%\CodexPlainQuota\layout.json`。简版不更改开机启动设置。右键菜单打开时临时检测外部点击，以便自动关闭菜单，不记录点击历史。

## 从源码构建

在解压目录或仓库的 `plain` 目录中运行以下 PowerShell 命令。构建只使用本目录下的源码和系统 .NET Framework 编译器。

```powershell
.\build.ps1
.\build.ps1 -Check
```

第一条命令生成 `bin\Codex额度简版.exe`。第二条用虚构数据检查布局、状态时效、零额度和窗口避让，在 `test-results` 下生成测试程序和示例图。默认测试无需登录，也不会查询账号。
