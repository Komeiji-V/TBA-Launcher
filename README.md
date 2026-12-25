# TBA 启动器

TBA（东方武斗祭 Plus 重制）专用 Windows 启动器，`.NET Framework 4.8` / WinForms / C#。
当前版本 **0.2.5**：发布版 exe **内嵌 production `TBA_release.cer` 公钥证书**，
无需在 exe 旁边另放证书文件即可验证三通道更新（启动器 / 游戏程序 exe / 游戏数据 PCK）
与 PCK 增量补丁；公告支持 Markdown 阅读，自动公告弹窗直接显示完整正文并支持滚动。

> 0.2.2 只增加内置证书与版本更新，三通道接口、补丁逻辑和 0.2.1 相同。发布 exe 的
> 内嵌证书 SHA-256 为
> `b7aab040b5a0ead37101f4c79050ef0dc03a658764a1b063f1d57c0badd07192`（1002 字节 DER）。
> 外部同名证书文件不再参与验签（仅当开发构建完全没有内嵌资源时才回退）。

> 0.2.1 按三通道 v2 契约实现，**不再兼容旧 `/api/v1/client/latest`、旧 `client-build`/
> `client-bundle`、旧全量清单（build 内嵌 launcher/exe）与旧 bundle**。旧接口已从 TBA-hub
> 删除；启动器只走三通道新接口。

## 核心变化（0.2.1）

### 三通道更新

启动器只向 `{central}/api/v1/client/*` 取更新，全部要求 exe 内嵌的 production
`TBA_release.cer` 的 RSA-SHA256 签名；顶层未签名字段只做一致性校验，绝不作为下载依据。

1. `GET /api/v1/client/pck/latest`：必须成功；验签后要求 `kind == "client-pck"`，
   `build`、`engine` 非空且 `files.pck` 有效；解析 `patches[]`。
   - 404（中央没有 PCK 记录）、409（最新 PCK 已撤销）、500/其他状态、网络失败、坏 JSON、
     签名/顶层不一致等**全部直接失败**，不再回退旧接口或旧清单。
   - 顶层一致性字段：`build, engine, protocol, notes, mandatory, build_seq, security_min,
     published_at, revoked, files, patches`；`client-pck` 顶层或签名 payload 不得含
     `bundle` / `min_engine`（出现即拒绝）；`files` 只允许 `pck`（出现 `exe`/`launcher`
     即拒绝）。
2. `GET /api/v1/client/policy`：验签 `security-policy`，解析 `security_min`/`build_seq`/
   `revoked_builds`/`revoked_launchers`/`revoked_engines`；列表字段缺省视为空。
   取不到/验签失败直接停止更新。
3. `GET /api/v1/client/launcher/latest`：验签 `client-launcher`，取 `version`、`build_seq`、
   `files.launcher`、`revoked`。
   - **404 = 中央没有启动器记录 → 跳过启动器更新**（不报错，继续处理 exe/PCK）；
   - 409（最新启动器已撤销）或其他错误/验签失败 → 直接失败；
   - 不再读取旧清单里的 `files.launcher`。
4. `GET /api/v1/client/engine/latest?engine=<PCK.engine>`：验签 `client-engine`，取 `id`、
   `engine`、`build_seq`、`files.exe`、`revoked`；返回的 `engine` 必须与 PCK.engine 一致。
   - 404、409、其他错误/验签失败均**直接失败**（必须取得 exe 清单）；不再读取旧清单里的
     `files.exe`。
5. 顶层一致性校验沿用 `TopMatches`/`TopFilesMatch`（递归比较 `patches` 与撤销列表）；
   PCK 顶层字段/文件清单/`patches`、launcher/engine 顶层字段与文件清单任一不一致即拒绝。
6. 拒绝：PCK 在 `revoked_builds` 或顶层 `revoked`；启动器版本在 `revoked_launchers`
   或顶层 `revoked`；engine id 在 `revoked_engines` 或顶层 `revoked`；任何清单缺少
   必需文件/下载地址或 `files` 含多余键。

