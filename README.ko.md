# Bazaar Advisor

[![English](https://img.shields.io/badge/lang-English-lightgrey.svg)](README.md)
[![한국어](https://img.shields.io/badge/lang-한국어-blue.svg)](README.ko.md)

The Bazaar 플레이 중 **지금 무엇을 고르면 좋을지** 추천해 주는 Windows WPF 데스크톱 앱입니다.
게임 안 BepInEx 플러그인이 현재 런 상태를 내보내면, 앱이 Mobalytics의 Kripparrian 빌드 가이드를 근거로 점수를 매겨 보여 줍니다.
**Mak** 빌드 5종(Magnus' Femur, Self-Poison, Magic Carpet, Potion, Freeze)과 **Karnok** 빌드 5종(Self-Slow, Max Health, Karst Enrage, Poison, Burn)이 들어 있습니다.

## 기능

- **상점 아이템 추천**: 지금 상점에 뜬 아이템을 목표 빌드 기준으로 순위 매기기(추천/좋음/보통/패스, 이유 표시, 골드 부족 표시)
- **레벨업 스킬 추천**: 스킬 선택지도 같은 방식으로 순위
- **이벤트/상인 선택**: 이름에 빌드 키워드가 있는지로 추정(예: Potion 빌드면 "Potion" 상인 우선) — 추정임을 표시
- **목표 빌드 판단**: 보유 카드로 빌드별 가능성(%)과 핵심 아이템 진행도 계산. 가이드의 결정 시점(예: Femur는 6일차)이 지나면 1위 빌드로 추천을 몰아 줌
- **찾아야 할 핵심 아이템**, **판매 후보**(어느 유력 빌드에도 안 쓰이는 아이템), 가이드 팁
- **빌드 가이드 화면**: 추천 근거가 되는 핵심/단계별 아이템, 시너지, 추천 인챈트, 팁
- **카드 그림**: 플러그인이 게임과 같은 방식(ArtKey → Addressables)으로 카드 그림을 읽어 `%LocalAppData%\BazaarAdvisor\images`에 PNG로 저장. 빌드 가이드에 나오는 카드는 앱이 미리 요청해 두고, 게임을 켜 두면 하나씩 채워짐
- **한글 카드 이름**: 게임이 받아 둔 번역 DB(`LocalLow\Tempo Storm\The Bazaar\prod\cache\translations\ko-KR.bytes`)를 그대로 사용(예: Magnus' Femur → 마그누스의 대퇴골). 추천 계산은 영어 원문 기준이라 언어와 무관
- **화면 언어**: 한국어 · 영어(설정 → 일반 → 언어, 앱을 다시 켜면 적용)
- **게임 안 단축키**: 키 한 번으로 선택지 고르기 · 리롤 · 추천 1순위 고르기(설정에서 끄거나 키를 바꿀 수 있음)
- 카드마다 **DB** 버튼 → bazaardb.gg 검색(내 카드·가이드 카드는 클릭)
- **게임 위에 띄워 쓰기**: 타이틀바 핀 버튼으로 항상 위 + 설정에서 배경 불투명도(20~100%, 슬라이더로 바로 미리보기). 글자·버튼은 그대로 두고 배경만 투명해짐

## 구조

| 프로젝트 | 설명 |
| --- | --- |
| `BazaarAdvisor` | 앱 진입점, DI 컨테이너 구성. 게임이 설치돼 있으면 플러그인도 같이 빌드해 `Plugin\`에 넣음 |
| `BazaarAdvisor.Forms` | View / ViewModel (MVVM) — 추천 화면, 빌드 가이드 화면, 설정 창 |
| `BazaarAdvisor.Main` | 상태 파일 감시, 빌드 가이드 로딩, **추천 엔진**(가이드 기반 점수 룰), 플러그인 설치 |
| `BazaarAdvisor.Support` | 커스텀 윈도우 크롬(타이틀바 버튼 등) 공용 컨트롤 |
| `BazaarAdvisor.Plugin` | BepInEx 5 플러그인 — 게임 상태를 `%LocalAppData%\BazaarAdvisor\state.json`으로 내보내고, 게임 안 오버레이 · 단축키를 맡음 |
| `BazaarAdvisor.Main.Tests` | 추천 엔진·상태 파싱 테스트(외부 패키지 없음) |

```
게임(The Bazaar) ── BepInEx 플러그인 ──▶ state.json ──▶ WPF 앱(GameStateWatcher → RecommendationEngine → 화면)
                    TheBazaar.Data.Run / CurrentState / Entities
```

게임 캐시에서 앱이 직접 읽는 것: `cards.json`(이름 → ArtKey), `translations\<언어>.bytes`(SQLite, 키 = 영어 원문의 MD5).

플러그인이 읽는 것: `TheBazaar.Data.Run`(일/시, 승패, 영웅, 골드·레벨·체력, 보드·스태시·스킬),
`Data.CurrentState`(Choice/Encounter/LevelUp… 단계, 리롤 비용, `SelectionSet` = 지금 고를 수 있는 카드), `Data.Entities`(카드 상세).
게임 규칙과 세이브는 건드리지 않습니다. 단축키나 오버레이 버튼을 누르면 플러그인이 대신 카드를 고르고 사고 옮깁니다.

## 내려받기

[릴리즈](https://github.com/Kyeongrok/the-bazaar-helper/releases/latest)에서 받습니다. .NET을 따로 설치할 필요가 없습니다.

- **설치판**: `BazaarHelper-win-Setup.exe` — 새 버전이 나오면 자동으로 업데이트
- **단일 실행 파일**: `BazaarAdvisor-v*-win-x64.exe` — 설치 없이 바로 실행

받은 뒤에는 아래 1, 3, 4번을 따라 합니다.

## 설치/실행

1. BepInEx 5가 게임 폴더에 설치돼 있어야 합니다(이미 `BazaarWheelClickFunc`를 쓰고 있다면 OK).
2. 빌드 후 실행:
   ```powershell
   dotnet build BazaarAdvisor/BazaarAdvisor.csproj
   dotnet run --project BazaarAdvisor/BazaarAdvisor.csproj
   ```
3. 앱 왼쪽 위 ⚙ → **플러그인 설치** (게임을 끈 상태에서). 게임 폴더가 다르면 같은 창에서 바꿉니다.
4. 게임을 실행하고 런을 시작하면 타이틀바 오른쪽이 `● HH:mm:ss 갱신`으로 바뀌며 추천이 뜹니다.

- .NET 8 SDK (`net8.0-windows`)
- MVVM: `CommunityToolkit.Mvvm`, 화면 전환: `LazyRegion.WPF`
- 게임이 기본 위치(`C:\Program Files (x86)\Steam\steamapps\common\The Bazaar`)가 아니면 `dotnet build BazaarAdvisor/BazaarAdvisor.csproj -p:BazaarDir="D:\...\The Bazaar"`

## 추천 점수 방식 (가이드 기반 룰)

`BazaarAdvisor.Main/Services/RecommendationEngine.cs`

1. **빌드 점수** = 보유 카드의 역할 점수(핵심 10, 초·중·후반 6~7, 보조 4, 필러 2, 핵심 스킬 8, 쓸만한 스킬 4) × 티어 배수(브론즈 1 ~ 레전더리 1.6) + 완성된 시너지 쌍 5 + 추천 인챈트 2. 스태시는 0.7배.
2. **빌드 가능성** = 빌드 점수의 소프트맥스. 온도는 `max(4, 14 - 일차)`라 초반엔 여러 빌드를 열어 두고 후반엔 1위로 수렴.
3. **선택지 점수** = Σ(빌드 가능성 × 그 빌드에서의 가치). 가치 = 역할 점수(단계·날짜 보정) + 보유 카드와의 시너지 + 같은 아이템 업그레이드(우선 업그레이드 대상은 +6) + 추천 인챈트.

가중치와 아이템 목록은 `BazaarAdvisor.Main/Data/`의 `mak_builds.json` · `karnok_builds.json`에 있습니다.
코드 수정 없이 바꾸려면 파일을 `%AppData%\BazaarAdvisor\builds\`로 복사해 고치고 앱의 **가이드 다시 읽기**를 누르세요(사용자 폴더가 우선).
다른 영웅은 `vanessa_builds.json`처럼 `"hero": "Vanessa"`로 파일을 추가하면 됩니다.

나중에 플레이 기록으로 학습하는 모델을 붙이려면 `RecommendationEngine`과 같은 입출력(`GameSnapshot` → `AdvisorResult`)으로 구현을 바꿔 끼우면 됩니다.

## 테스트

```powershell
dotnet run --project BazaarAdvisor.Main.Tests
```

## 출처

빌드 데이터: Mobalytics — Kripparrian Mak · Karnok 빌드 가이드
- https://mobalytics.gg/the-bazaar/mak-builds
