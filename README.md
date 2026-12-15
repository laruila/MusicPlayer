# MusicPlayer · 本地音乐库

一个面向 Windows 的轻量本地音乐播放器：原生 `.exe` 外壳 + WebView2 界面，启动快、体积小，自动扫描并整理本机音乐。

- 双击 `dist/MusicPlayer.exe` 即可播放，无需安装、无需联网。
- 首次启动自动扫描程序旁边的 `音乐库/`，以及系统「音乐」文件夹。
- 播放器完全在本地运行，HTTP 服务只监听 `127.0.0.1`。

## 功能

| 模块 | 说明 |
| --- | --- |
| 自动扫描 | 启动时递归扫描音乐目录，自动识别新增/删除的歌曲，支持手动「刷新音乐库」 |
| 分类归位 | 按歌手、专辑、文件夹归类，支持任意歌手与专辑，不依赖特定曲库 |
| 搜索 | 按歌名、歌手、专辑实时搜索，支持排序 |
| 播放 | 列表循环 / 单曲循环 / 随机 / 顺序；上一首、下一首、拖动进度、音量记忆 |
| 格式 | MP3、M4A/AAC、FLAC、WAV、OGG/OPUS、APE、WMA |
| 封面与歌词 | 自动读取内嵌封面和同名 `.lrc`，歌词同步滚动、点击跳转 |
| 收藏 | 收藏列表保存在本地，重启不丢失 |
| 迷你模式 | 缩成 `360 × 500` 的小窗，适合放在桌面角落 |
| 悬浮球 | 缩成 `104 × 104` 圆形悬浮球，双击展开为迷你模式，右键可恢复主界面 |
| 托盘 | 关闭窗口时最小化到系统托盘，音乐继续播放；托盘菜单可恢复/退出 |
| 单实例 | 重复启动会唤醒已在运行的窗口，不会开出多个播放器 |

快捷键：`空格` 播放/暂停，`←` / `→` 快退/快进 5 秒。

## 目录结构

```text
.
├─ Config.cs                    # 配置、路径、日志
├─ Metadata.cs                  # MP3/M4A/FLAC/WAV/OGG 元数据与封面
├─ Library.cs                   # 扫描、索引、歌词、封面缓存
├─ HttpServer.cs                # 本地 HTTP 服务与 Range 音频流
├─ Program.cs                   # 窗口、托盘、迷你/悬浮球、整理器
├─ app.manifest                 # 高 DPI 清单
├─ app.ico                      # 图标
├─ build.bat                    # 一键构建
├─ setup-deps.ps1               # 自动下载 WebView2 SDK
├─ ui/                          # 界面（HTML/CSS/JS）
└─ tests/selftest.html          # 25 项自动化界面自测
```

## 构建

要求：Windows 10/11、.NET Framework 4.8（系统自带）、WebView2 Runtime（Win11 一般已自带）。

1. 安装 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)（若未安装）。
2. 在源码目录双击 `build.bat`，或执行：
   ```bat
   build.bat
   ```
3. 生成 `dist\MusicPlayer.exe`，以及运行所需的图标、依赖库和 `ui/`。

`build.bat` 使用系统自带的 `csc.exe` 编译，不需要 Visual Studio 或 .NET SDK。首次构建时如果缺少 WebView2 DLL，会自动执行 `setup-deps.ps1` 从 NuGet 下载（版本 1.0.4402.50）。

## 添加音乐

1. 在 `dist/`（或 exe 所在目录）旁边创建 `音乐库/`，按 `<歌手>/<专辑>/` 放入歌曲。
2. 也可使用系统「音乐」文件夹，或在播放器「文件夹」视图点击「添加音乐文件夹」。
3. 点击左下角「刷新音乐库」即可。

归类优先级：`<音乐库>/<歌手>/<专辑>` 目录结构 → 内嵌标签（ID3 / MP4 / FLAC）→ 文件名与所在文件夹推断。

歌词为同名 `.lrc`，封面支持内嵌图片或 `cover.jpg` / `folder.jpg`。

## 自测

`tests/selftest.html` 覆盖 25 项交互：歌曲列表、播放、搜索、歌词、专辑/歌手/文件夹视图、迷你/悬浮球、收藏、封面、Range 音频流等。

测试时将 `tests/selftest.html` 复制到 `dist/ui/`，启动程序后访问 `http://127.0.0.1:<端口>/selftest.html`。端口写在 `dist/data/port.txt`。

## 说明

- 本项目不附带任何音乐文件；请仅播放你拥有合法授权的音频。
- 首次运行会在 exe 同目录生成 `data/`（配置、日志、扫描缓存、WebView2 用户数据），可安全删除以恢复默认设置。
