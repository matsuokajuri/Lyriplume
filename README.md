# Apple Music 桌面歌词

Windows 上的 Apple Music 悬浮歌词组件。程序不读取 Apple Music 进程内存，
而是从系统媒体会话取得当前歌曲的歌名、歌手、专辑、时长和播放位置，随后
并行查询 LRCLIB、QQ 音乐、酷狗音乐、网易云音乐和 Musixmatch，并聚合匹配同步歌词。

## 已实现

- Apple Music 开始播放或切歌时自动刷新元数据和歌词
- 并行查询 LRCLIB、QQ 音乐、酷狗音乐、网易云音乐和 Musixmatch，单一来源故障不会中断其他来源
- 依据歌名、歌手、专辑、时长、版本标记和同步歌词可用性综合排名
- 网易云桌面歌词风格的透明置顶悬浮层：当前句整句高亮大字、下一句小字，换句时向上滚动，带描边阴影
- 上一句歌词结束后距离下一句开始超过 5 秒时，以 Apple Music 风格的三个圆点填充间奏；普通长句不会误触发
- 鼠标悬停时显示控制层：上一首、±0.5 秒、播放/暂停、下一首、切换歌词、锁定和隐藏
- 托盘菜单：显示/隐藏、切换歌词、恢复自动匹配、鼠标穿透、退出
- 候选歌词窗口，可手动切换版本
- SQLite 分别记住每首歌的自动匹配结果和用户指定结果；下次播放优先恢复用户指定，否则直接套用自动结果
- 默认补偿 Apple Music 媒体时间约 1 秒的显示延迟，并支持每次 0.5 秒提前/延后
- 每首歌的手动时间偏移单独写入 SQLite，下次播放自动恢复
- 本地缓存自动匹配时的完整候选顺序，避免同一首歌重复查询，同时保留备选歌词切换能力

## 运行

先在 Apple Music 中播放音乐，然后运行：

```powershell
dotnet run --project .\src\AppleMusicDesktopLyrics.App -c Release
```

或运行发布目录里的 `AppleMusicDesktopLyrics.App.exe`。

悬浮层可以直接拖动。需要点穿歌词层时，在系统托盘图标的右键菜单中启用
“鼠标穿透”；双击托盘图标可显示或隐藏悬浮层。

## 数据与隐私

选择记录和歌词缓存位于：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\lyrics.db
```

网络请求只会把当前曲目的歌名、歌手、专辑名和时长发送给歌词搜索接口。
Apple Music 登录信息、音频数据和进程内存不会被读取或上传。

## 项目结构

- `src/AppleMusicDesktopLyrics.App`：WPF 悬浮层、候选窗口和托盘交互
- `src/AppleMusicDesktopLyrics.Core`：媒体会话、匹配、LRC 解析与 SQLite 记忆
- `tools/AppleMusicDesktopLyrics.Probe`：使用与桌面程序相同链路读取当前曲目并输出 JSON
