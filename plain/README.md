# Codex 额度简版 1.1.1

[直接下载 Windows x64 单文件版](https://github.com/PatrioticAlphaCommander/codex-usage-bar/releases/download/plain-v1.1.1/CodexPlainQuota.exe) · [便携包，含源码和测试](https://github.com/PatrioticAlphaCommander/codex-usage-bar/releases/download/plain-v1.1.1/codex-usage-bar-plain-1.1.1-windows-x64.zip)

只需要一个 EXE。先打开 Codex 桌面版，再双击 `CodexPlainQuota.exe`，切回 Codex 即可看到今日 Token、API 等效费用和输入、输出均速。便携包里的 `bin\Codex额度简版.exe` 是同一个程序。无需安装其他 HUD、额度条、插件、Git 或 Python。

![使用虚构数据绘制的默认视图、单行周额度和展开视图](preview.png)

1.1.1 降低了多日长会话的内存占用。跨午夜的轮次继续按完整轮次计算均速，今日用量仍从本地零点起算。进入下一轮时释放上一轮中属于昨天及更早日期的响应明细。

## 使用

- 默认占 224 × 74 逻辑像素，账号提供 5 小时额度时额外显示一行。单击查看今日普通输入、推理输出、缓存读取和命中率等明细。
- 按住左键可拖动，右键可恢复位置、切到 184 × 28 的单行周额度或退出。若从上个简版沿用了单行偏好，请右键选择“显示今日用量”。
- 切到其他应用或最小化时自动隐藏。首次启动时先显示额度，日志多时需要等待片刻。重新启动会重新统计当天记录，运行期间增量读取。
- 使用 Windows x64 和 .NET Framework 4.8。升级时先从右键菜单退出旧简版。新旧简版共用单实例锁和布局偏好，不改顶部额度条或 Codex 的自启动设置。

## 数字怎样计算

| 显示 | 计算方法 |
|---|---|
| 周剩余、5 小时剩余 | 通过 Codex 自带的 CLI 读取账号 `account/rateLimits/read`，匹配 10080 和 300 分钟的窗口，按系统本地时间显示重置时刻。正常约 45 秒查询一次，查询失败不影响本地用量统计。 |
| 今日 Token | 系统本地自然日内，本机可识别的 OpenAI 响应输入加输出。按响应编号去重，含桌面、CLI 和子代理。缓存包含在输入里，推理包含在输出里。旧式累计记录用差值回退。 |
| API 等效费用 | 逐条按模型、服务档位、普通输入、缓存读取、缓存写入及输出估算美元费用，和订阅账单分开。已支持的长上下文按单次请求判断，缓存写入取 30 分钟价格。档位缺失按标准档估算。未知价格不会记成零，部分有价用 ≥ 标示已计金额。 |
| 入速、出速 | 单个活跃桌面对话本轮已记录的输入或输出 Token 除以经过秒数，含工具等待。并行时优先选已有用量的活跃轮次，再按开始时间取最近一个。不会合并其他线程，也不读取屏幕来识别选中的聊天。 |
| 上轮入、上轮出 | 无活跃轮次时保留最近已结束轮次的均速，优先采用日志记录的耗时。尚无可算的响应时显示等待或暂无记录。 |

模型价格内置在 [Pricing.cs](src/Pricing.cs)，按 2026-12-30 查阅的 [OpenAI API 价表](https://developers.openai.com/api/docs/pricing) 和各模型页面整理，例如 [GPT-5.3-Codex](https://developers.openai.com/api/docs/models/gpt-5.3-codex)。覆盖常用 GPT-6 和 GPT-5 系列的列明档位。价格不会自动联网更新，未计其他附加费用或折扣。金额仅供估算。

## 本地数据与隐私

程序读取 `CODEX_HOME`（未设置时使用当前用户的 `.codex`）下的 `sessions` 和 `archived_sessions` 中的 JSONL 用量记录。可用时只读查询 Codex 本机 `logs_2.sqlite` 中的轮次服务档位。统计仅保存在内存中，不依赖其他应用的用量账本。其他设备、未落盘的用量和仅存于压缩归档的记录不计入。部分文件无法读取时会提示。

账号额度需要 Codex 已登录且网络可用。可通过 `CODEX_CLI_PATH` 指定自己的 Codex CLI。简版不上传日志，不发送模型推理请求。它只将位置和单行偏好保存到 `%LOCALAPPDATA%\CodexPlainQuota\layout.json`。右键菜单打开时临时检测菜单外点击，不记录点击历史。

## 从源码构建

在便携包解压目录或仓库的 `plain` 目录中使用 PowerShell。系统 .NET Framework 编译器会直接编译本目录的源码。

```powershell
.\build.ps1
.\build.ps1 -Check
```

第一条命令生成 `bin\Codex额度简版.exe`。第二条使用虚构日志检查计价、去重、跨日、增量更新、轮次速率和多种 DPI 布局，在 `test-results` 下生成测试程序和示例图。默认测试不访问真实账号或会话。
