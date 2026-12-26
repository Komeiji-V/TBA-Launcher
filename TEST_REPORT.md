# TBA 启动器 .NET 版测试记录

## 0.2.7（2026-12-26）

这一版只是把版本号从 0.2.6 改成 0.2.7：`MainForm.cs` 的 `LauncherVersion`，csproj 的 `Version`（0.2.7）、`FileVersion`（0.2.7.0）、`InformationalVersion`（0.2.7），以及 README 和 `说明.txt` 里的当前版本。代码逻辑与 0.2.6（含 `2a70025` 的手动关闭判定和弹窗长度限制）相同，协议、证书、补丁、自更新均未改。

- `launcher_native\build\TBA_Launcher.exe` 和 `dist\TBA_Launcher.exe`：270,848 字节，SHA-256 `D665261779A774F3B6B22F9A97DF874B4593D8C81D93F72030EB7013D17D9837`；构建 0 warning / 0 error。
- `FileVersion 0.2.7.0`，`ProductVersion 0.2.7`，窗口标题“TBA 启动器 0.2.7”。
- 资源仍只有 `TbaLauncher.app.ico`、`TBA_release.cer`；证书 1002 字节，SHA-256 `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`。
- 启动真实 hub 检查正常：`launcher_version=0.2.6 launcher_seq=202612260750`，`policy_seq=202612250747`，`patches=0`。这是 0.2.7 手动分发的包，和 hub 上的 0.2.6 哈希不同所以 `launcher_update=True`，属正常。
- 其余功能测试沿用下面 0.2.6 的记录。

## 0.2.6（2026-12-26）

这一版是在 0.2.5（`93c918d`）的基础上改的。`MainForm.cs` 的 `LauncherVersion` 和 csproj 的版本一起升到 0.2.6，`FileVersion` 为 0.2.6.0。三通道协议、默认 hub/server，以及 HubRelease、UpdateLogic、DeltaPatch、SelfUpdate、Downloader、NewsService 和证书加载都没有动。

### 改了什么

- 新增 `_signedPckMeta`。启动时在 `MigrateLayout` 之后从 `install.json` 的 `pck_sha256`、`pck_size` 读取；更新安装完、切换版本后，跟 `_signedExeMeta` 一起换成新值，同时清掉旧的哈希缓存。
- `PlayAsync` 在启动引擎前先校验 exe，再校验 PCK。PCK 的期望值先看 `_signedPckMeta`，没有再看 `install.json`；两边都拿不到有效值就不启动，提示“无法获取游戏数据校验信息，请先点‘检查更新 / 下载更新’或重新下载完整客户端。”
- 校验按“文件在不在、大小对不对、完整算一遍 SHA-256”的顺序来，哈希放在 `Task.Run` 里算，算完还会确认大小和修改时间没有变。exe 仍按路径、大小和修改时间缓存结果；PCK 每次启动都重新计算，不走缓存。失败时弹窗列出期望和实际的 SHA-256、大小，日志写 `pck verify failed ...`，不会设置 `_gamePid`，也不会出现“游戏已启动”。
- `EnsureInstalledMetadata` 以前发现 `install.json` 和当前文件的 build 或大小对不上，就会用当前文件重算哈希写回去，结果损坏的 PCK 反而被当成了期望值。现在 `install.json` 里四项（`exe_sha256`、`pck_sha256` 为 64 位十六进制，两个 size 大于 0）都有效时直接保留。只有旧目录或手工包缺这些字段时，才按当前文件建立基线，日志里记一条 `install metadata baseline（TOFU），非签名校验`。exe 和 PCK 都按这个规则处理。
- 启动参数改为 `--verbose --log-file game-start.log`；有邀请时邀请参数仍放在 `--` 后面。启动前会删掉上一次的 `engine/game-start.log`。
- 启动后有 2.5 秒观察期：轮询进程是否退出，同时记录游戏窗口（`MainWindowHandle`）有没有出现过。退出时如果退出码是 0 且窗口出现过，按玩家正常关闭处理（`game closed normally within 2.5s`），走正常退出流程、不弹警告；始终没见到窗口就退出（不管退出码 0 还是非 0）走 `HandleEarlyGameExit`，把退出码、日志路径和日志最后 20 行写进 `launcher.log`，弹窗只显示最后 4 行（每行最多 100 字符）的预览。
- 超过 2.5 秒还在运行，才记“游戏已启动”，然后用后台任务等待进程退出。退出后清掉 `_gamePid` 和 `_gameRunning`，界面显示“游戏已退出（exit code X）”，日志记运行时长，按钮恢复成“开始游戏”。启动后 10 秒内退出都会把 `game-start.log` 的末尾附到 `launcher.log`；只有退出码非 0 时才弹“游戏已退出”提示（退出码 0 是正常关闭，比如打开后马上自己关掉）。
- 游戏运行期间按钮显示“游戏运行中”并且不可点。文件缺失或损坏时按钮仍然能点，这样点下去能看到具体失败原因，而不是只有一个灰色的按钮。`KillGame` 主动结束的进程（比如邀请重开）不会被当成异常退出。

### 复查时修掉的几处

- `IsGameRunning` 会检查外部启动的游戏进程，并把 `_gameRunning` 置为 true，但 0.2.6 第一版没有定时刷新。外部启动的游戏关掉后，按钮就会一直停在“游戏运行中”。现在 `PollPendingInvite` 的每秒定时器里会刷新一次运行状态。实测：先直接启动 `TBA_demo_komeijiv_4.7.exe`，启动器按钮变成“游戏运行中”；外部进程结束后约 1 秒，按钮回到“开始游戏”，再点可以正常启动。
- 纯提示的确认弹窗以前也带一个“取消”按钮，因为 `ShowConfirm` 的四参数重载默认传了“取消”。现在没有确认动作（`action == null`）的提示只保留一个“知道了”。删除旧版本这类需要确认的弹窗不变。
- 删掉了失败弹窗里重复的说明。原来标题下写一句“本地游戏数据校验失败（文件可能下载不完整或已损坏）”，下面“原因”里再写一遍，结尾再劝一遍重新下载。现在只列文件、期望/实际 SHA-256、期望/实际大小和一行校验结果，最后提一句重新下载。
- 后来用户反馈：手动打开后几秒就关掉窗口，也会弹“游戏退出得很快”；弹窗把 20 行原始日志全部塞进 440 像素宽的卡片，内容太长，超出了启动器窗口。现在退出码 0 且窗口出现过的快速关闭只更新状态，不弹提示；非 0 的快速退出才提示，日志预览最多 4 行、每行 100 字符。`LayoutConfirm` 也加了高度上限，正文过长时用“内容较长，已省略”截断，卡片不会再超出窗口。

### 最终构建