`HubRelease` 字段：`Build`、`Engine`、`SecurityMin`、`Notes`、`BuildSeq`、`PublishedAt`、
`Revoked`、`Pck`、`Exe`、`Launcher`、`Patches`、`LauncherVersion`、`LauncherSeq`、
`EngineId`、`EngineSeq`（已删除 `Bundle`、`Legacy`）。

### 状态与分组件防降级

`state.json` 保留 `build_seq`、`security_min`、`revoked_builds`、`servers`，并包含：

- `launcher_seq`：启动器高水位（只增不减 = max(旧, 本次抓取)）；
- `engine_seq`：游戏 exe 高水位（只增不减）；
- `revoked_launchers`、`revoked_engines`：与 policy 的并集（只增不减）。

规则：

- PCK 的 `build_seq`、`security_min`、`revoked_builds` 安全策略规则；
- 新拉取的启动器/engine 若 `build_seq` 低于对应高水位 → 拒绝降级；等于/更高通过；
- 中央没有启动器记录（404，`LauncherSeq=0`）时不参与 launcher 高水位比较；
  `installed.EngineSeq` 高于清单时拒绝降级；
- 高水位与撤销列表写入失败时 fail-closed（停止更新）。

### 组件级更新判定与安装

`LauncherPlan` 分别计算：

- `NeedsLauncherUpdate`：本地 `TBA_Launcher.exe` SHA-256 与清单 launcher 不同；
- `NeedsEngineUpdate`：本地 engine exe 缺失/大小/哈希与清单不符，或 `installed.Engine`
  与 PCK.engine 不同，或双方都有 `EngineId` 但不同（旧安装没有 `EngineId` 时按 exe 哈希判断）；
- `NeedsPckUpdate`：本地当前 PCK 缺失/大小/哈希与清单不符，或 `installed.Build` 与清单不同；
- `NeedsGameUpdate = NeedsEngineUpdate || NeedsPckUpdate`（兼容旧字段与旧文案）。

安装顺序：

1. 启动器暂存下载到 `update/` 并校验，暂不替换；统一在最后启动自更新 helper。
2. 需要时下载游戏程序 exe 到 `versions/<build>.exe` 并校验 size/sha256。
3. 需要时获取游戏数据 PCK（优先增量，见下）到 `versions/<build>.pck` 并校验。
4. 任一游戏组件变化时，在游戏未运行时用暂存 `engine/` 目录整目录原子切换；
   - 仅 PCK 更新：复用现有 exe，只换 PCK / build；
   - 仅 engine 更新（PCK build 不变）：复用现有 PCK，只换 exe 并更新 `engine_id`/`engine_seq`；
   - 同时确保 `versions/<build>.pck` 与 `versions/<build>.exe` 存在，供版本管理切换。
5. 写 `engine/install.json`：保留 `build`、`build_seq`、`engine`、`exe_sha256`、`pck_sha256`、
   `exe_size`、`pck_size`，新增 `engine_id`、`engine_seq`；`versions/<build>.json` 同步记录。
6. 最后启动自更新 helper（`SelfUpdate` 逻辑不变）。

游戏正在运行时会拒绝更新/切换（`IsGameRunning` 检查）。

### PCK 增量补丁（`tba-delta-v1`）

- 当前有效 PCK 取 `engine/` 下的实际 PCK（`TBA_demo_komeijiv_<engine>.pck`）；计算其
  size 与 SHA-256，在签名 PCK 清单的 `patches[]` 中查找 `from_size`、`from_sha256`
  同时匹配且算法受支持（`tba-delta-v1`）的补丁。
- 找到后下载补丁（校验 size/sha256），调用 `DeltaPatch.Apply(old, patch, out, 目标size, 目标sha256)`；
  `DeltaPatch` 在替换前完成 magic/gzip/指令/输出大小/SHA-256 校验并原子落位。
- 成功日志包含“增量补丁应用成功”；debug 日志记录补丁大小与完整包大小
  （`delta patch applied: patch_bytes=... full_bytes=...`）。
- 以下情况自动回退下载完整 PCK（保持更新成功）：
  - 没有匹配当前 PCK 的补丁；
  - 算法不受支持（如旧 `zstd-patch-v1`，启动器不尝试应用）；
  - 补丁下载失败、应用抛异常或输出校验失败。
