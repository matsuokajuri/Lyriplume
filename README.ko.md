<div align="center">

# Lyriplume

Windows의 Apple Music에 맞춰 바탕 화면에 가사 표시: 단어별 강조, 후리가나, 듀엣

[![최신 버전](https://img.shields.io/github/v/release/matsuokajuri/Lyriplume?label=%EC%B5%9C%EC%8B%A0%20%EB%B2%84%EC%A0%84&color=0088ff)](https://github.com/matsuokajuri/Lyriplume/releases/latest)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078d4)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

[English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · **한국어**

<img src="docs/images/word-by-word.webp" alt="노래에 맞춰 단어가 차례로 물들며 떠오르고 빛나는 모습" width="760">

**[설치 프로그램 다운로드](https://github.com/matsuokajuri/Lyriplume/releases/latest)**

</div>

> 비공식 프로그램입니다. Apple이나 가사 서비스 업체와는 관련이 없습니다. ‘Apple Music’은 Apple Inc.의 상표입니다. 버전 2.3까지의 이름은 ‘Apple Music 데스크톱 가사’였습니다.

## 특징

- **단어별 강조**: 부르는 단어의 색이 바뀌고 살짝 떠오르며 빛납니다. Apple Music과 비슷한 효과입니다(단어별 타이밍이 있는 곡만 해당).
- **정확한 타이밍**: Windows는 재생 위치를 초 단위로만 알려 줍니다. 앱이 실제 위치를 계산하므로 Apple Music 자체 가사와의 차이는 약 0.03초입니다.
- **후리가나**: 일본어 한자 위에 읽는 법을 표시합니다. Apple Music 가사는 실제로 부르는 대로 표시하므로, 「時間」을 「とき」로 부르면 그대로 나옵니다.
- **듀엣**: 두 사람이 동시에 다른 가사를 부르면 위아래 두 줄을 함께 강조합니다.
- **간주**: Apple Music처럼 점 세 개가 간주의 진행에 따라 차례로 켜집니다.
- **여러 가사 출처**: Apple Music, [AMLL TTML DB](https://github.com/amll-dev/amll-ttml-db), LRCLIB, Kugou Music에서 가장 잘 맞는 가사를 자동으로 고릅니다. 직접 고르거나 곡명을 입력해 검색할 수도 있으며, 선택한 가사는 곡마다 기억됩니다.
- **모양 조정**: 글자 크기, 색상, 외곽선, 그림자, 불투명도를 미리 보면서 바꿀 수 있고, 본고딕이 들어 있고 가사 언어마다 글꼴을 따로 고를 수도 있습니다. 중국어 간체와 번체 변환도 지원합니다. 한 줄만 표시하거나 세로로 표시할 수도 있고, 마음에 드는 설정을 프리셋으로 저장할 수도 있습니다.
- **방해하지 않음**: 잠그면 클릭이 가사를 통과합니다. Windows와 함께 시작해 백그라운드에서 음악을 기다리게 하거나, 단축키로 불러낼 수도 있습니다. Apple Music을 따라 열리면 표시하고 닫히면 숨기게 할 수도 있습니다.
- **다섯 가지 표시 언어**: English, 简体中文, 繁體中文, 日本語, 한국어.

## 설치

1. 64비트 Windows 10(2004 이상) 또는 Windows 11과 Microsoft Store의 Apple Music 앱이 필요합니다. 지금까지는 Windows 11에서만 실제로 확인했습니다.
2. [릴리스 페이지](https://github.com/matsuokajuri/Lyriplume/releases/latest)에서 `Lyriplume-Setup-…-win-x64.exe`를 내려받아 실행합니다. .NET을 따로 설치할 필요는 없습니다.
3. Apple Music에서 곡을 재생하면 화면 아래쪽에 가사가 나타납니다.

설치 프로그램에 코드 서명이 없어 ‘Windows의 PC 보호’ 화면이 나타날 수 있습니다. 이 저장소의 릴리스 페이지에서 받은 파일인지 확인한 뒤 ‘추가 정보’ → ‘실행’을 선택하세요. 릴리스 페이지의 SHA256과 비교하거나 [직접 빌드](#직접-빌드)할 수도 있습니다.

## 사용 방법

<img src="docs/images/overlay.webp" alt="가사 위에 마우스를 올리면 나타나는 버튼" width="400">

가사 위에 마우스를 올리면 버튼이 나타납니다. 왼쪽부터 이전 곡, 재생/일시 정지, 다음 곡, 가사 0.1초 늦추기와 앞당기기, 후리가나, 가사 선택, 설정, 잠금, 숨기기입니다.

- 가사를 끌면 위치가 바뀝니다. 화면 가운데에 가까워지면 자동으로 맞춰집니다(끌 수 있음). 설정 → 일반에서 화면 가운데나 위쪽, 아래쪽에 맞출 수도 있습니다. 너비는 가사 길이에 맞춰 자동으로 바뀝니다.
- 세로로 표시하려면 설정 → 표시 → 세로쓰기를 켜세요. 스크롤 방향은 왼쪽에서 오른쪽과 오른쪽에서 왼쪽 중에서 고를 수 있습니다. 세로 가사는 처음에 화면 오른쪽에 나타나며, 위치는 가로 가사와 따로 저장됩니다.
- 잠겨 있을 때는 클릭이 가사를 통과합니다. 가사 위에 마우스를 올리고 가운데의 자물쇠를 클릭하면 잠금이 해제됩니다.
- 숨긴 가사는 알림 영역의 아이콘을 두 번 클릭하거나 `Ctrl + Alt + D`를 누르면 다시 나타납니다. 사용 중인 키보드에서 이 조합으로 문자를 입력한다면 다른 키가 기본값이 되며, 설정에서 확인하고 바꿀 수 있습니다.

<img src="docs/images/vertical.webp" alt="후리가나가 있는 세로 가사. 다음 줄은 왼쪽" width="400">

| 설정 | 가사 선택 |
| --- | --- |
| <img src="docs/images/settings.ko.webp" alt="설정 창"> | <img src="docs/images/sources.ko.webp" alt="가사 선택 창"> |

### Apple Music 가사 사용하기

이 과정을 거치지 않아도 다른 출처의 가사로 사용할 수 있습니다. 실제로 부르는 대로의 후리가나와 대부분의 곡에서 단어별 효과를 보려면 본인의 Apple Music 구독으로 인증해야 합니다.

1. 설정 → Apple Music → 인증 관리를 엽니다.
2. 창에 나오는 순서대로, `music.apple.com`에 로그인된 브라우저에서 `media-user-token`을 복사해 붙여넣습니다.

인증이 만료되면 알림이 나타나며, 같은 과정을 다시 하면 됩니다. `media-user-token`은 비밀번호와 같습니다. 다른 사람에게 주거나 issue에 붙여넣지 마세요.

## 자주 묻는 질문

**단어별로 강조되지 않는 곡이 있어요**
단어별 타이밍이 만들어진 곡만 해당합니다. Apple Music은 표본의 절반 정도에 제공하며, AMLL TTML DB의 자원봉사자들도 중국어와 일본어 곡을 중심으로 만들고 있습니다. 나머지 곡은 줄 단위로 강조됩니다.

**가사가 노래보다 빠르거나 늦어요**
가사 자체가 어긋난 곡이 드물게 있습니다. 버튼의 −와 +로 조정하세요. 조정한 값은 곡마다 기억됩니다.

**가사가 다르거나 찾을 수 없어요**
‘가사 선택’에서 다른 가사를 고르거나, 그 안의 ‘직접 검색’에서 곡명이나 아티스트를 바꿔 검색해 보세요.

**iTunes, Spotify, 웹용 Apple Music에서도 되나요?**
아니요. Microsoft Store의 Apple Music 앱에서만 작동합니다.

## 개인정보

- 가사를 찾을 때 현재 곡의 제목, 아티스트, 앨범, 길이를 위에 적힌 출처로 보냅니다. 직접 검색할 때는 입력한 내용을 보냅니다. AMLL TTML DB만은 사용자의 컴퓨터에서 검색합니다. 곡 목록을 GitHub에서 하루에 한 번까지만 내려받고, 그다음에는 일치하는 가사만 내려받습니다.
- `media-user-token`은 Apple의 `amp-api.music.apple.com`으로만 보냅니다. Windows DPAPI로 암호화해 저장하며 로그에 남기지 않습니다. 설정에는 Apple Music 프로필의 이름과 사진이 표시되지만, 메모리에만 두고 저장하지 않습니다.
- 시간을 맞추기 위해 Apple Music 창의 재생 막대와 소리가 나고 있는지를 읽습니다. 오디오 내용이나 Apple Music의 메모리는 읽지 않습니다.
- 통계, 원격 분석, 자동 업데이트가 없습니다. 설정과 가사 캐시는 `%LOCALAPPDATA%\Lyriplume`에 있으며, 이 폴더를 삭제하면 모두 지워집니다.

## 사용하기 전에

- Apple Music 가사에는 본인의 구독과 로그인이 필요합니다. 이 앱은 계정이나 구독을 제공하지 않으며 제한을 우회하지도 않습니다.
- 가사는 Apple Music 웹사이트와 다른 서비스의 비공개 인터페이스에서 가져오므로 언제든지 바뀌거나 중단될 수 있습니다. 각 서비스의 약관을 지켜 사용해 주세요.
- 가사의 저작권은 각 권리자에게 있습니다. 이 저장소에는 가사가 들어 있지 않으며, 앱은 찾은 가사를 개인적으로 표시하기 위해 사용자의 컴퓨터에만 저장합니다.
- 소프트웨어는 ‘있는 그대로’ 제공되며 어떠한 보증도 하지 않습니다.

## 직접 빌드

[.NET 10 SDK](https://dotnet.microsoft.com/download)가 필요합니다.

```powershell
dotnet run --project .\src\Lyriplume.App -c Release
```

테스트는 `dotnet test`로 실행합니다. 설치 프로그램은 `.\scripts\Build-Installer.ps1`로 만들며 Inno Setup 6이 필요합니다.

동작과 타이밍 원리, 코드 구조는 [별도 문서](docs/details.md)(중국어)에 정리되어 있습니다. 번역이 어색한 부분이 있으면 issue로 알려 주시거나 `src/Lyriplume.Core/Localization/Strings`의 JSON 파일을 직접 고쳐 주세요.

## 라이선스와 감사의 말

코드는 [MIT 라이선스](LICENSE)로 공개되어 있습니다. Apple Music 가사를 요청하는 방식은
[Manzana-Apple-Music-Lyrics](https://github.com/dropcreations/Manzana-Apple-Music-Lyrics)를 참고했습니다.
사용한 모든 타사 구성 요소는 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 있습니다.