Windows 这边的 dotnet 只有 runtime，没有 SDK，所以用 `launcher_native\build.ps1` 的 WSL Ubuntu-26.04 分支（把 `C:\Program Files\dotnet\` 临时从 PATH 里去掉，让脚本走到 `$HOME/tools/dotnet`）。结果是 Build succeeded，0 Warning，0 Error。

- `launcher_native\build\TBA_Launcher.exe` 和 `dist\TBA_Launcher.exe`：270,848 字节，SHA-256 `58655DB203855242DFF0CF4DC7F1FC86F63348BBC32FF122EAF794EBA3007C87`。
- `FileVersion` 0.2.6.0，`ProductVersion` 0.2.6，窗口标题“TBA 启动器 0.2.6”。
- 用 Windows PowerShell 5.1 的 `ReflectionOnlyLoadFrom` 看最终 exe 的资源，只有 `TbaLauncher.app.ico` 和 `TBA_release.cer`；证书 1002 字节，SHA-256 `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`。`dist\TBA_release.cer` 没有变。

下面这些功能测试大多是在 0.2.6 第一版构建（SHA-256 `270696A5D87C1F76E927E48BEBF76CDA6B45F3EB0CFD55F6B68D047487109596`）上跑的。之后修了弹窗按钮、文案、运行状态刷新，以及这次的手动关闭判定和弹窗长度限制。最终构建复测了以下场景：GUI 窗口出现后 1.4 秒 exit0（不弹提示）、启动 4 秒多后手动 WM_CLOSE exit0（不弹提示）、4.4 秒后 exit3（弹短提示）、无窗口 exit0（仍判启动失败），以及真实客户端启动并在 6.7 秒时手动关闭（不弹提示）。PCK、更新、自更新、版本切换、公告的回归是在之前的构建上跑的，相应代码此后没有改动。

### 测试环境

- 测试目录 `test-026` / `test-026b` 都是临时的，已经删掉。
- 伪引擎是用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译的小程序（5000 多字节），运行时把参数写进 `engine\fake-engine-started.txt`，往当前目录写 `game-start.log`，再按 `engine\mode.txt` 选择立即以 exit0 或 exit3 退出，或者睡若干毫秒后退出。每个测试 app 都是独立目录，放入 0.2.6 exe、伪引擎、测试 PCK 和对应的 `install.json`。
- 真实引擎测试是先把 `G:\PC\TBA\engine`（exe 109,160,448 字节，PCK 106,939,620 字节，SHA-256 分别是 `c42eb5d1...09f95c` 和 `1aa3a731...e6b5`）只读复制到隔离目录，再做测试。`G:\PC\TBA` 本身没有改动。

### PCK 校验

有效 PCK 和 exe 校验都能通过，日志是 `exe verify ok ...`、`pck verify ok sha=... size=200000`，随后引擎启动，2.5 秒后写“游戏已启动：pid=...”。

PCK 缺失时日志里有 `pck verify failed missing=True ... actual_size=0 reason=缺少游戏数据。`，弹窗标题是“缺少游戏数据”，伪引擎没有启动，也没有生成 `fake-engine-started.txt` 或 `game-start.log`。

PCK 从 200000 字节截到 199000 字节时，`pck verify failed ... expected_size=200000 actual_size=199000 reason=游戏数据大小不符。`，没有启动。

把 PCK 中间 64 个字节改坏、但保持 200000 字节时，`pck verify failed ... actual=430c1a9f...eca0 expected_size=200000 actual_size=200000 reason=游戏数据 SHA-256 不一致。`，没有启动。弹窗里有期望和实际的 SHA-256 以及大小。

还有一种情况是既没有 `_signedPckMeta`，`install.json` 里也没有可用的 PCK 信息（比如只有 exe、没有 install.json 的手工目录）。这时日志是 `pck verify failed: no expected metadata`，弹窗提示无法获取游戏数据校验信息，没有启动。

远端最新版本和本地安装不一致的情况也验证过。用 production 0.2.6 对真实 hub 检查，日志里 `ready hub build=20261225-0747-5fecf79 ... pck_update=True engine_update=True launcher_update=True`，远端 PCK 是 106,939,620 字节，而测试 app 的 `install.json` 期望的是自建的 200000 字节 PCK。点“开始游戏”后仍按本地的 `install.json` 校验通过（`pck verify ok sha=168dd0f2...cf size=200000`），伪引擎正常启动。换成嵌 mock 证书的测试构建加 mock hub 也是一样。

### install.json 的期望值

把有效 app 的 PCK 截到 150000 字节后重启 0.2.6：重启前后 `install.json` 的 SHA-256 一样，里面仍是原始的 `pck_sha256`（`168dd0f2...cf`）和 `pck_size=200000`，日志里没有 baseline 行。点开始游戏后 `pck verify failed ... expected_size=200000 actual_size=150000`，没有启动。

把 exe 追加 8 个字节（5632 变 5640）后重启：`install.json` 里的 `exe_size=5632` 也没有被改掉，点开始游戏报 `exe verify failed ... expected_size=5632 actual_size=5640`。

删掉 install.json（模拟没有基线的旧目录）再启动，会重新生成 `install.json`，四项取当前文件的实际值；`launcher.log` 有两条 `install metadata baseline（TOFU），非签名校验`。之后点开始游戏校验通过并启动。

真实客户端复制的目录也试了：把 106,939,620 字节的 PCK 截到 106,938,620 字节，重启 0.2.6。`install.json` 没变，点开始游戏马上报 `pck verify failed ... expected_size=106939620 actual_size=106938620`，没有启动真实引擎。清空后的 launcher.log 里只有 `pck verify failed` 和 `FAIL`，没有“游戏已启动”，也没有 TBA_demo 进程。

### 启动参数和退出

- 伪引擎 `exit0`：`game exited early: pid=... exit=0 elapsed=0.3s log=...\engine\game-start.log`。launcher.log 带上了日志末尾两行，后面是 `FAIL: 游戏启动后立即退出（exit code 0）。请查看 engine\game-start.log 或联系服主。` 弹窗标题“游戏启动失败”，显示退出码、运行时间、日志路径和最后几行，没有“游戏已启动”。
- 伪引擎 `exit3`：同样判失败，显示 `exit code 3`，日志末尾有 `[fake] fatal`。
- 强制 `sleep:16000:0`：2.5 秒后界面按钮变成“游戏运行中”，16.5 秒后自然退出，日志有 `game exited: pid=... exit=0 elapsed=16.5s`，界面显示“游戏已退出：exit code 0（运行 16.5 秒）”，按钮恢复。跑过 10 秒的退出不会弹快速退出提示。
- 强制 `sleep:6500:0`（修复前的旧构建）：6.9 秒后退出，launcher.log 追加了 game-start.log 的末尾，界面弹“游戏已退出”，附退出码和日志，按钮恢复。这条后来按用户反馈改掉了：exit 0 的正常关闭不再弹提示。
- 邀请：在 8890 端口起了一个只回 `/api/v1/rooms/testroom` 的本地 mock，再用 `tba://join?room=testroom` 启动。伪引擎收到的参数是 `--verbose --log-file game-start.log -- --invite-room=testroom --server=http://127.0.0.1:8890`（.NET 把命令行的引号去掉了）；日志里的命令行是 `... --server="http://127.0.0.1:8890"`。`engine\game-start.log` 正常生成。
- 真实引擎：用 production 0.2.6 启动复制过来的真实客户端，`exe verify ok ... c42eb5d1...`、`pck verify ok sha=1aa3a731...e6b5 size=106939620`，随后 `游戏已启动：pid=32572（存活超过 2.5 秒）`。Godot 进程存活，窗口标题“TBA 重制 demo”，Responding 为 True；`engine\game-start.log` 开头是 `Godot Engine v4.7.stable.official.5b4e0cb0 - https://godotengine.org`。这时启动器按钮是“游戏运行中”。向游戏窗口发 `WM_CLOSE` 后进程退出，`launcher.log` 记录 `game exited: pid=32572 exit=0 elapsed=34.0s`，界面显示“游戏已退出：exit code 0（运行 34.0 秒）”和状态“游戏已退出（exit code 0）”，按钮恢复成“开始游戏”。
- 最终构建的复测（Windows 实机）：
  - GUI 伪引擎：窗口出现后 1.2 秒自动 exit 0，日志有 `game closed normally within 2.5s: pid=... windowSeen=True` 和 `game exited: pid=... exit=0 elapsed=1.4s`；界面直接显示“游戏已退出（exit code 0）”，没有弹窗（`screenshots/accept-026-manual-close-within-2s.png`）。
  - GUI 伪引擎：等到“游戏已启动：pid=28912”后手动发 WM_CLOSE，4.1 秒时 exit 0；`game exited: pid=28912 exit=0 elapsed=4.1s`，没有弹窗，按钮恢复（`screenshots/accept-026-manual-close-no-popup.png`）。
  - 真实客户端（最终构建）：`pck verify ok ... 1aa3a731...e6b5 size=106939620`，`游戏已启动：pid=20620`，窗口“TBA 重制 demo”。6.7 秒时发 WM_CLOSE，记录 `game exited: pid=20620 exit=0 elapsed=6.7s`，界面只显示“游戏已退出（exit code 0）”，没有弹窗（`screenshots/accept-026-realgame-after-exit.png`）。
  - GUI 伪引擎：启动成功后在 4.4 秒以 exit 3 退出，仍会弹出“游戏已退出”，里面只显示最后 4 行（每行截到 100 字符）的日志，弹窗完整落在窗口内（`screenshots/accept-026-quick-exit-short.png`）。
  - 无窗口的 console 伪引擎立即 exit 0：仍记录 `game exited early: ... exit=0 elapsed=0.4s` 和 `FAIL: 游戏启动后立即退出（exit code 0）...`，弹“游戏启动失败”，没有因为这次改动被放过。

### 回归

