# TBA 启动器（Godot 版）

用 Godot 4.7 导出的 Windows 启动器，用来替代会被 360 误报的 50KB .NET 启动器。

## 已实现

- 读取/保存 `launcher.json`（服务器、中央、严格模式）；
- 读取/保存 `state.json`（`security_min`、`revoked_builds`、各服务器的 `build_seq`）；
- 检查服务器 `/` 和 `/api/v1/client/latest`；
- follow 服务器：从中央拉取签名 build/policy，用内嵌 `TBA_release.pem` 做 RSA-SHA256 验签；
- `security_min`、`build_seq` 防降级，`revoked_builds` 拒绝已撤销版本；
- 只下载 pck（数据），多 URL 回退、`.part`、SHA-256 + 大小校验；
- 游戏 exe 必须随完整客户端提供，启动器不下载 exe；
- `engine/` 放当前游戏 exe 和固定 pck，`versions/` 放版本；检查更新/切换版本时复制 pck 到 `engine/`；
- 邀请链接：`tba://` 注册、单实例、`invite.pending` 转发、中央解析服务器、校验 follow/房间后带 `--invite-room/--server` 启动；
- 游戏已在运行时直接开始游戏会阻止；邀请链接会弹自绘确认框，确认后关闭当前游戏并带邀请参数重启；
- 中文 UI（使用 Windows 系统字体，不额外打包字体）。

## 构建

```bash
cd tba-demo/launcher_godot
./build.sh
```

产物：

```text
launcher_godot/build/TBA_Launcher_godot.exe
```

单文件 exe（pck 内嵌），约 109MB。

## 测试

1. 把 `build/` 整个拷到 Windows；
2. 游戏 exe/pck 放在 `engine/`，旧根目录文件启动时会自动迁移并清理；
3. 双击启动器，检查更新，开始游戏；
4. 用 360 扫描 `TBA_Launcher_godot.exe`。

无窗口自检：

```bash
godot --headless --path . -- --selftest
godot --headless --path . -- --autocheck
```

`--selftest` 验证 release 公钥加载 / policy 验签；`--autocheck` 对默认服务器跑完整检查更新流程。

## 注意

- 启动器未做 Authenticode 签名；如果 360 仍报，需要签名或加白。
- `TBA_release.pem` 是从 `engine/secure/release.cer` 导出的公钥，登录 hub 的 release 私钥仍只在离线签名机。
- 邀请链接的 `tba://` 写的是当前用户注册表（HKCU），不需要管理员权限。
- 启动器只更新 pck；游戏 exe 需要放在 `engine/`，随完整包分发。
