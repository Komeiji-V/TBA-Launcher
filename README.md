# TBA 启动器

TBA（东方武斗祭 Plus 重制）专用 Windows 启动器。

## 功能

- 检查更新，只下载 pck，SHA-256 校验
- 管理 `engine/` 当前版本和 `versions/` 本地版本
- 启动游戏、切换版本、打开游戏目录
- 服务器地址、严格模式、`tba://` 邀请链接
- 深色自绘界面，自绘滚动条和日志

## 使用

1. 把 `TBA_Launcher.exe`、`TBA_release.cer`、`launcher.json` 放到客户端目录，与 `engine/` 同级。
2. 启动后填服务器地址，点“检查更新”。
3. 点“开始游戏”；邀请链接需先在“高级设置”注册 `tba://`。

`engine/` 放游戏 exe、pck 和 `version.txt`；`versions/` 放本地版本。

## 构建

```powershell
dotnet build launcher_native/launcher_native.csproj -c Release
```

或运行 `launcher_native\build.ps1`。

## 目录

- `launcher_native/`：.NET 源码
- `dist/`：发布文件
- `screenshots/`：界面截图

启动器未做代码签名，部分杀软可能误报。
