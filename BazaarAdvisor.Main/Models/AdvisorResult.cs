using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Main.Models;

/// <summary>스냅샷 하나에 대한 추천 결과 전체.</summary>
public sealed class AdvisorResult
{
    public static readonly AdvisorResult Empty = new();

    /// <summary>빌드별 진행도와 가능성(높은 순).</summary>
    public IReadOnlyList<BuildScore> Builds { get; init; } = Array.Empty<BuildScore>();

    /// <summary>지금 가장 유력한 목표 빌드. 근거가 하나도 없으면 null.</summary>
    public BuildScore? Target { get; init; }

    /// <summary>현재 선택지(상점/스킬/이벤트)의 추천 순위(높은 순).</summary>
    public IReadOnlyList<OptionAdvice> Options { get; init; } = Array.Empty<OptionAdvice>();

    /// <summary>보유 아이템·스킬이 목표 빌드에 얼마나 맞는지. 판매 후보 표시에 쓴다.</summary>
    public IReadOnlyList<OwnedAdvice> Owned { get; init; } = Array.Empty<OwnedAdvice>();

    /// <summary>목표 빌드에서 아직 없는 핵심 아이템/스킬.</summary>
    public IReadOnlyList<string> MissingCore { get; init; } = Array.Empty<string>();

    /// <summary>찾아야 할 핵심 아이템의 영어 이름(그림을 찾을 때). 스킬은 뺀다.</summary>
    public IReadOnlyList<string> MissingCoreItems { get; init; } = Array.Empty<string>();

    /// <summary>찾아야 할 핵심 스킬의 영어 이름(그림을 찾을 때).</summary>
    public IReadOnlyList<string> MissingCoreSkills { get; init; } = Array.Empty<string>();

    /// <summary>오늘 나오면 좋은 것(내 영웅 풀 · 오늘 나올 만한 등급, 보드에 넣으면 전투력이 가장 많이 오르는 순).</summary>
    public IReadOnlyList<LikelyItem> LikelyGood { get; init; } = Array.Empty<LikelyItem>();

    /// <summary>보드 배치 추천(보드+보관함 아이템으로 보드 10칸을 채우는 방법).</summary>
    public PlacementPlan Placement { get; init; } = PlacementPlan.Empty;

    /// <summary>6일차부터: 검 지팡이를 빼도 될 만큼 대신할 보드가 갖춰졌는지.</summary>
    public bool CaneReady { get; init; }

    /// <summary>상점 리롤 평가(리롤할 수 있는 상인에서만). 없으면 null.</summary>
    public RerollAdvice? Reroll { get; init; }

    /// <summary>지금 보드의 승률(과거 상대들과 붙여 본 평균, 0~1). 추천을 보인 뒤 따로 채운다.</summary>
    public double? WinNow { get; set; }

    /// <summary>이 런이 10승으로 끝날 확률 어림. 승률과 같이 뒤에 채운다.</summary>
    public BazaarAdvisor.Main.Services.TenWin? TenWin { get; set; }

    /// <summary>분석 단계별 시간(메인 창 "연산 시간").</summary>
    public IReadOnlyList<PhaseTiming> Timings { get; set; } = Array.Empty<PhaseTiming>();

    /// <summary>상황 안내 문구(빌드 결정 시점, 골드 부족 등).</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

public sealed class BuildScore
{
    public required BuildGuide Guide { get; init; }

    /// <summary>보유 카드로 계산한 원점수.</summary>
    public double RawScore { get; init; }

    /// <summary>원점수를 소프트맥스로 바꾼 "이 빌드로 갈 가능성"(0~1, 합 1).</summary>
    public double Probability { get; init; }

    public int CoreOwned { get; init; }
    public int CoreTotal { get; init; }

    /// <summary>핵심 아이템 중 가진 것(가이드 이름).</summary>
    public IReadOnlyList<string> CoreHave { get; init; } = Array.Empty<string>();

    /// <summary>핵심 아이템 보유 비율(0~1).</summary>
    public double CoreProgress => CoreTotal == 0 ? 0 : (double)CoreOwned / CoreTotal;