- 真实 hub：production 0.2.6 对 `https://tba-hub.komeijiv.cn` 检查成功，日志里 `hub release build=20261225-0747-5fecf79 ... launcher_version=0.2.5 launcher_seq=202612251325 ... policy_seq=202612250747`，`ready hub ... patches=0`。`/pck/latest`、`/policy`、`/launcher/latest`、`/engine/latest?engine=4.7` 都能验签解析。真实 hub 目前还没有 0.2.6 的 launcher 清单，`patches` 也是空的。
- mock 构建：把最终源码复制到 `test-026\src-mock`，只把 `TBA_release.cer` 换成 `test-artifacts\mock\TBA_release.cer`，用 WSL dotnet 编译通过。产物 269,824 字节，SHA-256 `1EB1822107E69DDDF76DDB24800309ED1C9EAECB650DDFEC1AAE2564CDE5CA47`。对 `mock_hub_v2.py --launcher` 的检查成功，日志 `hub release build=20261225-1200-mock ... launcher=True launcher_version=0.2.3-mock ... patches=0`，三个组件都识别为需要更新。测试构建里嵌的是 mock 证书，发布 exe 里没有。
- mock 自更新：在上面这个测试构建里点“下载更新”，mock hub 的 launcher、exe、PCK 都下载成功，`self-update helper started`，之后 `launcher-update.log` 记 `self-update ok`。新 exe 的 SHA-256 变成 mock hub 的 launcher 资产 `4AF92D9BD0AFA593064482B4A05424D388B314246836DD9EEB50B090D2F2E133`，`update/` 清空，`engine/install.json` 更新成新 build 和 engine_id/engine_seq。新进程是 0.2.2 的 production 内置证书，对 mock 签名的 hub 报签名校验失败，说明 mock 证书没进新 exe。SelfUpdate.cs 没改过，这里只是确认下载、安装、helper 替换这条链路还能走通。
- 版本切换：在 fake app 的 `versions/` 里放了一个旧版本的 `20261224-0000-old`（150,000 字节 PCK、同伪引擎、对应的 `.json`）。通过界面“版本管理”点“使用”后，`engine/` 换成旧版本的文件，`install.json` 写进旧版本的期望值（`pck_size=150000`，`pck_sha256=36bee7bb...85fd2`）。重启 0.2.6 后点开始游戏，`pck verify ok sha=36bee7bb...85fd2 size=150000`，伪引擎启动。
- 公告：production 0.2.6 加 `news_mock.py` 的本地 mock，仍然会弹“新公告”窗口，Markdown、滚动条、原生深色标题栏都正常。
- 补丁选择和解码这次没有重跑。`DeltaPatch.cs`、`UpdateLogic.cs` 相对 0.2.5 没有改动，真实 hub 的 `patches` 是空的，mock hub 也是 `[]`，手上没有现成的补丁资产。之前 0.2.5 的 141 项纯逻辑 harness 记录还在下面，可以对照。
- 0.2.1 时的 `test-artifacts/launcher-test-net9` 纯逻辑 harness 当前 Windows 副本里没有这个工程，这次没有重跑。

### 没做和要注意的

- 没有生成或签署 0.2.6 的 launcher 清单，没有上传 OSS，也没有发布 Hub。PCK、引擎、Hub、服务端和签名脚本都没改。代码已推送（提交 `25e8c31`）；之后针对手动关闭和弹窗长度的修复是新的本地提交。
- 真实 hub 上的 launcher 记录还是 0.2.5。真正的 0.2.5 升 0.2.6 自更新要等清单发布后再测，这次只做了 mock 回归。
- TOFU 基线只用于缺 `install.json` 的旧目录和手工包，它不是签名校验；建立之后就以这份值作为启动检查的期望值。
- 直接双击引擎 exe 仍然不经过启动器的 PCK 校验，也没有这些失败提示。文档里已经建议从启动器进入游戏。

## 0.2.5（2026-12-25，公告窗口原生深色标题栏 + 圆角按钮修复）

- 用户反馈：0.2.4 公告“查看全部”按钮四角残留底色，且希望公告使用与主启动器一致的原生
  窗口顶部（深色标题栏、应用图标、标题、系统窗口按钮）。
- 版本升级到 `0.2.5`；三通道/自更新/补丁/证书和数据逻辑未改。

### 改动

- `NewsDialogForm` 从 `FormBorderStyle.None` 改回原生 `FixedDialog` 标题栏：使用应用图标
  `Icon.ExtractAssociatedIcon(Application.ExecutablePath)`，标题“新公告”/“公告”，
  通过 `DwmSetWindowAttribute(20/19/33)` 应用深色标题栏和圆角窗口外观，与主启动器一致。
- 移除了内容区里重复的自绘“×”关闭按钮（系统标题栏已有原生关闭按钮），保留底部
  “查看全部 / 知道了”按钮；ESC 由 `NewsDialogForm.OnKeyDown` 统一关闭。
- 修复 `NewsButton.OnPaint` 未清空父背景导致圆角外残留亮色底的问题：绘制前
  `e.Graphics.Clear(Parent.BackColor)`，再绘制圆角填充与边框。
- 保留 0.2.4 的深色卡片、大标题/大号 Markdown 正文、长正文滚动条与圆角 UI。

### 构建与验证（PASS）

- `launcher_native\build.ps1`（WSL SDK 兜底）：**Build succeeded, 0 warning / 0 error**。
- 最终 `launcher_native\build\TBA_Launcher.exe` = `dist\TBA_Launcher.exe`：
  **262,144 字节**，SHA-256
  `B70709C40B4FBE5E4DBBE8D3A9648F59516F42FE6DF08F407CC79C7B74E2C900`。
- 用长 Markdown 公告 mock 测试：弹窗窗口标题为“新公告”，顶部为与启动器相同的深色
  原生标题栏、应用图标与系统关闭按钮；底部按钮为干净圆角，无底色残留。
  截图：`screenshots/accept-025-markdown-popup.png`。
- 用户反馈截图中正文位于较下方是用户手动向下滚动所致，不是启动时自动滚动异常。
- 0.2.4 的 `screenshots/accept-024-markdown-list.png` 仍可查看同一套放大字号/深色卡片
  的列表布局；0.2.5 对 `NewsForm` 也套用同一原生标题栏基类。
- 内嵌 production 证书未改（`TBA_release.cer`, 1002 字节, SHA `b7aab...7192`）。

## 0.2.4（2026-12-25，公告弹窗/列表界面美化与字号放大）

- 基线：`9f1733d`（0.2.3 公告 Markdown / 完整正文弹窗）。
- 用户反馈：公告弹窗和列表显得简陋，正文文字太小。本轮只调整公告界面与排版。
- 版本升级到 `0.2.4`（`LauncherVersion` / csproj `0.2.4` / `FileVersion 0.2.4.0`），
  三通道接口、自更新、增量补丁、证书和数据逻辑未改。

### 改动

- 新增 `NewsUi.cs`：公告统一的深色无边框窗口基类 `NewsDialogForm`（带外框、阴影、
  拖动）、自绘圆角 `NewsButton`、圆角 `NewsCardPanel` 与标题标签样式。
- 重做 `NewsPopupForm`：
  - 720×580 无边框深色窗口，Gold 小标题 eyebrow、24px 标题、12px 时间；
  - 正文放在圆角卡片内，长正文垂直滚动；
  - 底部“查看全部 / 知道了”为自绘圆角按钮，“知道了”为主色；
  - “还有 N 条新公告”移到右上角，窗口标题为“新公告”，支持 ESC 关闭与拖动。
- 重做 `NewsForm`：880×580 无边框深色两栏卡片；左侧自绘列表（更大行高、置顶标记、
  选中圆角高亮），右侧标题/时间/正文卡片；标题与正文增大。
- `MarkdownView` 字号明显放大：正文 16px、H1 26px、H2 21px、H3 17px、代码 14px；
  标题/粗体/列表/引用/代码/链接仍按 Markdown 渲染，HTML/脚本仍作为普通文本。
- 自动弹窗增加异常 DebugLog（`news popup:`）便于定位弹窗构造失败，不抛出到 UI。

### 构建与测试（PASS）

- `launcher_native\build.ps1`（WSL SDK 兜底）：**Build succeeded, 0 warning / 0 error**。
- 产物 `launcher_native\build\TBA_Launcher.exe` = `dist\TBA_Launcher.exe`：
  **262,144 字节**，SHA-256
  `1D521859408049987C4C56F7163C3F1C45FD04F538AF9A875A5CBF8988C95DD5`；
  `FileVersion 0.2.4.0` / `ProductVersion 0.2.4`。
- 用 `test-artifacts/mock/news_mock.py`（长 Markdown 公告）在 clean 临时目录运行 0.2.4：
  - 自动弹窗实际显示“新公告”（720×580，窗口标题正确），完整正文、约 16px 正文；
  - 截图可见深色无边框弹窗、卡片、大标题、Markdown 格式与长正文滚动条；
    截图 `screenshots/accept-024-markdown-popup.png`；
  - 点击“查看全部”打开 880×580 深色两栏公告列表，左侧为圆角高亮列表项，右侧大标题、
    时间、Markdown 正文及滚动条；截图 `screenshots/accept-024-markdown-list.png`；
  - 已读状态写入 `news_state.json`：`initialized=true, read_ids=["101"]`。
- 内嵌生产证书资源未改（仍为 `TBA_release.cer` 1002 字节，
  SHA `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`）。
- 本轮没有重跑 0.2.3 的真实 hub / mock 图片正文测试；数据与更新逻辑未改。

## 0.2.3（2026-12-25，公告 Markdown + 完整正文滚动弹窗）

### 基线