- 目标 `versions/<build>.pck` 已存在且校验通过时直接使用；`engine/` 当前 PCK 已与清单
  一致（例如仅 build 元数据/engine 变化）时也直接复用，不重复下载/应用补丁。
- 补丁与临时文件（`versions/<build>.patch*`、`.part*`）在成功或回退后清理；
  `DeltaPatch.cs` 只由补丁工具侧维护，启动器只调用其公开接口。

### 保留功能

- 只信 TBA-hub；`server_url` 只用于邀请/旧状态，不参与版本判断。
- 所有下载元数据来自签名 payload；多镜像 URL 顺序重试；4 线程分段/断点续传/有限重试。
- 公告入口/列表/正文/已读状态（`news_state.json`）与 5 分钟刷新不变。
- 启动器自更新 helper（父进程退出、备份 + `File.Replace`、失败回滚）不变。
- 本地版本列表与切换、删除旧版本、启动游戏前校验 exe SHA-256、单实例、`tba://` 邀请、
  不内置下载 User-Agent 等均保留。
- 更新状态/日志区分“启动器 / 游戏程序 exe / 游戏数据 PCK（增量）”；右栏提示与版本显示
  同步更新。

### 版本与分发

- **0.2.1 是三通道 v2 的第一版，尚未发布过，需要手动分发一次完整包。**
  旧 `/latest`、旧 `client-build`/`client-bundle` 与旧全量清单已从 Hub 删除，0.2.0 及更早
  启动器无法从新 Hub 更新；请把 `TBA_Launcher.exe` 替换为 0.2.1。
- 0.2.1 之后可通过 `/launcher/latest` 自更新（Hub 发布新的 `client-launcher` 清单）。
- 0.2.2 是首个内嵌 production 公钥证书的版本：此前 0.2.1 使用外部证书文件，
  与 0.2.2 信任同一把 production 公钥；发布 0.2.2 的 `client-launcher` 清单后，
  0.2.1 可以验签并自更新到 0.2.2。0.2.2 之后继续通过 `/launcher/latest` 自更新。
- 0.2.3 在 0.2.2 基础上增加公告 Markdown 渲染和完整正文弹窗，不改变三通道更新规则。
- 0.2.4 将公告列表/弹窗重做为与主界面一致的无边框深色圆角界面，放大标题与 Markdown
  正文字号，并保留长正文垂直滚动；不改变更新/公告数据逻辑。
- 0.2.5 将公告窗口恢复为 Windows 原生标题栏（深色标题栏、应用图标、标题与系统窗口按钮，
  与启动器顶部一致），保留 0.2.4 的深色内容布局与放大字号，并修复自绘按钮圆角底色。
- 跨引擎（4.7→4.8）仍必须重新导出 PCK；PCK 的 `files` 只含 `pck`，exe/launcher 分别由
  engine/launcher 通道发布。

## 使用

1. 目录结构：

   ```
   TBA_Launcher.exe
   launcher.json           可选设置
   engine/
     TBA_demo_komeijiv_<engine>.exe
     TBA_demo_komeijiv_<engine>.pck
     version.txt           engine/ 当前 build
     install.json          当前安装的 build/engine/engine_id/engine_seq/exe/pck 元数据
     engine.txt
   versions/
     <build>.pck
     <build>.exe           该 build 的游戏程序（local 切换用）
     <build>.json          exe/pck hash、engine、build_seq、engine_id、engine_seq
   update/                 启动器自更新暂存/helper（成功后清理）
   ```

   发布版 `TBA_Launcher.exe` 已内置 production `TBA_release.cer`，不需要额外的
   `TBA_release.cer` 文件，也不会联网更新证书。仍存在的同目录外部证书文件会被忽略，
   不能覆盖内嵌证书；只有没有内嵌资源的开发构建才回退读取外部证书。

   engine 文件名不再硬编码 `4.7`；从签名 PCK/engine 清单的 `engine` 动态生成 exe/pck
   文件名，并由 `engine/install.json` 记录当前 engine/engine_id。旧 0.2.0 安装首次升级
   到 0.2.1 时会保留原有 engine 目录与元数据，并按哈希补齐。

