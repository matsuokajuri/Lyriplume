# Apple Music 桌面歌词

> 非官方项目，与 Apple 以及各歌词平台没有任何关系。“Apple Music”是 Apple Inc. 的商标。
>
> *Unofficial desktop lyrics overlay for Apple Music on Windows: word-by-word
> highlighting, furigana, duets. Not affiliated with Apple.*

Windows 上的 Apple Music 悬浮歌词组件。程序不读取 Apple Music 进程内存，
而是从系统媒体会话取得当前歌曲的歌名、歌手、专辑、时长和播放位置。配置
Apple Music 网页登录令牌后，会优先查询 Apple Music Catalog 的原始 TTML；
未配置、令牌失效、没有时间轴或匹配失败时，再查询其他歌词库。

## 已实现

- Apple Music 开始播放或切歌时自动刷新元数据和歌词
- 优先查询 Apple Music Catalog 原始 TTML，并行回退 LRCLIB、QQ 音乐、酷狗音乐、网易云音乐和 Musixmatch
- 自动适配 Apple Music 网页资源中的当前 JWT 格式，不再依赖旧项目写死的 `eyJh` 前缀
- 只接受带行时间轴的 Apple TTML；纯文本或无时间数据时继续使用其他歌词源
- Apple Music 提供逐字时间轴的歌曲（抽样约一半），当前句按演唱进度逐字填色，未唱部分沿用下一句的颜色和透明度；唱到的字微微上浮、放大并发光，唱完后放大和发光消失，字停在上浮后的位置（带振假名的词连同读音一起动）；Apple 有时把几个中日韩文字合在一起计时，显示时按字数平分这段时间、逐个抬起，所以其中单个字的时间是估算的；和声（背景人声）同样跟随；填色和动效都可在设置中分别关闭，没有逐字数据的歌词照常整句高亮
- 旧版本缓存的 Apple 歌词会在空闲时逐首补上逐字时间和发音（每 20 秒最多一首，最近听过的优先），还没补到的在播放时检查一次
- 依据歌名、歌手、专辑、时长、版本标记和同步歌词可用性综合排名；切歌后先确认时长属于新歌再匹配（Apple Music 会短暂报出上一首的时长），候选都对不上时不显示歌词，也不会硬选一首
- 网易云桌面歌词风格的透明置顶悬浮层：当前句整句高亮大字、下一句小字，换句时向上滚动，带描边阴影
- 对唱重叠时（Apple Music 歌词），两人同时唱的不同歌词上下两行同时高亮，各按自己的进度填色；每人固定占一行，换句时只换自己那一行，唱完恢复下一句预览。上一句尾音与下一句短暂重叠时仍正常换句
- 间奏（歌词空 8 秒以上，包括前奏和尾奏）以 Apple Music 风格的三个圆点表示：缓慢地放大缩小，随间奏进度逐个变成高亮色，在下一句开始前放大后消失；更短的停顿不显示圆点
- 鼠标悬停时显示控制层：上一首、播放/暂停、下一首、切换歌词来源、振假名开关、歌词提前/延后 0.1 秒（旁边显示当前偏移）、设置、锁定和隐藏；锁定后鼠标可穿透歌词层
- 托盘菜单：打开桌面歌词、设置、退出；双击托盘图标显示或隐藏悬浮层
- 设置窗口：歌词外观（字号、颜色、不透明度、描边、阴影、按语言选择字体）、应用主题（跟随系统/浅色/深色）、中文简繁转换、日语振假名、逐字高亮与逐字动效开关、显示歌词的全局快捷键、切换歌词来源、重新查询全部来源、恢复自动匹配、Apple Music 歌词授权，以及歌词时间偏移（±0.1 / ±0.5 秒）
- 候选歌词窗口，可手动切换版本；也可以在窗口里重新匹配来源（重新查询全部歌词源并重新排名，查询期间歌词照常显示，你记住的版本会保留）
- 自定义匹配：在候选歌词窗口里自己填写歌名、歌手、专辑、时长中的至少一项来查找歌词，没填的项不参与匹配；选用的版本会为当前这首歌记住。找不到歌词时也能打开这个窗口
- 日语歌词可在含汉字的词语上方显示平假名读音：Apple Music 歌词使用 Apple 提供的实际唱法（例如“時間”唱成“とき”也会照实标注），其他来源使用词典读音，可能与唱法不同；旧缓存会在播放时自动补上唱法；歌词语言自动识别，语言标签有误时也能纠正
- 同一时间只运行一个实例；再次启动会把已运行的悬浮层调到前台
- 记住悬浮层被拖到的位置；所在的显示器不在时暂时回到主屏幕底部，接回后恢复。可在设置中恢复默认位置
- 可在设置中开启开机自动启动：在后台启动，Apple Music 有歌曲时才显示悬浮层；在任务管理器里关闭同样有效
- Apple Music 登录过期时弹出系统通知，点击即可重新授权；设置中也会显示授权状态
- SQLite 分别记住每首歌的自动匹配结果和用户指定结果；下次播放优先恢复用户指定，否则直接套用自动结果
- 歌词时钟与 Apple Music 原生歌词对齐（误差约 ±30 ms），原理见下文“歌词时间”
- 歌词时间偏移按“歌曲 + 歌词版本”分别记住，Apple Music 歌词同样可以微调（个别歌曲的 Apple 歌词本身比歌声早或晚）；切换到同一首歌的其他歌词版本不会沿用这个偏移
- 本地缓存自动匹配时的完整候选顺序，避免同一首歌重复查询，同时保留备选歌词切换能力
- 自动匹配缓存记录歌词源配置签名；启用 Apple 来源或匹配规则更新后，旧缓存会先照常显示，再在后台重新匹配一次；你手动选择的版本不受影响
- 某个歌词源因网络错误或超时失败时，结果只作为临时缓存：下次播放先显示缓存，再在后台重新搜索，不会把“没有找到歌词”永久记住；单个歌词源超过 8 秒未响应不会拖住其他来源
- 可选的 Apple 原生同步歌词候选入口：双采样确认、切歌代际隔离、曲目标识/元数据/当前行评分、时间轴时长校验和上一首哈希拦截；验证失败会在 2 秒内回退已有缓存或网络源