- 基线：`4bec495`（0.2.2 UI 清理，移除主界面服务器地址输入框）；工作区此前干净。
- 本轮版本升级：`LauncherVersion = "0.2.3"`，csproj `Version 0.2.3` /
  `FileVersion 0.2.3.0` / `InformationalVersion 0.2.3`。
- 未改三通道接口、自更新 helper、PCK 增量补丁、默认 hub/server 或进程名；
  未改 `SelfUpdate.cs` / `UpdateLogic.cs` / `DeltaPatch.cs`。

### 功能

- 新增 `MarkdownView.cs`：轻量 Markdown 渲染到 `RichTextBox`，支持标题、粗体、
  斜体、删除线、行内代码、代码块、列表、引用、分隔线、链接文字（显示为
  `文字 (URL)`）；不解析 HTML、不加载远程图片、不自动打开链接。
- 公告列表详情 `NewsForm` 从纯文本 `TextBox` 改为 `RichTextBox` + MarkdownView。
- 新公告自动弹窗改为独立的 `NewsPopupForm`：
  - 先取最新公告详情，再显示标题、发布时间、**完整正文**（Markdown 格式化）；
  - 正文区域 `RichTextBox` 垂直滚动，超长内容出现滚动条；
  - 多条未读仍只弹一次，显示“还有 N 条新公告。”；
  - 保留“查看全部 / 知道了”，关闭窗口（X）/ESC/知道了/查看全部后由调用方写入已读；
    `PollPendingInvite` 在公告弹窗打开时暂停处理邀请，避免抢主窗口交互。

### 构建

- 使用 `launcher_native\build.ps1`（临时从 PATH 移除无 SDK 的 Windows dotnet，
  走 WSL Ubuntu-26.04 `$HOME/tools/dotnet`）：**Build succeeded, 0 Warning(s), 0 Error(s)**。
- 产物：`launcher_native\build\TBA_Launcher.exe` = `dist\TBA_Launcher.exe`，
  **260,096 字节**，SHA-256
  `1F6747861FFA35A3A23DE169B2546D42221566EB346FE70B25F5C1F3EE706047`。
- `FileVersion 0.2.3.0` / `ProductVersion 0.2.3`；标题栏 `TBA 启动器 0.2.3`。
- 内嵌资源仍只有 `TbaLauncher.app.ico,TBA_release.cer`；证书 1002 字节、
  SHA-256 `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`（production）。

### 公告 Markdown / 长正文弹窗测试（PASS）

本地 `test-artifacts/mock/news_mock.py`（端口 8889，仅测试，不联网、不提交）返回一条
长 Markdown 公告，列表不含 body，正文由 `/api/v1/news/{slug}` 返回；客户端 clean 临时目录
只放 0.2.3 exe，`central_url=http://127.0.0.1:8889`：

1. **自动弹窗完整正文**：PASS
   - 启动后自动出现标题为“新公告”的独立弹窗（非仅提示“有新公告”）；
   - 显示标题 `Markdown 公告测试`、发布时间、完整正文；
   - 截图可见一级/二级标题、粗体、斜体、删除线、行内代码、列表、引用、链接文本；
   - `<script>alert('xss')</script>` 以普通文本原样显示，没有执行；
   - 链接只显示文字与 URL，不打开网页、不加载图片；
   - 正文区域显示垂直滚动条（长正文可滚动）；
   - 截图：`screenshots/accept-023-markdown-popup.png`。
2. **已读状态**：PASS
   - 点击弹窗“知道了”后关闭；`news_state.json` 为
     `{"initialized":true,"read_ids":["101"]}`。
3. **公告列表 Markdown**：PASS
   - 通过底部“公告”打开列表，详情读取 `/api/v1/news/markdown-test`；
   - 右侧正文同样按 Markdown 格式化并带垂直滚动条；
   - 截图：`screenshots/accept-023-markdown-list.png`。
4. **真实 Hub 启动回归**：PASS
   - 0.2.3 在 clean 目录（无外部证书）对真实 TBA-hub 运行：
     `/pck/latest`、`/policy`、`/engine/latest?engine=4.7` 验签成功；
     `/launcher/latest` 404 按契约跳过；无崩溃；
   - 真实 `/api/v1/news?limit=100` 返回 1 条 `test`，详情接口可用；
     当前公告较短，弹窗完整显示正文。
   - 真实 hub 目前 `patches=[]`、`launcher/latest=404`（因此当前不会实际触发
     增量补丁或启动器自更新；能力代码保留，不属本次公告改动）。

### 限制

- 本轮未重跑 0.2.2 的 mock 三通道/自更新/证书回归（相关文件未改；0.2.2 记录保留在下方）。
- 未用 production 私钥签名 0.2.3 launcher 清单；真实自更新仍需 lead 发布
  `client-launcher` 后验证；真实增量补丁需要 hub 发布 `patches[]` 后验证。
- Markdown 是内置轻量渲染器，不追求 CommonMark 全规范；不支持 HTML 渲染、远程图片
  下载、链接跳转；表格/图片按纯文本形式显示。

## 0.2.2（2026-12-25，内置 production 发布证书）

### 基线与提交

- 覆盖后的 0.2.1 三通道 v2 基线已验证：`MainForm.cs` 的 `LauncherVersion == "0.2.1"`，
  csproj `Version 0.2.1`，`DeltaPatch.cs` / `UpdateLogic.cs` 存在且可编译。
- 本地基线 commit：`4f2e530`（`chore: 同步 0.2.1 三通道 v2 源`）；未 push。
- 0.2.2 只改内置证书、版本号、说明/README/TEST_REPORT 与测试构建；未改三通道接口、
  `DeltaPatch.cs`、`UpdateLogic.cs`、默认 hub/server 或进程名。

### 0.2.2 构建

- Windows 上 `dotnet --version` 显示只有 runtime、没有 SDK；`build.ps1` 正确走
  WSL (Ubuntu-26.04) `$HOME/tools/dotnet/dotnet` 兜底（临时从 PATH 移除 Windows dotnet 路径）。
- 命令：

  ```powershell
  cd C:\Project\TBA-launcher
  # 临时从当前进程 PATH 移除 C:\Program Files\dotnet\，让 build.ps1 使用 WSL SDK
  .\launcher_native\build.ps1
  ```

  输出：`Build succeeded. 0 Warning(s) 0 Error(s)`。
- 产物（两处一致）：
  - `launcher_native\build\TBA_Launcher.exe`
  - `dist\TBA_Launcher.exe`
  - **253,952 字节**，
    SHA-256 `C25D14242D87BB2620E01B592A725F1896AC9448DF57EE7861E4589167207B63`
  - 版本：`FileVersion 0.2.2.0` / `ProductVersion 0.2.2` / 标题栏 `TBA 启动器 0.2.2`。
- csproj：`Version 0.2.2`、`FileVersion 0.2.2.0`、`InformationalVersion 0.2.2`；
  `EmbeddedResource Include="TBA_release.cer" LogicalName="TBA_release.cer"`。
- `launcher_native/TBA_release.cer` 与 `dist/TBA_release.cer` 相同：1002 字节 DER，
  SHA-256 `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`（production）。

### 内嵌证书资源验证（PASS）

- 用 Windows PowerShell 5.1 `ReflectionOnlyLoadFrom` 读取最终 exe 的 manifest resources：

  ```text
  resources=TbaLauncher.app.ico,TBA_release.cer
  embedded bytes=1002 sha=b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192
  ```

- 资源名 `TBA_release.cer` 存在，字节数 1002，SHA-256 与 production 证书完全一致；
  未嵌入 `app.ico` 之外的测试证书/私钥文件。

### 无外部证书运行真实 Hub（PASS）

- 仅把 `TBA_Launcher.exe` 复制到 `test-022-clean/app`（目录内**没有** TBA_release.cer、
  没有 launcher.json、没有 engine/versions），启动 0.2.2。
- 窗口标题 `TBA 启动器 0.2.2`，界面显示“安全检查文件已加载（内置）”且右侧“安全检查：
  已通过”（截图 `screenshots/accept-022-embedded-clean.png`）。
- 自动检查真实 TBA-hub 0.2.1+ 三通道成功（日志）：

  ```text
  hub latest https://tba-hub.komeijiv.cn/api/v1/client/pck/latest
  GET https://tba-hub.komeijiv.cn/api/v1/client/launcher/latest -> HTTP 404
  launcher/latest 404：中央没有启动器记录，跳过启动器更新
  hub release build=20261225-0747-5fecf79 seq=202612250747 engine=4.7 launcher=False ... engine_id=4.7-20261225-0747-5fecf79 engine_seq=202612250811 patches=0 policy_seq=202612250747
  ready hub ... engine_update=True pck_update=True game_update=True launcher_update=False
  ```

- 结果：没有外部证书不再报“缺少安全检查文件”，production 签名清单验证成功。
- 限制：真实 hub 的 `/launcher/latest` 目前 404（未发布 launcher），因此真实检查按契约
  跳过启动器更新；真实引擎/PCK 大文件下载本轮未执行。

