# TBA 启动器 .NET 版测试记录

日期：2026-12-12
环境：Windows 11（10.0.26300）× 2560×1440 @100%，.NET Framework 4.8，
用 WSL 里的 .NET SDK 9 交叉构建。

## 构建

- `dotnet build launcher_native.csproj -c Release`：**成功，0 warning / 0 error**。
- `launcher_native\build.ps1`（Windows 无 SDK 时走 WSL）：**成功**。
- 产物：`TBA_Launcher.exe`，198,656 字节，SHA256
  `27E55FE8B151A33CBCC56DFABE97A641D6285F592493960F7A55963598862B57`。
- 版本：**0.1.3**；标题栏和文件版本均为 0.1.3。
- 图标：透明无金边 B 方案（16/24/32/48/64/128/256 多尺寸），四角 alpha=0。

## 2026-12-12 0.1.3：自定义 UA / 多线程下载

### 自定义 UA

- `launcher.json` 没有 `download_user_agent`：默认 `pan.baidu.com`；
- 显式写空字符串：**不发送 User-Agent**；
- 高级设置新增“下载 User-Agent”输入框，清空并保存即不发送；
- 只影响 pck 下载，API 请求仍用默认；
- 实测：
  - 默认/自定义 `pan.baidu.com` 下载成功；
  - `curl/8.5.0` → 403，提示 UA 必须为 `pan.baidu.com`；
  - 空字符串 → 日志 `ua=<none>`，403，确认没有发送 UA。

### 多线程下载

- 默认 4 线程分段 Range 下载，单文件小于 8 MB 时仍走单线程；
- 分段文件 `versions/<build>.pck.part.0..3`，元数据 `.part.meta` 记录
  `mode=segmented`、段数、总大小、ETag/Last-Modified；
- 下载中杀进程后重启：4 个分段各自 Range 续传，合并后 SHA-256 校验通过；
- 实测真实 signed pck：4 段约 104 MB，4 秒左右完成（网络条件相关），
  最终 hash `0517862a...b61b7d`；
- 服务器不支持 Range 时自动回退单连接。

## 历史：2026-12-12 下载层 / 本地 exe 校验

### 结论

下载层已支持网盘 UA、绝对/相对 URL、302 手动跟随、Range 断点续传、If-Range
（ETag，取不到时回退 Last-Modified）、TLS 1.2 和错误分类。启动器不再请求
`files.exe.url`，游戏启动前用签名清单的 exe sha256/size 校验本地文件；校验失败
会弹窗拒绝启动，不会自动下载 exe。

### 7 条验收结果

1. **真实云链接下载 pck：通过**
   - `https://cloud.komeijiv.cn/d/TBA-releases/TBA_demo_komeijiv_20261210-2026-1448598.pck`
   - 302 → bjbgp01.baidupcs.com，UA `pan.baidu.com`
   - `versions/20261210-2026-1448598.pck` = 104,629,880 字节
   - SHA256 = `0517862a80ee7a5e35f702de083c2ae696bb1f5d9e06dc86e2f4ef3dc4b61b7d`
   - `engine/` 副本哈希一致，版本文件写入 `20261210-2026-1448598`。

2. **错误 UA：通过**
   - `download_user_agent` 改成 `curl/8.5.0` 后，302 到网盘返回 403；
   - 启动器显示/记录：`网盘拒绝下载：User-Agent 必须为 pan.baidu.com（当前 UA：curl/8.5.0）`；
   - 没有静默重试，没有落盘 pck。

3. **断点续传：通过**
   - 下载到约 46 MB 时杀启动器，`.part` 保留；
   - 重启后请求 Range，百度返回 **206**，最终文件 104,629,880 字节、哈希正确；
   - UI 版本用 `If-Range: Last-Modified` 回退；独立下载器测试在首次 206 中拿到
     `ETag: ae976cfd...`，重启日志确认发送 `If-Range: ae976cfd...`，仍为 206。

