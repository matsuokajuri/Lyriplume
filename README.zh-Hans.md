<div align="center">

# 歌羽

Lyriplume · Windows 上的 Apple Music 悬浮歌词：逐字高亮、振假名、对唱双行

[![最新版本](https://img.shields.io/github/v/release/matsuokajuri/Lyriplume?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=0088ff)](https://github.com/matsuokajuri/Lyriplume/releases/latest)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078d4)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

[English](README.md) · **简体中文** · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

<img src="docs/images/word-by-word.webp" alt="歌词随演唱逐字变色、上浮并发光" width="760">

**[下载安装包](https://github.com/matsuokajuri/Lyriplume/releases/latest)**

</div>

> 非官方项目，与 Apple 以及各歌词平台没有任何关系。“Apple Music”是 Apple Inc. 的商标。2.3 及更早版本名为“Apple Music 桌面歌词”。

## 特点

- **逐字跟随**：唱到的字变色、微微上浮并发光，和 Apple Music 里的效果相近（歌曲需有逐字时间轴）。
- **时间对得准**：系统只提供整秒的播放进度，程序会推算出真实进度，与 Apple Music 自带歌词相差约 0.03 秒。
- **振假名**：在日语汉字上方标注读音。Apple Music 歌词按实际唱法标注，例如“時間”唱成“とき”也会照实显示。
- **对唱双行**：两个人同时唱不同的词时，上下两行同时高亮。
- **间奏圆点**：像 Apple Music 一样，三个圆点随间奏进度依次点亮。
- **多个歌词来源**：Apple Music、[AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db)、LRCLIB、酷狗音乐，自动选最合适的版本，也可以手动挑选或自己填写歌名搜索。选择会为每首歌记住。
- **外观可调**：字号、颜色、描边、阴影、不透明度都能边改边预览，内置思源黑体，也可以为不同语言的歌词分别选字体；支持中文简繁转换。可以只显示一行，也可以竖排显示，还能把调好的配置存成预设。
- **不打扰**：可以锁定并让鼠标穿透歌词，可以开机后在后台等待音乐响起，也可以用快捷键唤出。还可以跟随 Apple Music：它打开时显示歌词，关闭时隐藏。
- **五种界面语言**：English、简体中文、繁體中文、日本語、한국어。

## 安装

1. 准备好 64 位的 Windows 10（2004 或更新）或 Windows 11，以及 Microsoft Store 里的 Apple Music 应用。目前只在 Windows 11 上实际测试过。
2. 从[发布页](https://github.com/matsuokajuri/Lyriplume/releases/latest)下载 `Lyriplume-Setup-…-win-x64.exe` 并运行。不需要另外安装 .NET。
3. 在 Apple Music 里播放一首歌，歌词就会出现在屏幕下方。

安装包没有购买代码签名证书，Windows 可能提示“Windows 已保护你的电脑”。确认文件来自本仓库的发布页后，可以点“更多信息” → “仍要运行”；也可以用发布页上的 SHA256 核对文件，或者[自己编译](#自己编译)。

## 使用

<img src="docs/images/overlay.webp" alt="鼠标移到歌词上时出现的控制按钮" width="400">

把鼠标移到歌词上会出现控制按钮，从左到右依次是：上一首、播放/暂停、下一首、歌词延后和提前 0.1 秒、振假名开关、选择歌词、设置、锁定、隐藏。

- 拖动歌词可以移动位置，靠近屏幕中线时会自动吸附（可以关闭）；也可以在 设置 → 通用 里让它居中，或者贴着屏幕顶部、底部；宽度会随歌词长度自动变化。
- 想要竖排，打开 设置 → 显示 → 竖排显示。可以选择从左往右或从右往左滚动。竖排歌词默认在屏幕右侧，位置和横排的分开保存。
- 锁定后鼠标会穿透歌词；把鼠标移到歌词上，点中间的锁形图标即可解锁。
- 隐藏后双击托盘图标，或按 `Ctrl + Alt + D` 重新显示。如果这个组合在你的键盘上用来输入字符，默认会换成别的键，可以在设置里查看或修改。

<img src="docs/images/vertical.webp" alt="竖排歌词，带振假名，下一句在左边" width="400">

| 设置 | 选择歌词 |
| --- | --- |
| <img src="docs/images/settings.zh-Hans.webp" alt="设置窗口"> | <img src="docs/images/sources.zh-Hans.webp" alt="选择歌词窗口"> |

### 启用 Apple Music 歌词

不做这一步也能用，歌词会来自其他来源。想要按实际唱法标注的振假名，以及让大多数歌曲有逐字效果，需要用你自己的 Apple Music 订阅授权：

1. 打开 设置 → Apple Music → 管理授权。
2. 按窗口里的步骤，从已登录 `music.apple.com` 的浏览器中复制 `media-user-token` 并粘贴。

授权过期时程序会弹出通知，重做一次即可。`media-user-token` 相当于你的登录凭据，不要发给别人，也不要贴到 issue 里。

## 常见问题

**有些歌没有逐字效果？**
只有做过逐字时间轴的歌曲才有：Apple Music 提供的抽样约占一半，AMLL TTML DB 的志愿者也做了一些，以中文和日语歌为主。其他歌曲整句高亮。

**歌词比歌声早或晚？**
少数歌曲的歌词本身就有偏差。用控制按钮里的 − 和 + 调整，会为这首歌单独记住。

**歌词不对，或者没找到？**
在“选择歌词”里换一个版本，或者用其中的“自定义匹配”换个歌名或歌手再搜。

**支持 iTunes、Spotify 或网页版 Apple Music 吗？**
不支持，只适用于 Microsoft Store 里的 Apple Music 应用。

## 隐私

- 查找歌词时，会把当前歌曲的歌名、歌手、专辑和时长发送给上面列出的歌词来源；自定义匹配发送的是你填写的内容。AMLL TTML DB 例外，它在你的电脑上查找：程序从 GitHub 下载它的歌曲目录（每天最多一次），之后只下载匹配到的歌词。
- `media-user-token` 只发送给 Apple 的 `amp-api.music.apple.com`，在本机用 Windows DPAPI 加密保存，不会写入日志。设置里会显示你的 Apple Music 资料名称和头像，只放在内存里，不会保存。
- 为了对齐时间，程序会读取 Apple Music 窗口的进度条，以及它是否在出声。不读取音频内容，也不读取 Apple Music 的进程内存。
- 没有统计、遥测或自动更新。设置和歌词缓存都在 `%LOCALAPPDATA%\Lyriplume`，删除这个文件夹就会清除全部数据。

## 使用前请了解

- Apple Music 歌词需要你自己的订阅和登录，程序不提供也不绕过任何账号或订阅限制。
- 歌词来自 Apple Music 网页接口和其他平台的非公开接口，可能随时变化或停用；请自行遵守各平台的服务条款。
- 歌词版权归各自的权利人所有。本仓库不包含任何歌词，程序只把查询结果缓存在你的电脑上，供个人显示使用。
- 软件按“原样”提供，不作任何保证。

## 自己编译

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。

```powershell
dotnet run --project .\src\Lyriplume.App -c Release
```

运行测试用 `dotnet test`；生成安装包用 `.\scripts\Build-Installer.ps1`，需要 Inno Setup 6。

想了解具体行为、时间推算的原理和代码结构，见[功能与实现细节](docs/details.md)。界面翻译有不自然的地方，欢迎提 issue 或直接修改，方法见[添加界面语言](docs/details.md#添加界面语言)。

## 许可证与致谢

代码以 [MIT 许可证](LICENSE)发布。Apple Music 歌词的请求流程参考了
[Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics)；
使用的全部第三方组件见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