2. 启动后启动器自动检查 hub 并刷新公告。“下载更新”会按清单分别更新启动器、游戏程序
   exe、游戏数据 PCK；PCK 优先尝试增量补丁，失败回退整包。
3. 游戏正在运行时拒绝切换 engine 和自更新；关闭游戏后重新点更新即可。
4. 底部“版本管理”保留本地版本切换；切换会同时恢复该 build 的 exe/pck、engine 与
   engine_id/engine_seq。
5. “开始游戏”会校验当前安装 exe 的 SHA-256；不匹配时提示并拒绝启动。

## launcher.json（可选）

```json
{
  "server_url": "https://tba-server.komeijiv.cn",
  "central_url": "",
  "strict": true,
  "download_retries": 3
}
```

- `central_url`：缺省或留空为 `https://tba-hub.komeijiv.cn`。
- `server_url`：只用于邀请/旧状态；不参与更新检查，主界面也不再显示服务器地址输入框。
  跨服邀请会从 TBA-hub 解析 public_url 并写入配置；只有房间号、没有 server 参数的邀请
  使用这里的值（缺省为原默认服务器）。
- `strict`：保留的严格模式开关；所有更新都要求 hub 官方证书签名。
- `download_retries`：每个镜像的重试次数，缺省 3（0–10）。
- 旧 `download_user_agent`：忽略；源码不再包含其内置默认值或输入逻辑。

## 公告与已读状态

- 已读保存在启动器目录的独立 `news_state.json`，最多保留最近 200 个公告 ID；
  不会改动 `state.json`/`launcher.json` 的其他字段。
- **公告正文支持轻量 Markdown**：标题、粗体、斜体、删除线、行内代码、代码块、列表、
  引用、链接文字（以“文字 (URL)”文本展示）等；不解析/执行 HTML、不加载远程图片、
  不打开链接。普通纯文本公告照常显示。公告列表详情和自动弹窗均使用同一渲染器。
- 首次没有基线：只弹当前 `published_at` 最新的一条；关闭/知道了/查看全部后，
  把当前完整列表全部记为已读，避免历史公告批量打扰。若此时游戏正在运行则不弹，
  也不标记，等退出游戏或下次启动。
- 后续按 ID 是否在已读列表判断新公告；按 `published_at` 选最新。置顶旧公告
  不会重复弹。多条未读只弹一次，弹窗显示最新一条的标题、发布时间和**完整正文**
  （Markdown 格式化），并提示“还有 N 条新公告”；正文超出窗口时带垂直滚动条。
- 弹窗“知道了/关闭/ESC”或“查看全部”后才写已读；公告请求失败静默、不标记。
- 游戏运行中只记作未读（底部显示数量），关闭游戏后自动提示；下次启动也会提示。
- 公告请求不阻塞更新检查、启动游戏或退出。

## 启动器自更新

1. 验签后的 `client-launcher` 清单与当前 `TBA_Launcher.exe` SHA-256 不同时才更新；
   `/launcher/latest` 404（中央没有启动器记录）时跳过启动器更新。
2. 用现有 `FileDownloader` 下载到 `update/`（同一目录内临时文件），验证 size 和
   SHA-256；校验失败不执行。
3. 复制当前启动器为 `update/TBA_Launcher.helper.<pid>.exe`，以
   `--apply-self-update <target> <staged> <sha256> <parentPid>` 启动 helper；
   主进程退出释放 exe 锁。
4. helper 等待父 PID 退出、再次校验 staged，`File.Replace` 原子替换并备份旧 exe，
   启动新 exe；新 exe 启动异常/非零退出则复制备份恢复并重启旧版。
5. 只替换 `TBA_Launcher.exe`；不修改 `launcher.json`、`state.json`、`versions/`、
   `engine/`、`TBA_release.cer`。
6. helper 用互斥量防重复；父进程 flag + 单实例 mutex 防止重复触发。成功后清理备份、
   临时文件和 helper；重启后的当前 hash 已等于签名清单目标时不会再次更新。