### 主界面 UI 清理（2026-12-25，用户反馈后）

- 用户指出主界面的“连接服务器 / 服务器地址”已经无用：0.2.1+ 更新检查只访问 TBA-hub，
  不再从游戏 server 取版本。
- 本轮移除主界面 `_serverBox`/`_serverHost` 控件及对应标题/提示输入区域；
  左栏标题改为“更新中心”，副标题“更新与验签只使用 TBA-hub。”。
- `server_url` 不参与更新检查；仅保留在 `launcher.json` 和内部 `_serverUrl` 字段中，
  供邀请链接（旧 `join?room=` 无 server 参数时使用配置；跨服邀请由 hub 解析 public_url）
  和旧 state 兼容。配置仍会原样保存，不会因 UI 移除而丢失。
- 重新构建 0.2.2：0 warning / 0 error；exe 大小 253,952 字节、SHA-256
  `C25D14242D87BB2620E01B592A725F1896AC9448DF57EE7861E4589167207B63`；
  内嵌资源仍为 `TbaLauncher.app.ico,TBA_release.cer`（1002 字节，
  production SHA `b7aab...7192`）。
- 无外部证书干净目录运行 + 真实 hub 三通道检查 PASS（server_url 设为不可达
  `http://127.0.0.1:1` 仍成功；配置中的 server_url 保留）；截图
  `screenshots/accept-022-no-server-field.png`。
- 说明：前面的 0.2.1→0.2.2 helper mock 实测针对清理前的 0.2.2 构建
  `4AF92D...2F2E133`；清理仅改主界面输入框/布局、settings 读写与邀请读取路径，
  LoadCert、三通道解析、SelfUpdate 未改，最终构建已重新通过真实 hub 验签检查。

### 外部文件不覆盖内置（PASS）

- 在 exe 同目录放入旧 mock 证书（SHA-256
  `d99587180a9570f582d473075b600c3ba25726c4c9af2f1d593601dbda715504`），指向真实 hub：
  - UI 仍显示“内置”（截图 `screenshots/accept-022-external-mock-cert.png`）；
  - 真实 hub（production 签名）仍验签成功并完成三通道检查，证明使用的是内嵌 production
    公钥，不是外部 mock 证书。
- 再把 `central_url` 指向本地 mock-signed v2 hub（`http://127.0.0.1:8878`，使用同一把
  mock key 签名 pck/policy/engine）：

  ```text
  envelope signature verify failed
  FAIL: 更新中心签名校验失败，已停止更新。
  ```

  结果：外部 mock 证书没有放行 mock-signed 响应；内置 production 证书优先级为权威。

### mock-cert 隔离测试构建与三通道回归（PASS，仅测试）

- 原 0.2.1 package 的 `test-artifacts/launcher-test-net9/` 不在 Windows 副本；本轮没有该
  纯逻辑 harness，改为最小可复现测试：
  1. 复制 `launcher_native` 源码到 `test-022-build/src`（发布源码未动）；
  2. 仅把隔离副本中的 `TBA_release.cer` 替换为 `test-artifacts/mock/TBA_release.cer`；
  3. WSL `dotnet build -c Release`：0 warning / 0 error，测试 exe SHA-256
     `0D10A0B004A68BAB21DE9E2B2701F63533BBECBB00AD0C0D0D2D78BEA0994DAA`；
  4. 用 `test-artifacts/mock/mock_hub_v2.py --port 8878 --launcher` 启动本地 v2 三通道
     mock（mock key 签名）；测试 exe 单独运行（无外部证书）。
- 结果（日志）：

  ```text
  testbuild cert=d99587180a9570f582d473075b600c3ba25726c4c9af2f1d593601dbda715504
  hub release build=20261225-1200-mock seq=202612251200 engine=4.7 launcher=True
    launcher_version=0.2.3-mock launcher_seq=202612251201
    engine_id=4.7-20261225-1200-mock engine_seq=202612251200 patches=0 policy_seq=202612251200
  ready hub ... launcher_update=True
  ```

  `state.json` 正确写入 `build_seq/security_min/revoked_builds/revoked_launchers/revoked_engines/
  launcher_seq/engine_seq`。三通道验签与高水位通过（PASS）。
- **发布 exe 没有使用 mock 证书**：发布 exe 的嵌入资源哈希仍是 production `b7aab...`；
  mock 测试证书/私钥只在被 `.gitignore` 忽略的 `test-artifacts/` 与临时隔离构建中。

### 0.2.1 → 0.2.2 自更新兼容性（mock 路径实测 helper，PASS/限制）

- 从本地基线 commit `4f2e530` 构建临时 0.2.1（SHA-256
  `98A05F58328DBE2929311B1B7CA285F0240613B3D753BA82E8BE8AB48833DA7C`，
  外部 mock 证书），对同一 mock v2 `--launcher` hub 验证成功：
  `launcher_version=0.2.3-mock`、`launcher_seq=202612251201`、`launcher_update=True`。
- 上面的 0.2.2 内置 mock-cert 隔离测试构建也对同一份三通道 launcher 清单验证成功；
  说明 0.2.1 外部证书路径与 0.2.2 内嵌资源路径能验签同一签名信封形状。
- **实际执行了 mock 自更新 helper 替换**：在上述 0.2.1 临时 app（exe SHA
  `98A05F...DA7C`、外部 mock 证书）点击“下载更新”，mock v2 `--launcher` 清单的
  launcher 文件是清理前 0.2.2 production exe（SHA `4AF92D...2F2E133`）：
  - 日志：下载启动器/游戏 exe/PCK 到 versions，`self-update helper started`；
  - 12 秒后旧 PID 54328 消失，新进程 PID 51264 标题 `TBA 启动器 0.2.2`；
  - `launcher-update.log`：`self-update ok`；目标 exe SHA 变为 `4AF92D...2F2E133`；
    `update/` 为空，`versions/` 与 state 保持；
  - 新 0.2.2 进程（内嵌 production 证书）再请求 mock-signed hub 时记录
    `envelope signature verify failed`，证明替换后使用的是 production 内置证书，
    mock 证书没有进入新 exe。
- **限制**：这是用 mock 私钥签署的 launcher 清单 + mock-cert 0.2.1 的兼容性实测，
  不是 production 私钥签名的真实线上 0.2.1→0.2.2 升级（本轮未打真实签名包）。
  待 lead 发布 0.2.2 `client-launcher` 后做真实升级复测；`SelfUpdate.cs` 未改。
- 本轮未重新运行 0.2.1 的 141 项纯逻辑 harness，也未做真实 PCK 增量补丁解码/大文件下载；
  `DeltaPatch.cs`、`UpdateLogic.cs` 与 0.2.1 基线逐字相同且随 0.2.2 编译 0 warning。

### 0.2.2 文件清单与边界

- 修改：`launcher_native/MainForm.Logic.cs`（LoadCert 内嵌优先、移除主界面服务器控件相关读写）、
  `launcher_native/MainForm.cs`（版本、移除服务器地址控件/布局）、
  `launcher_native/MainForm.Paint.cs`（左栏改为“更新中心”）、
  `launcher_native/launcher_native.csproj`（版本+资源）、
  `README.md`、`TEST_REPORT.md`、`launcher_native/说明.txt`。
- 新增：`launcher_native/TBA_release.cer`（production 公钥证书，进 git）。
- 未改动：三通道接口、DeltaPatch/UpdateLogic、SelfUpdate、默认 hub/server、进程名；
  未签名、未生成 launcher.manifest.json/signed-launcher.json、未上传 OSS、未发布 Hub、
  未 git push。
- `dist/`、`launcher_native/build/`、`test-artifacts/` 仍被 `.gitignore` 忽略；
  交付 exe 位于 `launcher_native/build/` 与 `dist/`。

## 0.2.1（2026-12-24）

环境：WSL（Ubuntu 26.04）交叉构建 net48；宿主机 .NET SDK 9.0.321 +
`Microsoft.NETFramework.ReferenceAssemblies 1.0.3`；Docker `mcr.microsoft.com/dotnet/sdk:9.0`
兜底验证；未运行 WinForms（无 Windows 桌面）。

### 0.2.1 构建

- 命令（宿主机 dotnet，0 warning / 0 error）：

  ```bash
  cd preview-hub/refs/TBA-launcher-0.2.0/launcher_native
  export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 \
    DOTNET_CLI_HOME=$PWD/.dotnet-home NUGET_PACKAGES=$PWD/.nuget \
    DOTNET_ROOT=$HOME/tools/dotnet TMPDIR=$PWD/.tmp
  mkdir -p .tmp
  ~/tools/dotnet/dotnet build launcher_native.csproj -c Release -v:minimal
  ```

  输出：`Build succeeded. 0 Warning(s) 0 Error(s)`；产物 `bin/Release/net48/TBA_Launcher.exe`。