    /// <summary>점수에 기여한 보유 카드 이름.</summary>
    public IReadOnlyList<string> Contributors { get; init; } = Array.Empty<string>();
}

public enum OptionVerdict
{
    /// <summary>가장 좋은 선택(1위이면서 점수가 충분함).</summary>
    Best,
    /// <summary>빌드에 도움이 됨.</summary>
    Good,
    /// <summary>쓸 수는 있음(필러, 다른 빌드용 등).</summary>
    Okay,
    /// <summary>건너뛸 수 없는 선택(이벤트 등)에서 1위가 아닌 것: 고를 수는 있지만 가치가 낮음.</summary>
    Low,
    /// <summary>가이드 기준으로 관련 없음.</summary>
    Skip,
}

public sealed class OptionAdvice
{
    /// <summary>점수를 따로 고칠 수 있는 복사본(카드는 같은 객체).</summary>
    public OptionAdvice Copy() => (OptionAdvice)MemberwiseClone();

    public required CardInfo Card { get; init; }

    /// <summary>전투 선택지(몬스터)면 예상 전투(양쪽 체력 곡선 포함). 게임 화면 "몬스터별 예상 전투" 그래프.</summary>
    public BazaarAdvisor.Main.Services.FightForecast? Fight { get; init; }
    public double Score { get; set; }
    public int Rank { get; set; }
    public OptionVerdict Verdict { get; set; }

    /// <summary>점수가 가장 많이 나온 빌드 이름(없으면 null).</summary>
    public string? BestBuild { get; init; }

    public bool Affordable { get; set; } = true;

    /// <summary>골드가 모자라 먼저 팔 보관함 물건(카드 InstanceId). 비면 그냥 산다.</summary>
    public IReadOnlyList<string> SellToBuy { get; set; } = Array.Empty<string>();

    /// <summary>사면 보관함에서 함께 보드로 올릴 것(InstanceId): 사려고 이것을 팔지 않는다.</summary>
    public IReadOnlyList<string> Partners { get; set; } = Array.Empty<string>();

    /// <summary>사면 배치 추천이 보드에서 빼는 것(InstanceId): 보관함까지 꽉 찼으면 이것을 팔아 자리를 낸다.</summary>
    public IReadOnlyList<string> Displaced { get; set; } = Array.Empty<string>();

    /// <summary>이름으로만 추정한 점수인지(상인/이벤트 선택지).</summary>
    public bool IsGuess { get; init; }

    public IReadOnlyList<string> Reasons { get; set; } = Array.Empty<string>();

    /// <summary>이 카드를 가졌을 때 30초 전투력이 얼마나 바뀌는지(시뮬레이션). 계산 안 했으면 null.</summary>
    public double? PowerGain { get; set; }

    /// <summary>골랐을 때의 승률(0~1). 계산 안 했으면 null.</summary>
    public double? WinChance { get; set; }

    /// <summary>골랐을 때 이 런의 10승 확률(0~1).</summary>
    public double? TenWinChance { get; set; }

    /// <summary>이벤트 선택지의 보정 전 기대 전투력(실제와 비교해 피드백할 때 씀).</summary>
    public double? PredictedRaw { get; init; }

    /// <summary>목표 빌드 재료 가산점(6일차부터 커짐). 배치에 바로 안 들어가도 보관함에 모아 둘 이유.</summary>
    public double TargetPull { get; init; }

    /// <summary>보드에 놓지 않고 변화시켜 쓰는 값으로 매긴 것(촉매 · 시약): 배치에 안 들어가도 살 이유가 있다.</summary>
    public bool ForTransform { get; init; }

    /// <summary>공짜로 받는 것이면 팔아서 얻는 값(전투력 환산). 아니면 0.</summary>
    public double FreeWorth { get; init; }

    /// <summary>보드에 안 놓고 보관함에 두기만 해도 얻는 전투력 몫(매일 납 · 촉매를 주는 증류기 …). 자리가 없으면 0.</summary>
    public double StashWorth { get; init; }

    /// <summary>사면 비슷한 날 과거 상대에게 이길 확률이 오르는 만큼(확률로 골라낸 아이템만, 0~1).</summary>
    public double OddsGain { get; set; }

    /// <summary>스킬: PowerGain 가운데 지금이 아니라 며칠 뒤 보드에서 나올 몫.</summary>
    public double LaterGain { get; init; }

