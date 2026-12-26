# TBA 启动器

TBA（东方武斗祭 Plus 重制）专用 Windows 启动器，.NET Framework 4.8 / WinForms / C#。

## 功能

- 从 TBA-hub 检查更新，分别处理启动器、游戏程序 exe 和游戏数据 PCK
- 更新清单用内嵌的 production `TBA_release.cer` 验签，不需要额外放证书文件
- PCK 支持 `tba-delta-v1` 增量补丁，补丁失败时回退完整下载
- 下载使用 4 线程分段、断点续传和 SHA-256 校验
- 开始游戏前校验 exe 和 PCK，启动失败会显示退出码和日志
- 公告支持 Markdown，自动弹窗显示完整正文并支持滚动
- 启动器可自更新；保留本地版本管理、`tba://` 邀请链接和深色界面

## 使用

1. 把 `TBA_Launcher.exe` 和 `launcher.json` 放到客户端目录，与 `engine/` 同级。
2. 双击启动器。启动时会自动检查更新并刷新公告，“下载更新”按清单修补三件套。
3. 点“开始游戏”。请从启动器进入游戏；直接双击引擎 exe 不经过启动前校验。
4. 邀请链接需先在“高级设置”里注册 `tba://`。

`engine/` 放当前游戏 exe、PCK 和版本文件；`versions/` 放本地版本；`update/` 是
启动器自更新的临时目录，成功后自动清理。

### 启动校验与诊断

开始游戏前会核对当前已安装版本的 exe 和 PCK。期望值来自 `engine/install.json`，
PCK 每次都会完整计算 SHA-256。不要用远端最新清单校验已安装的旧版本，有更新没装时
也能照常启动旧版本。

校验失败会弹窗列出期望和实际的 SHA-256、大小，不会启动游戏。遇到这种情况请点
“检查更新 / 下载更新”重新下载，不要只替换 PCK 或手改 `install.json`。

引擎日志写在 `engine/game-start.log`。游戏还没出现窗口就退出，或者很快以非 0 退出码
退出，启动器会提示退出码并附上日志最后几行（完整日志在文件里）。正常关闭窗口
（退出码 0，包括打开后马上自己关掉）只更新状态，不弹警告。运行中按钮显示
“游戏运行中”，退出后恢复。

## launcher.json（可选）

```json
{
  "central_url": "",
  "strict": true,
  "download_retries": 3
}
```

- `central_url`：缺省或留空为 `https://tba-hub.komeijiv.cn`。
- `server_url`：只用于邀请，不参与更新检查；主界面不显示服务器地址输入框。
- `strict`：只允许官方认证版本。
- `download_retries`：每个镜像的重试次数，缺省 3（0–10）。

旧版配置里的 `download_user_agent` 会被忽略；启动器不再内置下载专用 User-Agent。

## 公告与自更新

公告会按已读 ID 补弹新内容。首次运行只弹最新一条并记下当前列表；之后多条新公告合并
提示一次，点“知道了”或打开公告列表后才记为已读。游戏运行中不弹窗，退出后再提示。
已读记录保存在 `news_state.json`，最多保留 200 个 ID。

启动器自更新会先把新 exe 下载到 `update/` 并校验 SHA-256，再由 helper 等父进程退出后
替换 `TBA_Launcher.exe`；新版本启动失败会回滚旧版。只替换启动器 exe，不改
`launcher.json`、`state.json`、`versions/`、`engine/`。

## 构建

```powershell
launcher_native\build.ps1
```

或（已有 .NET SDK）：

```powershell
dotnet build launcher_native/launcher_native.csproj -c Release
```

目标 net48，不引入第三方依赖。当前版本 **0.2.7**。

## 目录

- `launcher_native/`：.NET 源码和说明
- `TEST_REPORT.md`：构建与测试记录

启动器未做代码签名，部分杀软可能误报。