- `launcher_native/build.sh` 在本沙箱中宿主 dotnet 的首次 restore 报
  `mkdirat(".dotnet") EROFS`（沙箱可写路径/XDG 环境问题，非工程问题）；脚本自动走
  `--no-restore` 成功，且此前也验证过 Docker `mcr.microsoft.com/dotnet/sdk:9.0`
  兜底成功（均为 `Build succeeded. 0 Warning(s) 0 Error(s)`），产物
  `launcher_native/build/TBA_Launcher.exe`。
- 清理 `bin/`、`obj/` 后重新构建可复现同一产物：`launcher_native/build/TBA_Launcher.exe`，
  **253,952 字节**，
  SHA-256 `6B2FCC0108FBCC82B4D38224D1B9D449392C622D8876A291BCE8ED168EC469B3`
  （与 `bin/Release/net48/TBA_Launcher.exe` 一致）。
- 版本：**0.2.1**（csproj `Version 0.2.1` / `FileVersion 0.2.1.0` /
  `InformationalVersion 0.2.1`；标题栏常量 `LauncherVersion = "0.2.1"`）。
- 无第三方依赖，目标 net48；`DeltaPatch.cs`（task-9 提供，703 行）在此 net48 构建中
  0 warning / 0 error。
- 注意：`dist/TBA_Launcher.exe` 仍为 0.2.0 旧产物（`/dist/` 被 `.gitignore` 忽略，
  不在启动器写入范围）；发布时需把 `launcher_native/build/TBA_Launcher.exe` 复制分发。
- 本版为 v2 清理后的重建（删除旧 `/latest`/bundle/旧全量兼容代码后体积由 256,000 降为
  253,952 字节）；版本仍为 0.2.1。

### 0.2.1 纯逻辑 / mock hub harness

位置：`test-artifacts/launcher-test-net9/`（被 `.gitignore` 忽略，不随仓库发布）。
net9.0 控制台程序，链接生产 `Json.cs`/`Models.cs`/`HubRelease.cs`/`UpdateLogic.cs`/
`DeltaPatch.cs`（`Json.cs` 通过测试侧 `Compat.cs` 提供 net9 版 `JavaScriptSerializer`
最小实现，生产文件未改）；用自签 RSA 与内存 `HttpMessageHandler` 模拟 TBA-hub
三通道接口，不依赖网络/真实证书/WinForms。

运行：

```bash
cd preview-hub/refs/TBA-launcher-0.2.0/test-artifacts/launcher-test-net9
~/tools/dotnet/dotnet build launcher-test.csproj -c Release
~/tools/dotnet/dotnet bin/Release/net9.0/launcher-test.dll
```

结果（日志 `test-artifacts/launcher-test-net9/test-output.log`）：
**PASS=141，FAIL=0**（退出码 0）。覆盖（v2 清理后，旧 `/latest`/bundle/旧 build.files
回退相关用例已删除，改为断言直接失败且不请求旧接口）：

1. **三通道拉取**：`/pck/latest` → `/policy` → `/launcher/latest` →
   `/engine/latest?engine=4.7` 的请求顺序与字段解析；`patches[]`（含相对 URL 解析）、
   `LauncherVersion/LauncherSeq`、`EngineId/EngineSeq`、policy 撤销列表；全程不请求旧
   `/api/v1/client/latest`。
2. **补丁选择**：`from_size`+`from_sha256` 匹配且算法 `tba-delta-v1` 才选中；
   `zstd-patch-v1`/大小或哈希不匹配/空输入均返回 null；哈希大小写不敏感；
   `DeltaPatch.Algorithm`/`CanApply` 行为。
3. **`/pck/latest` 必须成功（404/409/错误均失败，不回退）**：
   - 404（无记录）、409（已撤销）、500、网络失败、200 坏 JSON 均直接失败，且只请求
     `/pck/latest` 这一个接口，不再请求旧 `/latest`/policy/launcher/engine；
   - 旧 `kind="client-build"` → 拒绝（提示需要 `client-pck`）；
   - 顶层或签名 payload 含废弃字段 `bundle`/`min_engine` → 拒绝；
   - `files` 出现 `pck` 以外的键（`exe`/`launcher`）→ 拒绝；顶层额外出现
     `bundle`/`min_engine` 同样拒绝；
   - 顶层或 payload `revoked`、签名损坏、顶层 build 篡改均拒绝。
4. **`/launcher/latest`**：
   - 404（中央没有启动器记录）→ 跳过启动器更新（`Launcher=null`、版本/序号为空），
     exe/PCK 继续正常处理，仍请求 `/engine/latest`；
   - 409（已撤销）、500、网络失败、清单类型错误、顶层 version 篡改、签名损坏、
     顶层/payload revoked、`files` 多余键均直接失败；不请求旧 `/latest`。
5. **`/engine/latest`**：
   - 404、409、500、网络失败、清单类型错误、engine 与 PCK.engine 不匹配、顶层 id 篡改、
     顶层/payload revoked、`files` 多余键、签名损坏均直接失败；不再回退 PCK 清单
     `files.exe`，不请求旧 `/latest`。
6. **撤销与验签（policy）**：policy 缺撤销列表字段视为空列表；顶层撤销列表篡改、
   签名损坏、404、缺少 `security_min` 均拒绝；PCK 顶层 files/patches/protocol 篡改拒绝。
7. **patches 校验**：`from_build` 重复、等于目标 build、`from_sha256` 非法、patch 缺
   下载地址均拒绝整份清单；未知 algorithm 允许解析但选择时忽略。
8. **分组件防降级/撤销（`UpdateLogic.EvaluateRelease`，已去掉 `Legacy` 分支）**：
   PCK 规则、launcher_seq / engine_seq 高水位回退、本地 installed.EngineSeq 更高、
   无启动器记录（`LauncherSeq=0`）不参与 launcher 高水位、
   `revoked_launchers`/`revoked_engines`（policy 与 state 并集）、
   security_min 下限与三者取最大、撤销并集顺序。
9. **组件需求判定（`NeedsEngineUpdate`/`NeedsPckUpdate`）**：仅 PCK 更新、仅 engine
   更新（同 build）、exe 哈希相同但 EngineId 不同、旧安装无 EngineId 按哈希判断、
   清单无 EngineId 的防御分支、PCK.engine 变化、大小/缺失/无 install.json、空 plan 等。
10. **真实 Hub 形状（v2 `client-pck`）**：payload 无 `bundle`/`min_engine`、无/空
    `patches`、顶层浮点 `published_at` 与 payload 整数按数值相等、顶层多出
    `schema`/`revoked`/`notes` 等字段仍能通过一致性校验。
11. **状态工具**：高水位只增不减、撤销并集去重/去空/保序、`MaxBuild`。

未在 harness 中执行的部分：`DeltaPatch.Apply` 的真实补丁解码由 task-9 的
Python+C# 用例（含真实 PCK 还原）覆盖；`AcquirePckAsync`/`InstallEngineBuild` 依赖
WinForms 文件系统的端到端流程未在 Linux 运行，改为静态核对 + 纯逻辑覆盖。

task-9（delta）最终验证（Docker `mcr.microsoft.com/dotnet/sdk:9.0`）：
`DeltaPatch.cs` 定稿在 net48 与 net9.0 均 0 warning/0 error；其 C# harness 54/54 通过
（10 条 Apply 输出 SHA-256 一致；34 条错误输入按预期抛 `InvalidDataException`/
`IOException`/`ArgumentException`，不产生半成品、不破坏已有 outPath）；真实 PCK
`20261212→20261224` 补丁 3,668,766 字节（3.43%），Apply 实测 137–154ms，输出
106,929,716 字节且 SHA-256 与目标一致。v2 清理后用该定稿文件重编 net48 与 harness：
0 warning/0 error、PASS=141/FAIL=0，构建产物 SHA-256 为
`6B2FCC0108FBCC82B4D38224D1B9D449392C622D8876A291BCE8ED168EC469B3`。

### 0.2.1 实现摘要（v2 清理后）

- **HubRelease.cs**：只保留三通道拉取与验签；删除 `FetchLegacyAsync`、旧
  `/api/v1/client/latest`、`client-build`/`client-bundle`/`bundle`/`min_engine`、
  `Legacy` 与旧 `build.files` 回退。`/pck/latest` 必须成功且
  `kind=="client-pck"`，顶层一致性字段为 `build/engine/protocol/notes/mandatory/
  build_seq/security_min/published_at/revoked/files/patches`；签名 payload 出现
  `bundle`/`min_engine`（顶层或 payload）或 `files` 出现 `pck` 以外键即拒绝；`/launcher/latest`/
  `/engine/latest` 同样只允许单文件键。`HttpJsonResult` 区分 404/409/坏 JSON/网络/
  其他状态：`/pck/latest` 任何失败直接失败；launcher 仅 404 跳过；engine 404 也失败。
  保留 `TopMatches`/`TopFilesMatch`（递归比较 `patches`/撤销列表）、`PatchMeta`、
  `LauncherVersion/LauncherSeq`、`EngineId/EngineSeq`、`IsSafeId`。