    /// <summary>마우스를 올리면 보일 자세한 내용(예: 전투 예측의 상대 HP·피해·보드). 없으면 빈 문자열.</summary>
    public string Details { get; init; } = "";

    /// <summary>이 선택지(상인 · 이벤트)에서 나올 만한 카드: 볼 확률 높은 순(같으면 전투력 큰 순), 전투력이 오르는 것만.</summary>
    public IReadOnlyList<LikelyItem> Offers { get; init; } = Array.Empty<LikelyItem>();

    /// <summary>아이템을 넣으려면 보드에서 빼야 하는 카드.</summary>
    public IReadOnlyList<CardInfo> Replaces { get; init; } = Array.Empty<CardInfo>();

    /// <summary>
    /// 싸움을 이기면 상대 보드의 아이템·스킬 중 하나가 무작위로 들어온다(고르지 않음 — 게임 로그 LootState "dealt=1").
    /// Loot 은 나올 수 있는 것 중 지금 가장 도움 되는 것, LootValue 는 그 전투력.
    /// </summary>
    public CardInfo? Loot { get; init; }

    public double LootValue { get; init; }

    /// <summary>무작위로 나오는 전리품 하나의 기대 전투력(나쁜 것은 팔면 되므로 0으로).</summary>
    public double LootExpected { get; init; }

    /// <summary>Loot 이 나올 확률(상대가 가진 장수 ÷ 전체 장수).</summary>
    public double LootChance { get; init; }

    /// <summary>Loot 말고 나올 확률이 가장 높은 전리품(아이템 · 스킬, 확률이 같으면 전투력 큰 것). 없으면 null.</summary>
    public (CardInfo Card, double Value, double Chance)? NextLoot { get; init; }

    /// <summary>나올 수 있는 전리품 가짓수.</summary>
    public int LootKinds { get; init; }
}

public sealed class OwnedAdvice
{
    public required CardInfo Card { get; init; }

    /// <summary>목표 빌드 안에서의 역할(핵심/초반/…). 없으면 null.</summary>
    public string? RoleInTarget { get; init; }

    /// <summary>모든 빌드를 가능성으로 가중한 가치.</summary>
    public double Value { get; init; }

    /// <summary>팔아도 되는 카드: 추천 배치에도 안 들어가고 목표 빌드·유력 빌드에도 안 쓰인다.</summary>
    public bool SellCandidate { get; set; }

    /// <summary>팔아도 되는 이유(예: "목표 빌드에 안 쓰임 · 보드에 넣어도 전투력 −120").</summary>
    public string SellReason { get; set; } = "";

    /// <summary>보관 가치 − 팔아 받는 값(점수). 낮을수록 먼저 비운다. 보관함 아이템만.</summary>
    public double KeepMargin { get; set; }

    /// <summary>보관 가치(점수, 파는 값은 빼지 않음). 지킬 것은 무한대. 보관함 아이템만.</summary>
    public double KeepWorth { get; set; } = double.PositiveInfinity;

    /// <summary>추천 배치에서 빠지는 보드 아이템을 보관함 자리가 없을 때 팔아 버리는 값(점수). null 이면 팔지 않는다.</summary>
    public double? LeaveCost { get; set; }

    /// <summary>보관함에 있는지.</summary>
    public bool InStash { get; init; }
}

/// <summary>보드 배치 추천.</summary>
public sealed class PlacementPlan
{
    public static readonly PlacementPlan Empty = new();

    /// <summary>추천 보드(왼쪽 칸부터).</summary>
    public IReadOnlyList<PlacedCard> Board { get; init; } = Array.Empty<PlacedCard>();

    /// <summary>보드에서 보관함으로 내릴 아이템.</summary>
    public IReadOnlyList<CardInfo> ToStash { get; init; } = Array.Empty<CardInfo>();

    /// <summary>보관함에서 보드로 올릴 아이템.</summary>
    public IReadOnlyList<CardInfo> FromStash { get; init; } = Array.Empty<CardInfo>();

    /// <summary>올리거나 내리는 카드별 가이드 기준 이유.</summary>
    public IReadOnlyDictionary<CardInfo, string> Reasons { get; init; } = new Dictionary<CardInfo, string>();