7. 游戏运行中拒绝自更新；`update` 路径不可写时明确报错。

## PCK 增量补丁生成（发布侧）

- 生成器：`dist/release_tools/make_pck_patch.py --algorithm tba-delta-v1`
  （默认；旧 `zstd-patch-v1` 路径保留）。输出补丁文件与 meta JSON，供发布清单的
  `patches[]` 引用（`from_build/from_sha256/from_size/algorithm/urls/sha256/size`）。
- 格式：前 4 字节 `TBA1` + gzip 指令流（COPY/LITERAL/END）；启动器侧解码在
  `launcher_native/DeltaPatch.cs`，接口为
  `DeltaPatch.CanApply(string)` 与
  `DeltaPatch.Apply(oldPath, patchPath, outPath, expectedSize, expectedSha256)`。
- 启动器只应用 `tba-delta-v1`；`zstd-patch-v1` 一律回退完整 PCK。

## 构建

```powershell
launcher_native\build.ps1
```

或（已有 .NET SDK）：

```powershell
dotnet build launcher_native/launcher_native.csproj -c Release
```

WSL 下可用 `launcher_native/build.sh`（宿主 dotnet 失败时自动用
`mcr.microsoft.com/dotnet/sdk:9.0` 兜底）。

目标 `net48`，不引入第三方依赖。当前版本 **0.2.5**
（`Version`/`FileVersion`/`InformationalVersion` 与标题栏同步）。

## 测试

- `test-artifacts/launcher-test-net9/`（net9.0 纯逻辑/mock hub harness，不运行 WinForms，
  链接生产 `Json.cs`/`Models.cs`/`HubRelease.cs`/`UpdateLogic.cs`/`DeltaPatch.cs`）：
  覆盖三通道拉取、`client-pck` 新形状与 `files`/废弃字段校验、`/pck/latest` 404/409/
  500/网络/坏 JSON 直接失败、`/launcher/latest` 404 跳过与 409/错误失败、
  `/engine/latest` 404/409/错误失败（均不再请求旧 `/latest`）、撤销与签名/顶层一致性、
  patches 校验与补丁选择、分组件防降级/高水位、`NeedsEngineUpdate`/`NeedsPckUpdate` 等。
  运行方式与结果见 `TEST_REPORT.md`。
- 历史 0.2.0 Windows 实测记录保留在 `TEST_REPORT.md` 附录，仅作历史留档。
- 0.2.2 的构建、内嵌证书资源校验、无外部证书运行、外部 mock 证书不覆盖内置证书、
  mock-cert 测试构建三通道回归记录见 `TEST_REPORT.md` 顶部。
- 0.2.3 的公告 Markdown、长正文自动滚动弹窗、已读状态测试记录见 `TEST_REPORT.md` 顶部。
- 0.2.4 的公告界面美化与字号放大记录见 `TEST_REPORT.md` 顶部。
- 0.2.5 的原生标题栏与按钮圆角修复记录见 `TEST_REPORT.md` 顶部。

## 已知服务端状态与待 Windows 实测项

- 需要 TBA-hub 提供 v2 三通道接口（`/pck/latest`、`/launcher/latest`、
  `/engine/latest`、`/policy`）与 `client-pck` 清单；旧 `/latest` 已删除。
- 0.2.1 尚未在 Windows 上做真实大文件增量更新/自更新端到端复测；0.2.2 本轮在 Windows
  完成 net48 构建（0 warning / 0 error）与真实 hub 检查/无证书运行/外部 mock 证书拒绝，
  并在隔离测试构建中完成三通道 mock 回归；真实大文件与自更新仍需线上发布后复测。
  0.2.1 的历史记录：在 WSL 完成
  net48 编译（0 warning / 0 error）与 mock hub/纯逻辑 harness（140 项全过），
  真实云端下载、engine 目录切换、helper 替换界面流程仍需 Windows 实测。
- 当前真实 hub 是否已发布独立 launcher/engine 数据需以线上为准；若尚未发布启动器，
  `/launcher/latest` 返回 404 时启动器会跳过自身更新并继续更新 exe/PCK。
