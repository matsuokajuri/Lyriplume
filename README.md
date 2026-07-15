# Apple Music 桌面歌词

Windows 上的 Apple Music 悬浮歌词组件。程序不读取 Apple Music 进程内存，
而是从系统媒体会话取得当前歌曲的歌名、歌手、专辑、时长和播放位置。配置
Apple Music 网页登录令牌后，会优先查询 Apple Music Catalog 的原始 TTML；
未配置、令牌失效、没有时间轴或匹配失败时，再查询其他歌词库。

## 已实现

- Apple Music 开始播放或切歌时自动刷新元数据和歌词
- 优先查询 Apple Music Catalog 原始 TTML，并行回退 LRCLIB、QQ 音乐、酷狗音乐、网易云音乐和 Musixmatch
- 自动适配 Apple Music 网页资源中的当前 JWT 格式，不再依赖旧项目写死的 `eyJh` 前缀
- 只接受带行时间轴的 Apple TTML；纯文本或无时间数据时继续使用其他歌词源
- 依据歌名、歌手、专辑、时长、版本标记和同步歌词可用性综合排名
- 网易云桌面歌词风格的透明置顶悬浮层：当前句整句高亮大字、下一句小字，换句时向上滚动，带描边阴影
- 上一句歌词结束后距离下一句开始超过 5 秒时，以 Apple Music 风格的三个圆点填充间奏；普通长句不会误触发
- 鼠标悬停时显示控制层：上一首、播放/暂停、下一首、切换歌词、锁定和隐藏
- 托盘菜单：显示/隐藏、切换歌词、重新查询、Apple Music 歌词授权、恢复自动匹配、鼠标穿透、退出
- 候选歌词窗口，可手动切换版本
- SQLite 分别记住每首歌的自动匹配结果和用户指定结果；下次播放优先恢复用户指定，否则直接套用自动结果
- Apple Music TTML 时间轴直接使用系统媒体会话播放位置，不施加默认或按歌曲保存的同步补偿
- 本地缓存自动匹配时的完整候选顺序，避免同一首歌重复查询，同时保留备选歌词切换能力
- 自动匹配缓存记录歌词源配置签名；启用 Apple 来源后，旧来源集合产生的缓存会自动刷新一次
- 可选的 Apple 原生同步歌词候选入口：双采样确认、切歌代际隔离、曲目标识/元数据/当前行评分、时间轴时长校验和上一首哈希拦截；验证失败会在 2 秒内回退已有缓存或网络源

## 运行

先在 Apple Music 中播放音乐，然后运行：

```powershell
dotnet run --project .\src\AppleMusicDesktopLyrics.App -c Release
```

或运行发布目录里的 `AppleMusicDesktopLyrics.App.exe`。

悬浮层可以直接拖动。需要点穿歌词层时，在系统托盘图标的右键菜单中启用
“鼠标穿透”；双击托盘图标可显示或隐藏悬浮层。

## Apple Music 歌词授权

在托盘菜单中选择“Apple Music 歌词授权…”，按照窗口提示从已经登录的
`music.apple.com` 浏览器会话中复制 `media-user-token`。保存前程序会调用
Apple Music storefront 接口验证令牌；通过后才会写入本机。

令牌过期后重新执行上述操作即可。也可以在同一窗口中清除令牌；清除后程序
仍会继续使用其他歌词库。

## 数据与隐私

选择记录和歌词缓存位于：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\lyrics.db
```

网络请求只会把当前曲目的歌名、歌手、专辑名和时长发送给歌词搜索接口。
配置 Apple Music 歌词源后，`media-user-token` 只发送给 Apple Music 的
`amp-api.music.apple.com`，并使用 Windows DPAPI 按当前 Windows 账户加密保存于：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\apple-music-auth.bin
```

令牌不会发送给其他歌词库或写入日志。音频数据和 Apple Music 进程内存不会被读取。
Apple 的网页接口并非稳定的公开歌词 API，未来若接口变化，程序会静默回退其他来源。

## 可选原生候选入口

核心程序不会读取其他进程。外部候选来源可以把一次只读快照写到：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\native-lyrics-candidate.json
```

JSON 对应 `NativeLyricsSnapshot`，包含观察时间、歌名、歌手、专辑、时长、
带时间轴的 TTML/LRC、歌词与当前播放曲目的内容 ID、是否直接关联当前播放项，
以及可选的当前高亮行。文件不存在时不会增加任何等待；文件存在时，程序会在
切歌后间隔 350 毫秒读取两次，只有内容稳定且可信评分达标才采用。纯文本、旧歌词、
时间轴与歌曲时长相差超过 5 秒或缺少当前曲目关联证据时，都会自动回退。

文件入口会以文件的最后写入时间作为实际观察时间，避免 JSON 中残留的旧时间造成误判。
该候选文件只在本机读取，不会写入长期歌词匹配缓存或上传。

## 项目结构

- `src/AppleMusicDesktopLyrics.App`：WPF 悬浮层、候选窗口和托盘交互
- `src/AppleMusicDesktopLyrics.Core`：媒体会话、匹配、LRC 解析与 SQLite 记忆
- `tools/AppleMusicDesktopLyrics.Probe`：使用与桌面程序相同链路读取当前曲目并输出 JSON

## 第三方说明

Apple Music Catalog 歌词请求流程参考了 MIT 许可的
[dropcreations/Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics)。
完整说明见 `THIRD_PARTY_NOTICES.md`。
