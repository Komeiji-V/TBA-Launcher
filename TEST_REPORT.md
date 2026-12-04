# TBA 启动器 .NET 版测试记录

日期：2026-12-05
环境：Windows 11（10.0.26300）× 2560×1440 @100%，.NET Framework 4.8，
用 WSL 里的 .NET SDK 9 交叉构建。

## 构建

- `dotnet build launcher_native.csproj -c Release`：**成功，0 warning / 0 error**。
- `launcher_native\build.ps1`（Windows 无 SDK 时走 WSL）：**成功**。
- 产物：`TBA_Launcher.exe`，173,056 字节，SHA256
  `F150B628DE319C85E2D4514ACB1B51EF63130E706F1758CFF0266757E9F4939E`。
- 使用透明无金边 B 方案（16/24/32/48/64/128/256 多尺寸）替换 `app.ico` 后重新构建，
  四角 alpha=0，只保留红白阴阳玉和深色描边，0 warning / 0 error。

## 本轮修改

- 启动游戏后不再自动最小化启动器（`WindowState = Minimized` 已移除）；
  用改名休眠程序模拟游戏实测，启动后窗口 `showCmd=1`（普通），游戏进程正常运行。
- `tba://` 不再启动自动注册：只有用户点“注册 tba:// 邀请链接”才写 HKCU；
  启动时实测注册表保持原值不变。
- “删除注册”按钮改为：只要 HKCU 下存在 `tba` 键就可用，不再要求当前路径已注册；
  旧位置留下的注册也能在新位置删除。
- 单实例只写启动器同目录的 `invite.pending`，不再写 `%TEMP%`；
  实测启动后 `%TEMP%\TBA_Launcher.pending` 不存在。
- 游戏进程检测不再 `Process.GetProcesses()` 全量遍历，改为按
  `TBA_demo_komeijiv_4.7` / `TBA_demo` 精确名称查询，并跟踪自己启动的 PID；
  用改名休眠程序实测能正确拦截“开始游戏”。
- 版本列表当前行的绿色竖线已移除，只保留绿色的“当前版本”文字。
- 清理冗余：移除未使用的 `LauncherPlan` 字段、未使用的 exe 清单解析、
  `_bodyRect`、`Theme.SF`、`Theme.InputBg` 等；构建仍是 0 warning / 0 error。
- 补齐滚动条轨道绘制；日志超过 400 条裁剪后重建换行缓存；补全 exe 的公司/产品/版权信息。

## 实测项

| 项目 | 结果 | 说明 |
| --- | --- | --- |
| 启动 + 自动检查更新 | 通过 | 连接 `https://tba-server.komeijiv.cn`，验签 `signed=True` |
| 安全检查 | 通过 | 证书加载、RSA-SHA256 验签、`build_seq` / `security_min` 路径正常 |
| 下载更新 | 通过 | 真实下载 98,491,616 字节 pck，SHA-256 校验后复制到 `engine/` |
| 版本号“有更新”高亮 | 通过 | 无更新时恢复普通按钮；切回旧版本后重新显示“有更新/下载更新” |
| 版本管理覆盖层 | 通过 | 主窗口内覆盖层；窗口缩放时重新居中 |
| 版本列表多行 | 通过 | 10 个版本时正常滚动、按钮不重叠 |
| “使用”切换版本 | 通过 | 复制到 `engine/`、`version.txt` 更新、列表立即刷新 |
| 当前版本不可删 | 通过 | 当前行“使用/删除”均禁用 |
| 删除确认 + 实际删除 | 通过 | 自绘确认框；确认后 pck 从 `versions/` 删除 |
| 左侧滚轮 | 通过 | 高级设置展开后可滚动到底，保存按钮固定 |
| 左侧拖动滑块 | 通过 | 拖到底/顶，内容跟随，保存按钮固定 |
| 点击滚动条轨道 | 通过 | 最小窗口下点击轨顶翻页到顶部 |
| 窗口缩放 | 通过 | 780×540 最小客户区无裁切；最大化布局正常 |
| 保存按钮固定 | 通过 | 高级设置展开/收起、滚动时始终在卡片底部 |
| 日志自动到底 | 通过 | 追加日志后滚到最大 offset，最后一行完整可见 |
| 日志滚轮 | 通过 | 日志面板独立滚动，滚动条自绘 |
| 单实例 / 同目录 pending | 通过 | 第二次启动只写启动器目录并退出（exit 0），原窗口保留；`%TEMP%` 无 pending |
| 邀请重复消息去重 | 通过 | 5 秒内相同消息只处理一次；`testdup3` 只产生 1 次房间请求 |
| 启动游戏后不自动最小化 | 通过 | 改名休眠程序模拟游戏，启动后窗口保持普通（showCmd=1） |
| 版本列表无绿色竖线 | 通过 | 当前行只保留绿色“当前版本”文字 |
| 日志 400 条裁剪 | 通过（代码） | 裁剪时重建日志换行缓存，避免旧行残留 |
| tba:// 手动注册 | 通过 | 启动不写注册表；点按钮后才写入 HKCU，测试结束已恢复原值 |
| 旧位置 tba 注册可删除 | 通过 | 把命令指向 `C:\OldLocation\...`，新位置“删除注册”可用，删除后 `tba` 键不存在 |
| 精确进程检测 | 通过 | 用改名的休眠程序模拟游戏，开始游戏被正确拦截 |
| 100% 布局 | 通过 | 860×600 截图见 `screenshots/main-100.png` |
| 150% 布局 | 通过（强制缩放） | `--uiscale=1.5`，1290×900；见 `screenshots/scale-150.png` |

## 未完整实测

- **邀请链接端到端**：需要真实存在的房间和游戏进程；代码路径已移植（房间查询、follow
  校验、`--invite-room/--server` 参数、游戏运行中确认框），但没有可用房间做完整实测。
- **真实开始游戏 / 不自动最小化**：用休眠假进程验证了启动流程、防重复检测和“不最小化”；
  但没有用真实游戏验证游戏侧接收 `--invite-room/--server` 参数。
- **真实 150% 显示器**：本机两块屏都报告 96 DPI，用 `--uiscale=1.5` 验证布局缩放。

## 已知外观问题

- DWM 深色标题栏属性在本机返回成功但系统仍画浅色标题栏；窗口内容全部深色自绘。
- 抓屏工具对输入框 ClearType 文字有几率拍成黑字，实机为白色（用户已确认）。
- 截图中的输入框文字若发黑，是上述抓屏伪影，不是 UI 颜色错误。

## 截图（本地，未提交）

以下截图保存在本地 `screenshots/`，不随仓库提交。

- 主界面：`screenshots/main-100.png`
- 高级设置：`screenshots/advanced.png`
- 高级设置滚动后：`screenshots/advanced-scrolled.png`
- 版本管理：`screenshots/versions.png`
- 多版本滚动：`screenshots/versions-scrolled.png`
- 未注册邀请状态：`screenshots/invite-unregistered.png`
- 旧位置注册删除后：`screenshots/stale-registration-deleted.png`
- 启动后不最小化：`screenshots/play-no-minimize.png`
- 删除确认：`screenshots/confirm.png`
- 最小窗口：`screenshots/min-780x540.png`
- 150% 缩放：`screenshots/scale-150.png`
- 轨道翻页：`screenshots/scroll-track.png`