- **UpdateLogic.cs（新增）**：纯逻辑 `EvaluateRelease`（PCK 规则 + 分量撤销/高水位/
  security_min；已去掉 `Legacy` 分支，仅 `LauncherSeq=0` 的“无启动器记录”不参与
  launcher 高水位）、`SelectPatch`、`NeedsEngineUpdate`、`NeedsPckUpdate`、
  `NextHighWater`、`Union`、`MaxBuild`。
- **Models.cs**：`LauncherPlan` 含 `Patches`、`LauncherVersion`、`LauncherSeq`、
  `EngineId`、`EngineSeq`、`NeedsEngineUpdate`、`NeedsPckUpdate`（已删除 `Bundle`/
  `Legacy`）；`EngineInstallInfo` 含 `EngineId`、`EngineSeq`。
- **MainForm.Logic.cs**：
  - `state.json` 写入 `launcher_seq`、`engine_seq`、`revoked_launchers`、
    `revoked_engines`（保留 `build_seq`/`security_min`/`revoked_builds`/`servers`），
    写失败 fail-closed；
  - `ComputeNeedsUpdate` 拆分为三组件；本地大文件哈希按 路径+大小+mtime 缓存；
  - `DownloadUpdateAsync`：launcher 暂存 → 仅 exe / 仅 PCK / 两者；未变化组件复用
    `engine/` 现有文件；`install.json`/`versions/<build>.json` 写入
    `engine_id`/`engine_seq`；`InstallEngineBuild` 确保 `versions/<build>.pck` 存在并
    清理哈希缓存；保留 engine 目录原子切换、游戏运行中拒绝、helper 自更新；
  - `AcquirePckAsync`：目标 PCK 已存在直接复用；当前 `engine/` PCK 已与清单一致也直接复用；
    否则匹配 `tba-delta-v1` 补丁 → 下载补丁 → `DeltaPatch.Apply`（`Task.Run`）→
    输出再校验；无匹配/不支持/失败清理补丁并回退完整 PCK；日志输出“增量补丁应用成功”；
  - `CheckUpdateAsync` 去掉 `Bundle`/`Legacy` 与“兼容模式”文案，其余状态保存/日志/
    组件更新判定与公告/邀请/版本切换逻辑保持。
- **MainForm.cs / MainForm.Paint.cs**：标题栏/版本 0.2.1；右栏提示三通道+增量；
  `_lastPckIncremental` 标记。
- **DeltaPatch.cs**：由 task-9 提供，启动器只调用接口，未修改。
- **README.md / launcher_native/说明.txt / TEST_REPORT.md**：移除旧 hub/旧 `/latest`/
  bundle/旧 build.files 兼容描述，改为 v2 三通道唯一流程、404/409 行为与手动分发说明。

代码 diff 统计（v2 清理，相对已提交的 0.2.1 基线 `2f81d78`；不含 gitignore 测试资产）：

 ```
 README.md                         | 113 ++++++------
 TEST_REPORT.md                    | 189 ++++++++++---------
 launcher_native/HubRelease.cs     | 371 ++++++++++++++------------------------
 launcher_native/MainForm.Logic.cs |  10 +-
 launcher_native/Models.cs         |   2 -
 launcher_native/UpdateLogic.cs    |  41 ++---
 launcher_native/说明.txt           |  19 +-
 7 files changed, 336 insertions(+), 409 deletions(-)
 ```

（task-10 的 0.2.1 三通道/增量实现与 `DeltaPatch.cs` 已提交为 `2f81d78`；本次 v2 清理只改
上述 7 个文件。`test-artifacts/launcher-test-net9/` 被 `.gitignore` 忽略；`DeltaPatch.cs`、
`MainForm.cs`、`MainForm.Paint.cs`、`launcher_native.csproj` 本次未改动。）

### 与 v2 清理契约的静态核对

对照 `preview-hub/refs/split3-cleanup.md` 第 2、6 节：

- `client-pck`：payload 无 `bundle`/`min_engine`/`exe`/`launcher`；`files` 只允许
  `pck`；`patches[]` 字段与 Hub `PatchPayload` 一致（from_build/from_sha256/from_size/
  algorithm/urls/sha256/size）；`published_at` 顶层为浮点、payload 为整数时按数值比较；
  顶层多出的 `schema`/`revoked` 不参与或只做独立校验。
- `/pck/latest`：404（无记录）/409（已撤销）/其它错误/网络/坏 JSON 均直接失败；
  不再请求 `/latest`（该接口在 Hub 已删除，访问应 404）。
- `/launcher/latest`：404（无记录）跳过启动器更新；409（已撤销）/其它错误失败；
  不再读取旧 `build.files.launcher`。
- `/engine/latest?engine=`：404/409/其它错误失败；不再读取旧 `build.files.exe`。
- `UpdateLogic`：无 `Legacy` 分支；所有拉取均按分组件高水位/撤销校验。
- 保留的三通道、PCK 增量、自更新、公告、版本切换、单实例、engine-only/PCK-only 更新
  代码未删除或降级。

### 未完成 / 需 Windows 实测项

1. 真实 Windows 上三通道更新端到端：仅 engine 更新（PCK build 不变）、仅 PCK 更新、
   两者同时更新、三组件同时更新；`state.json` 新字段与 `install.json` 的
   `engine_id`/`engine_seq` 落盘核对。
2. 真实 PCK 增量补丁端到端：`make_pck_patch.py --algorithm tba-delta-v1` 生成的补丁经
   Hub 清单下发 → 启动器 `AcquirePckAsync` 选择/下载/应用/校验 → 日志“增量补丁应用成功”；
   以及 zstd 旧补丁/损坏补丁/无匹配补丁回退完整 PCK 的实际表现。
3. 自更新：0.2.1 需要从完整包手动分发一次（旧 `/latest` 已删除，0.2.0 无法自动升级）；
   0.2.1 → 更高版本经 `/launcher/latest` 自更新；helper 回滚、游戏运行中拒绝、
   `update/` 不可写报错。
4. 版本管理切换后 `engine_id`/`engine_seq` 恢复与再次更新；公告/邀请/单实例/高 DPI
   右栏新提示文本换行与布局。
5. 真实云端大文件下载/断点续传（本轮未联网下载真实 PCK/exe）；线上 Hub 需已按 v2 清理
   契约发布 `client-pck` 与 `/launcher/latest`、`/engine/latest`（无记录时分别按
   失败/跳过/失败处理）。
6. `dist/TBA_Launcher.exe` 与 `dist/SHA256.txt` 未更新为 0.2.1（由 lead/发布侧在
   Windows 分发时替换并重算）。

---

# 附录：0.2.0 历史测试记录（2026-12-20，仅历史留档）

> 说明：以下为 0.2.0 发布时的历史记录；其中旧 `/api/v1/client/latest`、bundle、
> 旧全量清单（build 内嵌 launcher/exe）等旧接口/字段已在 v2 清理中全部移除，
> 0.2.1 不再读取或依赖它们，本附录仅作历史留档。

环境：Windows 11（10.0.26300）× 2560×1440，.NET Framework 4.8，
用 WSL 里的 .NET SDK 9 交叉构建。

## 0.2.0 构建

- `dotnet build launcher_native.csproj -c Release`：**成功，0 warning / 0 error**。
- 版本：**0.2.0**（FileVersion `0.2.0.0`、ProductVersion `0.2.0`、标题栏 0.2.0）。
- 最终产物：`dist/TBA_Launcher.exe`，229,376 字节，
  SHA256 `376B9B24FD0EDF51C0131141B02CEA5CF780AA5767094D14100FD8FD47349AC9`。
- 无第三方依赖，目标 net48。

## 本轮实现摘要

- 只从 hub 的 `/api/v1/client/latest`、`/api/v1/client/policy` 获取更新；
  bundle/client/policy 三个信封均用内置证书做 RSA-SHA256 验签，顶层字段只做一致性校验。
- 三件套（`files.launcher` 可选、`files.exe`、`files.pck`）按 `urls[]` 顺序下载；
  exe+pck 先下载到 `versions/`、校验，再在游戏未运行时以暂存目录原子切换
  `engine/`。engine 名由签名 payload 驱动，不再硬编码 4.7。
- policy 必验签；执行 `security_min`、`revoked_builds`、`build_seq` 回退拒绝；
  `state.json` 高水位只增不减，撤销列表取并集，写入失败 fail-closed。