4. **旧格式相对 URL：通过**
   - mock 清单返回 `pck.url = /downloads/missing.pck`；
   - 启动器解析为 `http://127.0.0.1:8765/downloads/missing.pck`，收到 404；
   - 提示“下载链接已失效（HTTP 404），请联系服主更新清单。”，无崩溃。

5. **目标 server 全流程：通过（服务端短暂 502，恢复后复测）**
   - 测试期间 `tba-server.komeijiv.cn` 和 hub 曾分别返回 502 / 404，hub 升级到 0.2.0；
   - 服务端恢复后复测：`signed=True`，signed payload 的 pck 是绝对云链接；
   - 启动器 302 → 206 下载 104,629,880 字节 pck，SHA-256 校验通过；
   - 点击开始游戏，真实 exe（c42eb5...）校验通过，游戏进程启动（pid=38256）；
   - 故障期间另外用测试证书 + 本地签名 mock 跑过同样的 follow 检查、exe 校验和启动。

6. **本地 exe 完整性：通过**
   - 正常分发包：`exe verify ok cache=False`，游戏启动；
   - 同一文件再次启动：`exe verify ok cache=True`，不重复算 109 MB 哈希；
   - 改 1 个字节：弹窗“本地游戏程序校验失败（文件可能被替换或损坏）”，显示
     期望/实际 SHA-256、路径、大小；拒绝启动；恢复 exe 后重新校验通过；
   - 删除 exe：弹窗“缺少游戏程序”，明确使用完整分发包，未发出 exe 下载请求。

7. **不请求 exe.url：通过**
   - 代码只解析 `files.exe.sha256/size`，不保存/请求 exe.urls；
   - 真实 signed payload 里 exe URL 已是
     `https://cloud.komeijiv.cn/d/TBA-releases/TBA_demo_komeijiv_4.7.exe`，
     但启动器日志只有 `/`、`/api/v1/client/latest`、`/builds/...`、`/policy`
     和 pck 下载，没有请求该 exe URL；
   - 本地签名 mock 的请求日志同样没有访问清单里的 fake exe URL。

### 服务端字段/目录差异（未改服务端）

- 测试期间 game server 502、hub 0.2.0 旧 `/builds/<build>`/`/policy` 404；
  服务端恢复后均 200，真实 signed build 可用。这属于服务端瞬时状态，不是启动器问题。
- 恢复后的 signed payload 使用绝对云 URL；game server `/api/v1/client/latest`
  仍是旧结构（`exe.url`、`pck.url`），但 URL 已是绝对云地址；启动器忽略 exe.url。
- 实际客户端目录是 `engine/`（G:\PC\TBA）；启动器只读取 `engine/`。
- 百度 206 的 ETag 在 `response.Headers.ETag` 首次读不到，已增加 header 回退；
  取不到时用 Last-Modified 作为 If-Range。独立测试确认最终可发送
  `If-Range: ae976cfd...`。

### 测试截图

- 云下载完成：`screenshots/accept-download-done.png`
- 真实 signed 下载/启动：`screenshots/accept-real-signed.png`
- 0.1.3 主界面（UA 输入框）：`screenshots/accept-main-013.png`
- 空 UA 403：`screenshots/accept-ua-empty.png`
- 自定义 curl UA 403：`screenshots/accept-ua-curl.png`
- 4 线程分段下载：`screenshots/accept-multithread.png`
- 分段续传完成：`screenshots/accept-segment-resume.png`
- 错误 UA 403：`screenshots/accept-ua-403.png`
- 旧相对链接 404：`screenshots/accept-relative-404.png`
- 续传中断点：`screenshots/accept-resume.png`
- 本地签名 mock：`screenshots/accept-signed-mock.png`
- exe 校验通过：`screenshots/accept-exe-pass.png`
- exe 校验失败：`screenshots/accept-exe-fail.png`
- exe 缺失：`screenshots/accept-exe-missing.png`
- exe 缓存命中：`screenshots/accept-exe-cache.png`

## 历史记录（2026-12-05）

以下“本轮修改/实测项”为旧版本记录，保留作回归对照。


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
