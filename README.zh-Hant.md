<div align="center">

# 歌羽

Lyriplume · Windows 上的 Apple Music 懸浮歌詞：逐字醒目提示、振假名、對唱雙行

[![最新版本](https://img.shields.io/github/v/release/matsuokajuri/Lyriplume?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=0088ff)](https://github.com/matsuokajuri/Lyriplume/releases/latest)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078d4)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

[English](README.md) · [简体中文](README.zh-Hans.md) · **繁體中文** · [日本語](README.ja.md) · [한국어](README.ko.md)

<img src="docs/images/word-by-word.webp" alt="歌詞隨演唱逐字變色、上浮並發光" width="760">

**[下載安裝程式](https://github.com/matsuokajuri/Lyriplume/releases/latest)**

</div>

> 非官方專案，與 Apple 以及各歌詞平台沒有任何關係。「Apple Music」是 Apple Inc. 的商標。2.3 及更早版本名為「Apple Music 桌面歌詞」。

## 特色

- **逐字跟隨**：唱到的字變色、微微上浮並發光，和 Apple Music 裡的效果相近（歌曲需有逐字時間軸）。
- **時間準確**：Windows 只提供整秒的播放進度，程式會推算出真實進度，與 Apple Music 內建歌詞相差約 0.03 秒。
- **振假名**：在日文漢字上方標註讀音。Apple Music 歌詞依實際唱法標註，例如「時間」唱成「とき」也會照實顯示。
- **對唱雙行**：兩個人同時唱不同的詞時，上下兩行同時醒目提示。
- **間奏圓點**：像 Apple Music 一樣，三個圓點隨間奏進度依序點亮。
- **多個歌詞來源**：Apple Music、[AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db)、LRCLIB、酷狗音樂，自動選擇最合適的版本，也可以手動挑選，或自己填寫歌名搜尋。選擇會為每首歌記住。
- **外觀可調**：字型大小、顏色、描邊、陰影、不透明度都能邊改邊預覽，內建思源黑體，也可以為不同語言的歌詞分別選擇字型；支援中文簡繁轉換。可以只顯示一行，也可以直排顯示，還能把調好的設定存成預設集。
- **不打擾**：可以鎖定並讓滑鼠穿透歌詞，可以開機後在背景等待音樂響起，也可以用快速鍵叫出。還可以跟隨 Apple Music：它開啟時顯示歌詞，關閉時隱藏。
- **五種介面語言**：English、简体中文、繁體中文、日本語、한국어。

## 安裝

1. 準備好 64 位元的 Windows 10（2004 或更新）或 Windows 11，以及 Microsoft Store 裡的 Apple Music 應用程式。目前只在 Windows 11 上實際測試過。
2. 從[發行頁面](https://github.com/matsuokajuri/Lyriplume/releases/latest)下載 `Lyriplume-Setup-…-win-x64.exe` 並執行。不需要另外安裝 .NET。
3. 在 Apple Music 裡播放一首歌，歌詞就會出現在螢幕下方。

安裝程式沒有程式碼簽章，Windows 可能提示「Windows 已保護您的電腦」。確認檔案來自本儲存庫的發行頁面後，可以按「其他資訊」→「仍要執行」；也可以用發行頁面上的 SHA256 核對檔案，或者[自行編譯](#自行編譯)。

## 使用

<img src="docs/images/overlay.webp" alt="滑鼠移到歌詞上時出現的控制按鈕" width="400">

把滑鼠移到歌詞上會出現控制按鈕，從左到右依序是：上一首、播放/暫停、下一首、歌詞延後和提前 0.1 秒、振假名開關、選擇歌詞、設定、鎖定、隱藏。

- 拖曳歌詞可以移動位置，靠近螢幕中線時會自動吸附（可以關閉）；也可以在 設定 → 一般 裡讓它置中，或貼著螢幕頂部、底部；寬度會隨歌詞長度自動變化。
- 想要直排，開啟 設定 → 顯示 → 直排顯示。可以選擇由左往右或由右往左捲動。直排歌詞預設在螢幕右側，位置和橫排的分開儲存。
- 鎖定後滑鼠會穿透歌詞；把滑鼠移到歌詞上，按中間的鎖形圖示即可解鎖。
- 隱藏後按兩下系統匣圖示，或按 `Ctrl + Alt + D` 重新顯示。如果這個組合在你的鍵盤上用來輸入字元，預設會改用其他按鍵，可在設定中查看或更改。

<img src="docs/images/vertical.webp" alt="直排歌詞，附振假名，下一句在左邊" width="400">

| 設定 | 選擇歌詞 |
| --- | --- |
| <img src="docs/images/settings.zh-Hant.webp" alt="設定視窗"> | <img src="docs/images/sources.zh-Hant.webp" alt="選擇歌詞視窗"> |

### 啟用 Apple Music 歌詞

不做這一步也能用，歌詞會來自其他來源。想要依實際唱法標註的振假名，以及讓大多數歌曲有逐字效果，需要用你自己的 Apple Music 訂閱授權：

1. 開啟 設定 → Apple Music → 管理授權。
2. 依視窗裡的步驟，從已登入 `music.apple.com` 的瀏覽器中複製 `media-user-token` 並貼上。

授權過期時程式會跳出通知，重做一次即可。`media-user-token` 相當於你的登入憑證，不要給別人，也不要貼到 issue 裡。

## 常見問題

**有些歌沒有逐字效果？**
只有做過逐字時間軸的歌曲才有：Apple Music 提供的抽樣約占一半，AMLL TTML DB 的志工也做了一些，以中文和日文歌為主。其他歌曲整句醒目提示。

**歌詞比歌聲早或晚？**
少數歌曲的歌詞本身就有偏差。用控制按鈕裡的 − 和 + 調整，會為這首歌單獨記住。

**歌詞不對，或者沒找到？**
在「選擇歌詞」裡換一個版本，或者用其中的「自訂配對」換個歌名或歌手再搜尋。

**支援 iTunes、Spotify 或網頁版 Apple Music 嗎？**
不支援，只適用於 Microsoft Store 裡的 Apple Music 應用程式。

## 隱私

- 尋找歌詞時，會把目前歌曲的歌名、歌手、專輯和長度傳送給上面列出的歌詞來源；自訂配對傳送的是你填寫的內容。AMLL TTML DB 例外，它在你的電腦上尋找：程式從 GitHub 下載它的歌曲目錄（每天最多一次），之後只下載符合的歌詞。
- `media-user-token` 只傳送給 Apple 的 `amp-api.music.apple.com`，在本機以 Windows DPAPI 加密儲存，不會寫入記錄檔。設定裡會顯示你的 Apple Music 個人檔案名稱和頭像，只放在記憶體中，不會儲存。
- 為了對齊時間，程式會讀取 Apple Music 視窗的進度列，以及它是否正在出聲。不讀取音訊內容，也不讀取 Apple Music 的處理程序記憶體。
- 沒有統計、遙測或自動更新。設定和歌詞快取都在 `%LOCALAPPDATA%\Lyriplume`，刪除這個資料夾就會清除全部資料。

## 使用前請了解

- Apple Music 歌詞需要你自己的訂閱和登入，程式不提供也不繞過任何帳號或訂閱限制。
- 歌詞來自 Apple Music 網頁介面和其他平台的非公開介面，可能隨時變動或停用；請自行遵守各平台的服務條款。
- 歌詞版權歸各自的權利人所有。本儲存庫不包含任何歌詞，程式只把查詢結果快取在你的電腦上，供個人顯示使用。
- 軟體依「原樣」提供，不作任何保證。

## 自行編譯

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。

```powershell
dotnet run --project .\src\Lyriplume.App -c Release
```

執行測試用 `dotnet test`；產生安裝程式用 `.\scripts\Build-Installer.ps1`，需要 Inno Setup 6。

具體行為、時間推算的原理和程式碼結構見[功能與實作細節](docs/details.md)（簡體中文）。介面翻譯有不自然的地方，歡迎提 issue 或直接修改 `src/Lyriplume.Core/Localization/Strings` 中的 JSON 檔案。

## 授權與致謝

程式碼以 [MIT 授權條款](LICENSE)發布。Apple Music 歌詞的請求流程參考了
[Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics)；
使用的全部第三方元件見 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
