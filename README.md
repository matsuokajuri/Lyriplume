<div align="center">

# Lyriplume

Floating lyrics for Apple Music on Windows: word by word, with furigana and duets

[![Latest release](https://img.shields.io/github/v/release/matsuokajuri/Lyriplume?label=release&color=0088ff)](https://github.com/matsuokajuri/Lyriplume/releases/latest)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078d4)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**English** · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

<img src="docs/images/word-by-word.webp" alt="Each word lights up, rises and glows as it is sung" width="760">

**[Download the installer](https://github.com/matsuokajuri/Lyriplume/releases/latest)**

</div>

> Unofficial. Not affiliated with Apple or any lyrics service. Apple Music is a trademark of Apple Inc. Until version 2.3 the app was called Apple Music Desktop Lyrics.

## Features

- **Word by word**: the word being sung changes color, rises and glows, much like in Apple Music (for songs timed by word).
- **In time**: Windows only reports whole seconds of the playback position. The app works out the real one, to within about 0.03 s of Apple Music's own lyrics.
- **Furigana**: readings above Japanese kanji. With Apple Music lyrics they show what is actually sung, such as とき for 時間.
- **Duets**: when two people sing different words at once, both lines are highlighted.
- **Interludes**: three dots that light up one after another, as in Apple Music.
- **Several sources**: Apple Music, [AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db), LRCLIB and Kugou Music. The best match is chosen automatically; you can pick another or search with your own title, and your choice is remembered for each song.
- **Your look**: size, colors, outline, shadow and opacity, with a live preview; a separate font for each lyrics language (Source Han Sans is included), and conversion between Simplified and Traditional Chinese. Show one line or two, horizontal or vertical, and save a setup you like as a preset.
- **Out of the way**: lock the lyrics so that clicks pass through, start with Windows and wait for music in the background, or bring the lyrics back with a shortcut. The lyrics can also follow Apple Music: they appear when it opens and hide when it closes.
- **Five interface languages**: English, 简体中文, 繁體中文, 日本語, 한국어.

## Install

1. You need 64-bit Windows 10 (2004 or later) or Windows 11, and the Apple Music app from the Microsoft Store. So far it has only been tested on Windows 11.
2. Download `Lyriplume-Setup-…-win-x64.exe` from the [releases](https://github.com/matsuokajuri/Lyriplume/releases/latest) and run it. .NET does not need to be installed.
3. Play a song in Apple Music. The lyrics appear at the bottom of the screen.

The installer is not signed, so Windows may say that it “protected your PC”. Once you have made sure that the file comes from this repository's releases, choose “More info” → “Run anyway”. You can also compare the SHA256 given with the release, or [build it yourself](#build-it-yourself).

## Use

<img src="docs/images/overlay.webp" alt="The buttons that appear when the pointer is over the lyrics" width="400">

Move the pointer over the lyrics for the buttons. From left to right: previous, play/pause, next, lyrics 0.1 s later and earlier, furigana, choose lyrics, settings, lock, hide.

- Drag the lyrics to move them; near the middle of the screen they snap into place (this can be turned off). You can also use Settings → General to center them or put them along the top or bottom of the screen. Their width follows the length of the lines.
- For vertical lyrics, turn on Settings → Display → Vertical text. The next line can be on the left or on the right. They start at the right side of the screen and have a position of their own.
- While locked, clicks go through the lyrics. Point at them and click the lock in the middle to unlock.
- When hidden, double-click the tray icon or press `Ctrl + Alt + D` to show them again. If that types a character on your keyboard, another key is used by default; see or change it in Settings.

<img src="docs/images/vertical.webp" alt="Vertical lyrics with furigana; the next line is to the left" width="400">

| Settings | Choose Lyrics |
| --- | --- |
| <img src="docs/images/settings.en.webp" alt="The settings window"> | <img src="docs/images/sources.en.webp" alt="The window for choosing a lyrics source"> |

### Lyrics from Apple Music

The app works without this, using the other sources. Furigana as sung, and word-by-word effects for most songs, need access with your own Apple Music subscription:

1. Open Settings → Apple Music → Manage Access.
2. Follow the steps there to copy `media-user-token` from a browser signed in to `music.apple.com`.

You get a notification when it expires; just do it again. `media-user-token` works like a password: do not give it to anyone or paste it into an issue.

## Questions

**Why do some songs have no word-by-word effect?**
Only songs that someone has timed by word do: Apple Music, for about half of those sampled, or the volunteers of AMLL TTML DB, mostly for Chinese and Japanese songs. Others are highlighted line by line.

**The lyrics are early or late.**
For a few songs the lyrics themselves are off. Adjust them with the − and + buttons; this is remembered for the song.

**The lyrics are wrong or missing.**
Pick another version under “Choose Lyrics”, or try “Custom Search” there with another title or artist.

**Does it work with iTunes, Spotify or Apple Music on the web?**
No, only with the Apple Music app from the Microsoft Store.

## Privacy

- To find lyrics, the title, artist, album and length of the current song are sent to the sources listed above. A custom search sends what you typed. AMLL TTML DB is searched on your own computer instead: the app downloads its list of songs from GitHub, at most once a day, and then only the lyrics that fit.
- `media-user-token` is only sent to Apple's `amp-api.music.apple.com`. It is stored encrypted with Windows DPAPI and never logged. The settings show the name and picture of your Apple Music profile; these are only kept in memory.
- For timing, the app reads the progress bar of the Apple Music window and whether Apple Music is making sound. It does not read the audio itself or the memory of Apple Music.
- No statistics, telemetry or automatic updates. Settings and cached lyrics are in `%LOCALAPPDATA%\Lyriplume`; deleting that folder removes everything.

## Before you use it

- Lyrics from Apple Music need your own subscription and sign-in. The app does not provide or get around any account or subscription.
- The lyrics come from the interface of the Apple Music website and non-public interfaces of other services. These can change or stop at any time. Please follow the terms of each service.
- Lyrics belong to their rights holders. This repository contains none; the app only caches what it finds on your computer, for your own display.
- Provided “as is”, without warranty of any kind.

## Build it yourself

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet run --project .\src\Lyriplume.App -c Release
```

`dotnet test` runs the tests. `.\scripts\Build-Installer.ps1` builds the installer and needs Inno Setup 6.

[Details of the behavior, the timing and the code](docs/details.md) are in Chinese. Corrections to the translations are welcome: they are plain JSON files in `src/Lyriplume.Core/Localization/Strings`.

## License and credits

The code is available under the [MIT License](LICENSE). The way lyrics are requested from Apple Music was informed by
[Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics).
All third-party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