    /// <summary>배치 이유(붙여 둘 쌍, 켜지는 시너지, 빈칸).</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    /// <summary>쓸 수 있는 보드 칸 수(레벨에 따라).</summary>
    public int Slots { get; init; } = 10;

    /// <summary>지금 보드의 30초 전투 시뮬레이션(시뮬레이터가 없으면 null).</summary>
    public BattleResult? Current { get; init; }

    /// <summary>지금 보드 아이템마다 빼면 줄어드는 전투력(이름 → 기여). 남을 강화하는 아이템(추 …)의 값도 보인다.</summary>
    public IReadOnlyDictionary<string, double> Contribution { get; init; } = new Dictionary<string, double>();

    /// <summary>아이템을 넣고 빼면 비슷한 날짜 상대들을 이길 확률이 오르는 만큼(0.05 = 5%p). 붙여 보지 않았거나 바꾸지 않으면 null.</summary>
    public double? WinGain { get; init; }

    /// <summary>추천 보드의 30초 전투 시뮬레이션.</summary>
    public BattleResult? Planned { get; init; }

    /// <summary>지금 보드가 이미 추천 배치와 같음.</summary>
    public bool Unchanged { get; init; }

    /// <summary>
    /// 옮기라고 보여 줄(자동 진행이 실행할) 배치인가: 전투력이 오르거나 이길 확률이 2%p 이상 오른다. 전투력만 보던 때는
    /// 이길 확률로 고른 배치(전투력은 조금 낮음)가 화면에도 안 나오고 실행도 안 돼, 4골드에 산 회오리가 보관함에만 있었다(12-25 48판 6일차).
    /// </summary>
    public bool WorthMoving => !Unchanged && Current is { } now && Planned is { } next && (next.Power - now.Power >= 0.5 || WinGain >= 0.02);
}

public sealed class PlacedCard
{
    public required CardInfo Card { get; init; }

    /// <summary>왼쪽 칸 번호(0~9).</summary>
    public int Socket { get; init; }

    /// <summary>차지하는 칸 수(소형 1, 중형 2, 대형 3).</summary>
    public int Width { get; init; }

    public bool FromStash { get; init; }

    /// <summary>보관함에서 오거나 자리가 바뀌는 아이템.</summary>
    public bool Moved { get; init; }

    /// <summary>목표 빌드에서의 역할. 없으면 null.</summary>
    public string? Role { get; init; }
}
/// <summary>오늘 나오면 좋은 아이템 하나: 이름(영어), 그림 키, 크기, 나올 만한 등급, 보드에 넣으면 오르는 전투력, 상점 한 번(4장)에 나올 확률.</summary>
public sealed record LikelyItem(string Name, string? ArtKey, string Size, string Tier, double Gain, double Chance);

/// <summary>
/// 리롤 평가: Expected = 리롤 뒤 새 묶음에서 남은 골드로 살 것의 기대 전투력 − 리롤 골드의 값, Current = 지금 보이는 것을 같은 셈으로 산 값.
/// Gain = Expected − Current. 양수면 리롤이 낫다.
/// </summary>
public sealed record RerollAdvice(int Cost, int? Left, double Expected, double Current)
{
    public double Gain => Expected - Current;

    /// <summary>목표 빌드 재료가 진열돼 있고, 사고도 리롤할 골드가 남는다: 리롤보다 먼저 산다.</summary>
    public bool BuyFirst { get; init; }

    /// <summary>리롤하면 나올 수 있는 것(볼 확률 순, 최대 8개).</summary>
    public IReadOnlyList<LikelyItem> Offers { get; init; } = Array.Empty<LikelyItem>();

    /// <summary>리롤하고 남는 골드.</summary>
    public int GoldAfter { get; init; }

    /// <summary>리롤 뒤 쓸 만한 것을 하나라도 살 수 있을 확률.</summary>
    public double BuyChance { get; init; }

    /// <summary>리롤 뒤 가장 좋은 것이 떠도 골드가 모자라 못 살 확률.</summary>
    public double MissChance { get; init; }

    /// <summary>리롤 후보 전체 수.</summary>
    public int PoolSize { get; init; }
}