## 运行

先在 Apple Music 中播放音乐，然后运行：

```powershell
dotnet run --project .\src\AppleMusicDesktopLyrics.App -c Release
```

或运行发布目录里的 `AppleMusicDesktopLyrics.App.exe`。安装包用
`.\scripts\Build-Installer.ps1` 生成（需要 Inno Setup 6），版本号取自
`Directory.Build.props`。

悬浮层可以直接拖动。点击控制层的锁形按钮后，鼠标会穿透歌词层，悬停时出现解锁按钮；
双击托盘图标可显示或隐藏悬浮层。

## 歌词时间

Apple Music 通过系统媒体会话只发布整秒位置，而且每次发布的是大约 1 秒前的进度；
发布计时器的周期约为 1.029 秒，所以大约每 35 次发布会跳过一个整数。程序据此推算
播放时钟的真实相位：每次正常发布都限定了时钟起点的范围，跳过整数之后的那次发布
几乎正好落在整秒上，能把误差压到约 30 ms。偏差通过 0.9–1.1 倍速平滑追赶，歌词不会
倒退回上一句。切歌和继续播放时，还会参考 Apple Music 音频会话的启动和出声时刻
作为初始估计。详细的分析与校准数据见 `docs/playback-phase-calibration.md`。

## Apple Music 歌词授权

在设置窗口中选择“Apple Music 歌词授权”，按照窗口提示从已经登录的
`music.apple.com` 浏览器会话中复制 `media-user-token`。保存前程序会调用
Apple Music storefront 接口验证令牌；通过后才会写入本机。

令牌过期后重新执行上述操作即可。也可以在同一窗口中清除令牌；清除后程序
仍会继续使用其他歌词库。

## 数据与隐私

选择记录和歌词缓存位于：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\lyrics.db
```

网络请求只会把当前曲目的歌名、歌手、专辑名和时长发送给歌词搜索接口；
使用自定义匹配时，发送的是你填写的内容（只填时长时，会用当前曲目的歌名和歌手）。
配置 Apple Music 歌词源后，`media-user-token` 只发送给 Apple Music 的
`amp-api.music.apple.com`，并使用 Windows DPAPI 按当前 Windows 账户加密保存于：

```text
%LOCALAPPDATA%\AppleMusicDesktopLyrics\apple-music-auth.bin
```

令牌不会发送给其他歌词库或写入日志。为了对齐歌词时间，程序会读取 Apple Music
窗口中进度条的数值（UI 自动化），以及 Apple Music 音频会话的状态和音量峰值
（只用来判断是否在出声），不读取音频内容，也不读取 Apple Music 的进程内存。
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

- `src/AppleMusicDesktopLyrics.App`：WPF 悬浮层、设置、候选窗口、托盘交互，以及进度条和音频会话观察器
- `src/AppleMusicDesktopLyrics.Core`：媒体会话与播放时钟、歌词源、匹配、LRC/TTML 解析、语言识别、振假名与 SQLite 记忆
- `tests/AppleMusicDesktopLyrics.Core.Tests`：xUnit 单元测试（`dotnet test`），不需要 Apple Music 运行
- `tests/AppleMusicDesktopLyrics.App.Tests`：界面测试，真实创建歌词控件和各个窗口并检查显示结果；窗口都在屏幕外，不读写用户数据，可以在程序运行时执行
- `tools/AppleMusicDesktopLyrics.Probe`：实时诊断工具：读取当前曲目和歌词（默认）、
  `--verify-cached-apple-ttml`（检查本机缓存）、`--smoke-providers`（联网检查各歌词源）、
  `--watch-playback-clock <秒> <日志>`（无界面运行播放时钟并记录诊断）、
  `--replay-clock-phase <日志>`（用诊断日志重放相位推算）
- `tools/AppleMusicDesktopLyrics.VisualVerifier`：配合 `scripts/Analyze-VisualDiagnostics.py` 做录屏换行校验
- `installer`、`scripts`：安装包脚本与播放诊断脚本；`docs`：时间同步与视觉回归的分析记录

## 使用前请了解

- Apple Music 歌词需要你自己的 Apple Music 订阅和登录，程序不提供也不绕过任何账号或订阅限制。
- 歌词来自 Apple Music 网页接口和 LRCLIB、QQ 音乐、酷狗音乐、网易云音乐、Musixmatch 的非公开接口，
  可能随时变化或停用；使用时请自行遵守各平台的服务条款。
- 歌词版权归各自的权利人所有。本仓库不包含任何歌词；程序只把查询结果缓存在你的电脑上，供个人显示使用。
- 软件按“原样”提供，不作任何保证。

## 许可证

代码以 [MIT 许可证](LICENSE)发布。使用的第三方组件见 `THIRD_PARTY_NOTICES.md`。

## 第三方说明

Apple Music Catalog 歌词请求流程参考了 MIT 许可的
[dropcreations/Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics)。
完整说明见 `THIRD_PARTY_NOTICES.md`。
