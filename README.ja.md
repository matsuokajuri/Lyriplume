<div align="center">

# 歌羽

うたばね / Lyriplume · Windows の Apple Music に合わせて歌詞をデスクトップに表示：単語ごとのハイライト、ふりがな、デュエット

[![最新版](https://img.shields.io/github/v/release/matsuokajuri/Lyriplume?label=%E6%9C%80%E6%96%B0%E7%89%88&color=0088ff)](https://github.com/matsuokajuri/Lyriplume/releases/latest)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078d4)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

[English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md) · **日本語** · [한국어](README.ko.md)

<img src="docs/images/word-by-word.webp" alt="歌に合わせて単語が順に色づき、浮き上がって光る" width="760">

**[インストーラーをダウンロード](https://github.com/matsuokajuri/Lyriplume/releases/latest)**

</div>

> 非公式のソフトウェアです。Apple および歌詞サービス各社とは関係ありません。「Apple Music」は Apple Inc. の商標です。バージョン 2.3 までの名称は「Apple Music デスクトップ歌詞」でした。

## 特長

- **単語ごとに追従**：歌っている単語が色づき、少し浮き上がって光ります。Apple Music に近い見た目です（単語ごとのタイミングがある曲のみ）。
- **正確なタイミング**：Windows から得られる再生位置は秒単位だけです。アプリが実際の位置を割り出すので、Apple Music 自身の歌詞とのずれは約 0.03 秒に収まります。
- **ふりがな**：漢字の上に読みを表示します。Apple Music の歌詞では実際の歌い方に従うため、「時間」を「とき」と歌う場合もそのとおり表示されます。
- **デュエット**：二人が同時に違う歌詞を歌うところでは、上下 2 行を同時にハイライトします。
- **間奏**：Apple Music のように、3 つの点が間奏の進みに合わせて順に灯ります。
- **複数の提供元**：Apple Music、[AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db)、LRCLIB、Kugou Music から最も合う歌詞を自動で選びます。自分で選ぶことも、曲名などを入力して検索することもでき、選んだ歌詞は曲ごとに記憶されます。
- **見た目の調整**：文字サイズ、色、縁取り、影、不透明度を、プレビューを見ながら変えられます。源ノ角ゴシックを内蔵し、フォントは歌詞の言語ごとに選べます。中国語の簡体字と繁体字の変換もできます。1 行だけの表示や縦書きも選べ、気に入った設定はプリセットとして保存できます。
- **邪魔をしない**：ロックするとクリックが歌詞を通り抜けます。Windows の起動時に開始してバックグラウンドで音楽を待つことも、ショートカットで呼び出すこともできます。Apple Music に合わせて、開いたら表示し、終了したら隠すこともできます。
- **5 つの表示言語**：English、简体中文、繁體中文、日本語、한국어。

## インストール

1. 64 ビット版の Windows 10（2004 以降）または Windows 11 と、Microsoft Store の Apple Music アプリが必要です。動作を確認しているのは今のところ Windows 11 だけです。
2. [リリースページ](https://github.com/matsuokajuri/Lyriplume/releases/latest)から `Lyriplume-Setup-…-win-x64.exe` をダウンロードして実行します。.NET を別途インストールする必要はありません。
3. Apple Music で曲を再生すると、画面の下のほうに歌詞が表示されます。

インストーラーにはコード署名がないため、「Windows によって PC が保護されました」と表示されることがあります。このリポジトリのリリースページから入手したファイルであることを確かめたうえで、「詳細情報」→「実行」を選んでください。リリースページの SHA256 と照合することも、[自分でビルドする](#自分でビルドする)こともできます。

## 使い方

<img src="docs/images/overlay.webp" alt="歌詞にマウスを重ねると現れるボタン" width="400">

歌詞にマウスを重ねるとボタンが現れます。左から順に、前の曲、再生 / 一時停止、次の曲、歌詞を 0.1 秒遅らせる・早める、ふりがな、歌詞を選ぶ、設定、ロック、非表示です。

- 歌詞をドラッグすると移動できます。画面の中央に近づけると吸着します（オフにできます）。設定 → 一般 で、画面の中央や上端、下端に配置することもできます。幅は歌詞の長さに合わせて自動で変わります。
- 縦書きにするには、設定 → 表示 → 縦書き をオンにします。縦書きの歌詞は最初は画面の右側に表示され、位置は横書きとは別に記憶されます。
- ロック中はクリックが歌詞を通り抜けます。解除するには、歌詞にマウスを重ねて中央の錠のアイコンをクリックします。
- 隠した歌詞は、通知領域のアイコンをダブルクリックするか `Ctrl + Alt + D` を押すと再び表示されます。お使いのキーボードでこの組み合わせが文字の入力に使われる場合は、別のキーが既定になります。設定で確認・変更できます。

<img src="docs/images/vertical.webp" alt="ふりがな付きの縦書きの歌詞。次の行は左側" width="400">

| 設定 | 歌詞を選ぶ |
| --- | --- |
| <img src="docs/images/settings.ja.webp" alt="設定ウィンドウ"> | <img src="docs/images/sources.ja.webp" alt="歌詞を選ぶウィンドウ"> |

### Apple Music の歌詞を使う

この手順を行わなくても、他の提供元の歌詞で使えます。実際の歌い方に沿ったふりがなと、多くの曲での単語ごとの効果には、ご自身の Apple Music サブスクリプションでの認証が必要です。

1. 設定 → Apple Music → 認証を管理 を開きます。
2. 表示される手順に従い、`music.apple.com` にサインインしているブラウザーから `media-user-token` をコピーして貼り付けます。

有効期限が切れると通知が表示されるので、同じ手順をもう一度行ってください。`media-user-token` はパスワードと同じように扱うべきものです。他の人に渡したり、issue に貼り付けたりしないでください。

## よくある質問

**単語ごとにハイライトされない曲がある**
単語ごとのタイミングが付けられた曲だけが対象です。Apple Music では調べた範囲で約半数の曲にあり、AMLL TTML DB の有志も、中国語と日本語の曲を中心に作成しています。それ以外の曲は行ごとにハイライトします。

**歌詞が歌より早い、または遅い**
歌詞データ自体がずれている曲がまれにあります。ボタンの − と + で調整してください。調整は曲ごとに記憶されます。

**歌詞が違う、または見つからない**
「歌詞を選ぶ」で別の歌詞に切り替えるか、その中の「条件を指定して検索」で曲名やアーティストを変えて探してください。

**iTunes、Spotify、ウェブ版の Apple Music でも使える？**
使えません。Microsoft Store の Apple Music アプリ専用です。

## プライバシー

- 歌詞を探すとき、再生中の曲名、アーティスト、アルバム、長さを上記の提供元に送信します。条件を指定した検索では、入力した内容を送信します。AMLL TTML DB だけは、お使いの PC の中で検索します。曲の一覧を GitHub から 1 日 1 回までダウンロードし、その後は一致した歌詞だけをダウンロードします。
- `media-user-token` の送信先は Apple の `amp-api.music.apple.com` だけです。Windows DPAPI で暗号化して保存し、ログには記録しません。設定には Apple Music のプロフィールの名前と写真が表示されますが、メモリ上に置くだけで保存はしません。
- タイミングを合わせるために、Apple Music ウィンドウの再生バーと、音が出ているかどうかを読み取ります。音声の内容や Apple Music のメモリは読み取りません。
- 統計やテレメトリの送信、自動更新はありません。設定と歌詞のキャッシュは `%LOCALAPPDATA%\Lyriplume` にあり、このフォルダーを削除すればすべて消えます。

## ご利用の前に

- Apple Music の歌詞には、ご自身のサブスクリプションとサインインが必要です。アカウントや契約を提供したり、制限を回避したりするものではありません。
- 歌詞は Apple Music のウェブサイトや各サービスの非公開インターフェイスから取得しており、予告なく変更・停止されることがあります。各サービスの利用規約を守ってお使いください。
- 歌詞の著作権はそれぞれの権利者にあります。このリポジトリに歌詞は含まれていません。取得した歌詞は、個人で表示するためにお使いの PC に保存されるだけです。
- ソフトウェアは「現状のまま」提供され、いかなる保証もありません。

## 自分でビルドする

[.NET 10 SDK](https://dotnet.microsoft.com/download) が必要です。

```powershell
dotnet run --project .\src\Lyriplume.App -c Release
```

テストは `dotnet test` で実行します。インストーラーは `.\scripts\Build-Installer.ps1` で作成でき、Inno Setup 6 が必要です。

動作の詳細、タイミングの仕組み、コードの構成は[こちらの文書](docs/details.md)（中国語）にまとめています。翻訳に不自然なところがあれば、issue で知らせるか、`src/Lyriplume.Core/Localization/Strings` の JSON ファイルを直接直していただけると助かります。

## ライセンスと謝辞

コードは [MIT ライセンス](LICENSE)で公開しています。Apple Music の歌詞を取得する手順は
[Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics) を参考にしました。
使用しているサードパーティー製コンポーネントは [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) にすべて記載しています。