- 移除下载 User-Agent 输入/保存/默认值及请求头逻辑；旧 `download_user_agent`
  字段被忽略。下载层保留 4 线程分段、`.part.N`/meta 续传、If-Range、重试。
- 公告入口/列表/正文、首次基线、未读 ID 持久化（最多 200）、自动弹窗、
  多条提示、游戏运行中延迟、失败静默。
- 自更新 helper：staged 校验、父 PID 等待、备份+`File.Replace`、新 exe 启动、
  失败回滚、互斥量、延迟清理 helper 副本；只替换 `TBA_Launcher.exe`。

## 真实 TBA-hub HTTPS 检查（2026-12-20）

- 临时客户端 `server_url` 设为不可达的 `http://127.0.0.1:1`，`central_url` 留空。
- 启动器仅发出 hub HTTPS 请求；内置正式 `TBA_release.cer` 验证成功：
  - build `20261212-2045-f2fe4ca`，`build_seq 202612122045`，engine `4.7`；
  - `security_min 20261212-2045-f2fe4ca`，policy seq 相同；
  - 当前真实签名 files **没有 launcher**，因此 `launcher_update=False`，符合旧 build 跳过自更新；
  - 真实 hub 检查成功，server 不可达不阻塞更新检查（`screenshots/mock-hub-check.png` 为同版 UI 的 mock 对应态）。
- **真实文件服务当前故障**：`cloud.komeijiv.cn` 的 pck 链接（包括带旧 UA 与默认/无 UA）
  均返回 HTTP 500；因此本轮未能完成真实云端大文件下载、真实断点续传、真实自更新。
  需要 hub 恢复文件服务并发布 `files.launcher` 后复测。
- 真实 hub 的 `/api/v1/news?limit=100` 当前返回 HTTP 404（openapi 也无 news 路由）；
  启动器静默记录到 launcher.log 的下次重试，不阻塞检查、不影响状态；
  公告行为在下面的 mock hub 验收。需要服务端补充公告接口。
- 真实 hub 请求通过 Windows 系统网络设置（HttpClient 默认代理）成功；未提供
  独立强制代理测试记录。

## Mock hub 验收（本地签名，测试证书，非生产信任根）

测试脚本与资产在未提交的 `test-artifacts/mock/`；每次测试的客户端均在单独临时目录，
使用内置测试证书的副本，不修改 `G:\PC\TBA` 用户真实客户端。

### 更新源、验签和安全策略

1. **server 不可达仍从 hub 检查**：真实 hub 和 mock 场景均通过（server_url 指向不可达端口）。
2. **旧 engine 更新到新 engine**：
   - 旧 `engine/TBA_demo_komeijiv_4.7.{exe,pck}` → 新 build `20261220-0002-new`、seq 2、engine 4.8；
   - 下载 `files.exe`、`files.pck`，分别校验 180,000 / 300,000 字节和 SHA-256；
   - 新 engine 文件为 `TBA_demo_komeijiv_4.8.exe/pck`，`install.json`、`engine.txt`、`version.txt`、
     `versions/20261220-0002-new.{exe,pck,json}` 一致（`screenshots/mock-hub-updated.png`）；
   - 旧 exe 被保存到 `versions/20261220-0001-old.exe`，版本管理切回 4.7 后文件名/pck/元数据同步恢复
     （`screenshots/mock-versions.png`）。
3. **已是最新**：再次检查 `game_update=False / launcher_update=False`，不重复下载。
4. **旧 build 没有 files.launcher**：`launcher=False`、`launcher_update=False`，仅更新游戏；
   首个带 launcher 的 mock 场景才触发 `launcher_update=True`。
5. **多镜像回退**：exe 的第一个 URL 返回 404，按顺序尝试第二个 URL 成功并完成安装。
6. **SHA/size 篡改**：
   - 传输的 exe 首字节被改：提示“下载文件 SHA-256 校验失败”，engine 目录为空，未切换；
   - pck 少 10 字节：提示“下载文件大小不匹配…已删除临时文件”，engine 目录为空，
     exe 已存于 versions/ 但未安装（不会留下半套 engine）。
7. **安全策略拒绝（均不提高高水位/不改 state）**：
   - `policy_revoked` 含目标 build：拒绝“这个版本已被更新中心停用”；
   - `security_min` 高于目标 build：拒绝；
   - state 高水位高于 hub `build_seq`：拒绝降级；
   - `policy_seq` 低于本地高水位：拒绝降级；
   - 篡改 client envelope 的 sig：签名校验失败；
   - 篡改顶层 `client.build`：顶层字段与签名内容不一致，拒绝。
8. **分段续传**：
   - 10 MiB × 2 限速 mock，4 线程分段，下载 exe 约 3 MiB 时强制结束进程；
   - 保留 `versions/20261220-0020-big.exe.part.0..3` 与 `.part.meta`；
   - 重启后再次点击下载：4 段续传 → 合并校验 → 下载 pck → 安装
     `TBA_demo_komeijiv_4.9.exe/pck`（并验证 10 MiB 文件及 install.json 哈希）。

### 公告

1. **首次基线**：列表有置顶旧公告、历史公告二、最新公告（按 published_at 最新为“最新公告”，
   但 API 顺序置顶旧公告在前）。弹窗只显示“最新公告”，不显示置顶旧公告/历史公告；
   关闭后 `news_state.json` 的 `initialized=true`，三个 ID 全部在 `read_ids`
   （`screenshots/mock-news-baseline.png`）。
2. **新公告**：加入 A/B 两条未读后刷新，弹窗显示 B（published_at 最新）及
   “还有 1 条新公告”，按钮“查看全部 / 知道了”（`screenshots/mock-news-new.png`）。
   点“知道了”后两条新 ID 写入已读；再次检查不重复弹。
3. **置顶旧公告不重复**：后续列表始终包含已读的 pinned 旧公告，未再次弹窗。
4. **手动公告入口/正文**：底部“公告”打开独立纯文本窗口，选择条目按需请求
   `/api/v1/news/{slug}`；列表显示标题/时间/置顶，正文显示纯文本（`screenshots/mock-news-list.png`）。
5. **游戏运行中不弹**：用名为 `TBA_demo` 的占位进程模拟游戏运行；刷新后只增加未读计数，
   不弹窗、不标记（`screenshots/mock-news-game-running.png`）；结束占位进程后由 timer
   自动弹出，仍未标记（`screenshots/mock-news-after-game.png`）。
6. **请求失败**：真实 hub `/api/v1/news` 404 时启动器记录 debug 日志，没有创建/改写
   news_state，不影响更新检查；mock 断连场景同样静默。

### 自更新

1. **成功**：签名 build 带 `files.launcher`（目标为有效 exe，SHA 与当前不同）；
   - 当前启动器下载 staged 到 `update/TBA_Launcher.<sha>.exe`，校验 size/SHA；
   - 复制当前 exe 为 helper，启动 `--apply-self-update`，父进程退出；
   - helper 等到父 PID 退出后 `File.Replace`，新 exe 进程启动；
   - `launcher-update.log` 记录 `self-update ok`，目标 SHA 变为清单 SHA；
   - 重启后自动检查为 `launcher_update=False`，无升级循环；
   - 6 秒后 `update/` 临时目录和 helper 副本被清理；备份被 helper 删除。
2. **失败回滚**：staged 是签名清单指向的、哈希匹配但不可执行的随机字节 exe；
   helper 启动失败后记录“new launcher start failed… rollback done”，
   旧 exe 的 SHA 恢复，旧进程重新启动，`update/` 被清理；后续检查仍看到
   launcher 有更新但不自动重复执行。
3. **目录不可写报错**：用同名文件占据 `update` 路径模拟不可创建；
   下载前检测给出明确错误“启动器目录不可写，无法安装启动器更新…”，不退出、不替换。
4. **0.1.3 不能自更新**：0.1.3 无 `--apply-self-update` 支持；本版本 0.2.0 是首个支持
   自更新的版本，需要完整包手工分发一次。
5. **游戏运行中**：自更新前检查 `IsGameRunning()`，并拒绝；engine 更新同样拒绝。

## 代码残留与安全边界

- `launcher_native/*.cs` 中不再出现 `pan.baidu.com`、下载 UA 输入/保存或 4.7 硬编码；
  仅对下载器保留“不设置专用 UA”的注释。
- `TBA_release.cer` 不联网更新；没有下载 `/client/release.cer` 或类似接口。
- 不修改 TBA-server、TBA-hub、tba-release-signer、发布脚本或用户真实客户端目录。
- 旧 0.1.3 的历史测试截图仍保留在 `screenshots/`，不作为当前行为依据。
- 0.2.0 改动目前未提交（用户本轮未要求 commit/push）；dist 已更新到上述 SHA。
