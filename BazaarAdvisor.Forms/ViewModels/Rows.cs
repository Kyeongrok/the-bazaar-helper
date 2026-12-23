using System.Windows.Media;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.ViewModels;

// 화면에 그대로 바인딩하는 표시용 행들. 색은 문자열(#RRGGBB)로 두면 WPF가 Brush로 바꿔 준다(변환기 불필요).

/// <summary>빌드 순위 한 줄.</summary>
public sealed class BuildRow
{
    /// <param name="owned">내가 가진 카드 이름(보드·보관함·스킬, 영어).</param>
    public BuildRow(BuildScore score, bool isTarget, CardPresenter presenter, IReadOnlyCollection<string>? owned = null)
    {
        // 빌드 카드(핵심 아이템 → 핵심 스킬 → 그 밖에 내가 가진 기여 카드)를 아이콘으로. 가진 것은 초록 테두리.
        var have = new HashSet<string>(score.Contributors, StringComparer.OrdinalIgnoreCase);
        if (owned is not null)
            have.UnionWith(owned);
        var names = score.Guide.Core.Select(n => (Name: n, Skill: false))
            .Concat(score.Guide.SkillsKey.Select(n => (Name: n, Skill: true)))
            .Concat(score.Contributors.Select(n => (Name: n, Skill: false)))
            .DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase);
        Cards = names.Select(x => new BuildCard(x.Name, have.Contains(x.Name), x.Skill, presenter)).ToList();
        Name = score.Guide.DisplayName;
        Percent = Math.Round(score.Probability * 100);
        PercentText = $"{Percent:0}%";
        CoreText = $"핵심 {score.CoreOwned}/{score.CoreTotal}";
        ContributorsText = score.Contributors.Count == 0
            ? "보유 카드 없음"
            : string.Join(", ", score.Contributors.Select(presenter.Name));
        IsTarget = isTarget;
        BarBrush = isTarget ? "#0078D4" : "#4A4A4A";
    }

    public string Name { get; }

    /// <summary>0~100 (ProgressBar 값).</summary>
    public double Percent { get; }

    public string PercentText { get; }
    public string CoreText { get; }
    public string ContributorsText { get; }
    public bool IsTarget { get; }
    public string BarBrush { get; }
    public IReadOnlyList<BuildCard> Cards { get; }
}

/// <summary>빌드 가능성 줄의 카드 아이콘 한 장. 가진 것은 초록 테두리, 없는 것은 흐리게.</summary>
public sealed class BuildCard
{
    public BuildCard(string english, bool owned, bool isSkill, CardPresenter presenter)
    {
        Name = presenter.Name(english);
        Image = presenter.Image(null, english);
        HasImage = Image is not null;
        Initial = HasImage || Name.Length == 0 ? "" : Name[..1];
        BorderBrush = owned ? "#2EA043" : "#4A4A4A";
        Opacity = owned ? 1.0 : 0.4;
        ToolTip = $"{Name}{(isSkill ? " (스킬)" : "")} — {(owned ? "보유" : "없음")}";
        DbUrl = CardPresenter.DbUrl(english, isSkill ? "Skill" : "Item");
    }

    public string Name { get; }
    public ImageSource? Image { get; }
    public bool HasImage { get; }
    public string Initial { get; }
    public string BorderBrush { get; init; }
    public double Opacity { get; }
    public string ToolTip { get; init; }
    public string DbUrl { get; }
}

/// <summary>현재 선택지 한 장.</summary>
public sealed class OptionRow
{
    /// <summary>마우스를 올리면 보일 자세한 내용.</summary>
    public string DetailsText { get; }
    public bool HasDetails { get; }

    /// <param name="effect">카드 설명(수치 채움) 여러 줄. 모르면 빈 문자열.</param>
    /// <param name="interaction">내 보드와 맞물리는 효과(예: 독 24회 → 피해 +480). 없으면 null.</param>
    public OptionRow(OptionAdvice advice, CardPresenter presenter, string effect = "", string? interaction = null)
    {
        EffectText = effect;
        HasEffect = effect.Length > 0;
        DetailsText = advice.Details;
        HasDetails = DetailsText.Length > 0;
        InteractionText = interaction ?? "";
        HasInteraction = InteractionText.Length > 0;
        var card = advice.Card;
        RankText = advice.Rank.ToString();
        Name = presenter.Name(card.DisplayName);
        SubName = presenter.SubName(card.DisplayName);
        Image = presenter.Image(card.ArtKey, card.DisplayName);
        HasImage = Image is not null;
        Initial = HasImage || Name.Length == 0 ? "" : Name[..1];
        // 스킬은 게임처럼 둥근 그림(사용자 "스킬 이름 대신 아이콘으로, 동그라미로 감싼").
        IsSkill = card.IsSkill;
        TileCorner = new System.Windows.CornerRadius(IsSkill ? 32 : 6);
        ShowSquareImage = HasImage && !IsSkill;
        ShowRoundImage = HasImage && IsSkill;
        TypeText = TypeLabel(card.Type);
        TierText = presenter.Term(card.Tier);
        TierBrush = TierColor(card.Tier);
        EnchantText = presenter.Term(card.Enchantment);
        PriceText = card.BuyPrice is int price ? $"{price}G" : "";
        // 소수점은 버린다(1 미만만 한 자리).
        ScoreText = Math.Abs(advice.Score) >= 1 ? advice.Score.ToString("N0") : advice.Score.ToString("0.#");
        (VerdictText, VerdictBrush) = advice.Verdict switch
        {
            OptionVerdict.Best => ("추천", "#2EA043"),
            OptionVerdict.Good => ("좋음", "#0078D4"),
            OptionVerdict.Okay => ("보통", "#9E6A03"),
            OptionVerdict.Low => ("낮음", "#4A4A4A"),
            _ => ("패스", "#3C3C3C"),
        };
        BuildText = advice.BestBuild is null ? "" : $"→ {advice.BestBuild}";
        ReasonsText = string.Join("\n", advice.Reasons);
        if (advice.Loot is { } loot)
        {
            LootImage = presenter.Image(loot.ArtKey, loot.DisplayName);
            LootName = presenter.Name(loot.DisplayName);
            LootInitial = LootImage is null && LootName.Length > 0 ? LootName[..1] : "";
            LootText = $"+{advice.LootValue:0} (나올 확률 {advice.LootChance:P0}, 기대 +{advice.LootExpected:0})";
            LootBrush = TierColor(loot.Tier);
            LootCorner = new System.Windows.CornerRadius(loot.IsSkill ? 14 : 3);
            HasLoot = true;
        }
        Warning = !advice.Affordable ? "골드 부족" : advice.IsGuess ? "이름으로 추정" : "";
        HasWarning = Warning.Length > 0;
        IsHighlighted = advice.Verdict == OptionVerdict.Best;
        BorderBrush = IsHighlighted ? "#2EA043" : "#3C3C3C";
        DbUrl = card.IsItem || card.IsSkill ? CardPresenter.DbUrl(card.DisplayName, card.Type) : "";
        HasDbUrl = DbUrl.Length > 0;
    }

    public string RankText { get; }
    public bool IsSkill { get; }
    public System.Windows.CornerRadius TileCorner { get; }
    public bool ShowSquareImage { get; }
    public bool ShowRoundImage { get; }
    public System.Windows.CornerRadius LootCorner { get; } = new(3);

    /// <summary>선택지가 하나뿐: 고를 수밖에 없으니 100%. 점수 대신 "100%", 이유 맨 앞에 한 줄.</summary>
    public void MarkOnlyChoice()
    {
        ScoreText = "100%";
        VerdictText = "추천";
        VerdictBrush = "#2EA043";
        ReasonsText = "선택지가 하나뿐 — 이것을 고를 수밖에 없음" + (ReasonsText is "" or "이름으로는 판단할 근거가 없음" ? "" : "\n" + ReasonsText);
        Warning = "";
        HasWarning = false;
    }

    /// <summary>이기면 고를 전리품(아이콘 · 이름 · 전투력). 마우스를 올리면 LootToolTip.</summary>
    public bool HasLoot { get; }
    public ImageSource? LootImage { get; }
    public string LootName { get; } = "";
    public string LootInitial { get; } = "";
    public string LootText { get; } = "";
    public string LootBrush { get; } = "#3C3C3C";
    public string? LootToolTip { get; set; }

    /// <summary>카드가 실제로 하는 일(게임 설명 문장, 이 티어의 수치).</summary>
    public string EffectText { get; }
    public bool HasEffect { get; }

    /// <summary>내 보드와 맞물려 커지는 효과.</summary>
    public string InteractionText { get; }
    public bool HasInteraction { get; }

    public string Name { get; }

    /// <summary>번역됐을 때 영어 원문(작게).</summary>
    public string SubName { get; }

    public ImageSource? Image { get; }
    public bool HasImage { get; }

    /// <summary>그림이 아직 없을 때 자리에 보여 줄 첫 글자.</summary>
    public string Initial { get; }

    public string TypeText { get; }
    public string TierText { get; }
    public string TierBrush { get; }
    public string EnchantText { get; }
    public string PriceText { get; }
    public string ScoreText { get; private set; }
    public string VerdictText { get; private set; }
    public string VerdictBrush { get; private set; }
    public string BuildText { get; }
    public string ReasonsText { get; private set; }
    public string Warning { get; private set; }
    public bool HasWarning { get; private set; }
    public bool IsHighlighted { get; }
    public string BorderBrush { get; }
    public string DbUrl { get; }
    public bool HasDbUrl { get; }

    internal static string TypeLabel(string? type) => type switch
    {
        "Item" => "아이템",
        "Skill" => "스킬",
        "CombatEncounter" => "전투",
        "PvpEncounter" => "PvP",
        "EventEncounter" => "이벤트/상인",
        "PedestalEncounter" => "페데스탈",
        "EncounterStep" => "선택지",
        _ => type ?? "",
    };

    internal static string TierColor(string? tier) => tier switch
    {
        "Bronze" => "#A0673A",
        "Silver" => "#9DA5AE",
        "Gold" => "#D4A017",
        "Diamond" => "#4FC3F7",
        "Legendary" => "#C77DFF",
        _ => "#666666",
    };
}

/// <summary>보유 중인 카드 한 장.</summary>
public sealed class OwnedRow
{
    public OwnedRow(OwnedAdvice advice, CardPresenter presenter)
    {
        var card = advice.Card;
        Name = presenter.Name(card.DisplayName);
        Image = presenter.Image(card.ArtKey, card.DisplayName);
        HasImage = Image is not null;
        WhereText = card.IsSkill ? "스킬" : card.Section == "Stash" ? presenter.Term("Stash") : "보드";
        TierBrush = OptionRow.TierColor(card.Tier);
        RoleText = advice.SellCandidate ? "팔아도 됨" : advice.RoleInTarget ?? (advice.Value > 0 ? "다른 빌드용" : "");
        ToolTip = advice.SellCandidate ? $"{Name}: 팔아도 됨\n{advice.SellReason}"
            : advice.SellReason.Length > 0 ? $"{Name}: 남기기\n{advice.SellReason}\n클릭하면 bazaardb.gg에서 보기" : "클릭하면 bazaardb.gg에서 보기";
        RoleBrush = advice.SellCandidate ? "#F47067" : advice.RoleInTarget is null ? "#777777" : "#2EA043";
        DbUrl = CardPresenter.DbUrl(card.DisplayName, card.Type);
    }

    public string Name { get; }
    public ImageSource? Image { get; }
    public bool HasImage { get; }
    public string WhereText { get; }
    public string TierBrush { get; }
    public string RoleText { get; }
    public string RoleBrush { get; }
    public string DbUrl { get; }
    public string ToolTip { get; }
}

/// <summary>칸 크기(고정)와 칸 안 그림 크기(설정에서 1칸 · 2칸 · 3칸마다 가로 · 세로).</summary>
public static class CardTiles
{
    private static readonly double[] TileWidths = { 76, 160, 244 };
    private const double TileHeight = 160;

    public static double[] ImageWidths { get; set; } = { 72, 156, 240 };
    public static double[] ImageHeights { get; set; } = { 156, 156, 156 };
    public static double[] ImageZooms { get; set; } = { 100, 100, 100 };
    public static double[] ImageOffsetsX { get; set; } = { 0, 0, 0 };
    public static double[] ImageOffsetsY { get; set; } = { 0, 0, 0 };

    public static double OffsetX(int slots) => ImageOffsetsX[Math.Clamp(slots, 1, 3) - 1];
    public static double OffsetY(int slots) => ImageOffsetsY[Math.Clamp(slots, 1, 3) - 1];

    public static double ImageScale(int slots) => ImageZooms[Math.Clamp(slots, 1, 3) - 1] / 100.0;

    public static double Width(int slots) => TileWidths[Math.Clamp(slots, 1, 3) - 1];
    public static double Height(int slots) => TileHeight;
    public static double ImageWidth(int slots) => ImageWidths[Math.Clamp(slots, 1, 3) - 1];
    public static double ImageHeight(int slots) => ImageHeights[Math.Clamp(slots, 1, 3) - 1];
}

/// <summary>배치 추천 보드의 한 칸(아이템 또는 빈칸). 크기는 CardTiles(설정).</summary>
public sealed class PlacedRow
{
    public const double SlotWidth = 60;

    /// <param name="description">마우스 오버에 보일 카드 설명(이름 · 등급 · 효과). 역할 표시는 아래에 붙인다.</param>
    public PlacedRow(PlacedCard placed, CardPresenter presenter, string? description = null)
    {
        var card = placed.Card;
        Name = presenter.Name(card.DisplayName);
        Image = presenter.Image(card.ArtKey, card.DisplayName);
        HasImage = Image is not null;
        Initial = HasImage || Name.Length == 0 ? "" : Name[..1];
        Width = CardTiles.Width(placed.Width);
        Height = CardTiles.Height(placed.Width);
        ImageWidth = CardTiles.ImageWidth(placed.Width);
        ImageHeight = CardTiles.ImageHeight(placed.Width);
        ImageScale = CardTiles.ImageScale(placed.Width);
        ImageOffsetX = CardTiles.OffsetX(placed.Width);
        ImageOffsetY = CardTiles.OffsetY(placed.Width);
        BorderBrush = placed.FromStash ? "#2EA043" : placed.Moved ? "#0078D4" : OptionRow.TierColor(card.Tier);
        MarkText = placed.FromStash ? "▲ 보관함에서" : placed.Moved ? "↔ 자리 이동" : placed.Role ?? "";
        MarkBrush = placed.FromStash ? "#2EA043" : placed.Moved ? "#4FA3E0" : "#888888";
        DbUrl = CardPresenter.DbUrl(card.DisplayName, card.Type);
        var mark = MarkText.Length > 0 ? MarkText : "가이드에 없는 아이템";
        ToolTip = $"{description ?? Name}\n— {mark}";
        // 역할은 그림 위 작은 점으로(핵심 금색 · 초반/중반 하늘색 · 필러 회색 · 보관함 초록 · 이동 파랑). 이름은 마우스 오버.
        HasMark = MarkText.Length > 0;
        DotBrush = placed.FromStash ? "#2EA043" : placed.Moved ? "#4FA3E0" : (placed.Role ?? "") switch
        {
            var r when r.Contains("핵심") => "#E3B341",
            var r when r.Contains("필러") => "#8B949E",
            var r when r.Length > 0 => "#58A6FF",
            _ => "#8B949E",
        };
    }

    public bool HasMark { get; }
    public string DotBrush { get; } = "#8B949E";

    private PlacedRow(int slots)
    {
        Name = "";
        Initial = "";
        Width = slots * (CardTiles.Width(1) + 4) - 4;
        Height = CardTiles.Height(1);
        BorderBrush = "#333333";
        MarkText = "";
        MarkBrush = "#888888";
        DbUrl = "";
        ToolTip = "빈칸";
        IsEmpty = true;
    }

    public static PlacedRow Empty(int slots) => new(slots);

    public string Name { get; }
    public ImageSource? Image { get; }
    public bool HasImage { get; }
    public string Initial { get; }
    public double Width { get; }
    public double Height { get; }
    public double ImageWidth { get; }
    public double ImageHeight { get; }
    public double ImageScale { get; } = 1;
    public double ImageOffsetX { get; }
    public double ImageOffsetY { get; }

    /// <summary>
    /// 그림 왼쪽 위 = 칸 가운데 − 그림 크기의 반 + 사용자 이동. 그림은 크기 0 Canvas(칸 가운데)에 놓여
    /// 칸보다 커도 레이아웃이 오른쪽을 잘라 내지 않고, 바깥 칸 테두리에서만 잘린다.
    /// </summary>
    public double ImageShiftX => ImageOffsetX - ImageWidth / 2;

    public double ImageShiftY => ImageOffsetY - ImageHeight / 2;
    public string BorderBrush { get; }
    public string MarkText { get; }
    public string MarkBrush { get; }
    public string DbUrl { get; }
    public string ToolTip { get; init; }
    public bool IsEmpty { get; }
}

/// <summary>배치 추천에서 올리거나 내리는 카드 한 줄.</summary>
public sealed class MoveRow
{
    public MoveRow(bool up, string name, string stats, string reason)
    {
        Arrow = up ? "▲ 올리기" : "▼ 내리기";
        Brush = up ? "#2EA043" : "#F47067";
        Name = name;
        Stats = stats;
        HasStats = stats.Length > 0;
        Reason = reason;
    }

    public string Arrow { get; }
    public string Brush { get; }
    public string Name { get; }
    public string Stats { get; }
    public bool HasStats { get; }
    public string Reason { get; }
}

/// <summary>가이드 화면의 카드 한 장(그림 + 이름).</summary>
public sealed class GuideItem
{
    public GuideItem(string english, CardPresenter presenter, bool isSkill = false)
    {
        Name = presenter.Name(english);
        SubName = presenter.SubName(english);
        Image = presenter.Image(null, english);
        HasImage = Image is not null;
        Initial = HasImage || Name.Length == 0 ? "" : Name[..1];
        DbUrl = CardPresenter.DbUrl(english, isSkill ? "Skill" : "Item");
    }

    public string Name { get; }
    public string SubName { get; }
    public ImageSource? Image { get; }
    public bool HasImage { get; }
    public string Initial { get; }
    public string DbUrl { get; }
}

/// <summary>가이드 화면의 한 항목. 카드 목록(Items)이거나 글(Body)이다.</summary>
public sealed record GuideSection(string Title, IReadOnlyList<GuideItem> Items, string Body)
{
    public bool HasItems => Items.Count > 0;
    public bool HasBody => Body.Length > 0;
}

/// <summary>전투 기록 한 줄.</summary>
public sealed class BattleRow
{
    public BattleRow(BattleRecord r, Func<string, string> name, CardPresenter? presenter = null)
    {
        Record = r;
        string Names(IEnumerable<BattleCard> cards) => string.Join(", ", cards.Select(c => name(c.Name ?? "?")));
        ResultText = r.Win ? "승" : "패";
        ResultBrush = r.Win ? "#4CAF50" : "#E57373";
        var who = r.Opponent is null
            ? "상대 정보 없음(플러그인 업데이트 필요)"
            : (string.IsNullOrEmpty(r.Opponent.Name) ? "" : r.Opponent.Name + " ") + $"({r.Opponent.Hero}" +
              (r.Opponent.HealthMax > 0 ? $", HP {r.Opponent.HealthMax}" : "") + ")";
        var predicted = r.Predicted?.Win is { } pw
            ? $" · 예측 {(pw ? "이김" : "짐")}{(pw == r.Win ? "" : " ✗")}"
            : "";
        Title = r.Kind == "npc"
            ? $"{r.Day}일차 {r.Hour}시 · NPC {who}{predicted}"
            : $"{r.Day}일차 {r.Hour}시 · {who} · {r.Record}{predicted}";
        TimeText = r.Time.ToString("MM-dd HH:mm");
        MineText = (r.Recovered ? "내 보드(앱이 꺼져 있던 동안의 전투 · 그 뒤 보드): " : "내 보드: ") + Names(r.Board);
        // 상대 스킬은 이름 대신 둥근 아이콘(사용자 "스킬 이름 대신 아이콘으로, 동그라미로 감싼").
        OpponentSkillIcons = presenter is null || r.Opponent is null
            ? Array.Empty<BuildCard>()
            : r.Opponent.Skills.Select(k => new BuildCard(k.Name ?? "?", true, true, presenter)
            {
                BorderBrush = OptionRow.TierColor(k.Tier),
                ToolTip = name(k.Name ?? "?"),
            }).ToList();
        HasOpponentSkillIcons = OpponentSkillIcons.Count > 0;
        TheirsText = r.Opponent is null ? "" : "상대 보드: " + Names(r.Opponent.Board) +
                     (r.Opponent.Skills.Count > 0 && !HasOpponentSkillIcons ? " · 스킬: " + Names(r.Opponent.Skills) : "");
        PredictionText = r.Predicted is { } p ? $"30초 피해 예측: 나 {p.MyDamage30:0} / 상대 {p.TheirDamage30:0}" : "";
        if (r.Actual is { Seconds: > 0 } a)
        {
            // 실제(서버 계산)와 예측(30초 → 실제 걸린 시간으로 환산)을 카드별로 나란히.
            var scale = Math.Min(a.Seconds, 120) / 30.0;
            var mine = a.Cards.Where(c => c.Mine && (c.Damage > 0 || c.Uses > 0)).OrderByDescending(c => c.Damage).Take(6)
                .Select(c =>
                {
                    var predicted = r.Predicted?.MyByCard is { } by && c.Name is not null && by.TryGetValue(c.Name, out var v)
                        ? $" · 예측 {v * scale:0}" : "";
                    return $"{name(c.Name ?? "?")} {c.Damage}({c.Uses}회){predicted}";
                });
            var mineTotal = a.Cards.Where(c => c.Mine).Sum(c => c.Damage);
            var theirTotal = a.Cards.Where(c => !c.Mine).Sum(c => c.Damage);
            ActualText = $"실제 {a.Seconds:0.#}초: 내 피해 {mineTotal}" +
                         (r.Predicted is { } pr ? $"(예측 {pr.MyDamage30 * scale:0})" : "") +
                         $" / 상대 {theirTotal}\n" + string.Join(", ", mine);
        }
    }

    /// <summary>원래 기록(누르면 다시 보기 창).</summary>
    public BattleRecord Record { get; }
    public IReadOnlyList<BuildCard> OpponentSkillIcons { get; }
    public bool HasOpponentSkillIcons { get; }

    public string ActualText { get; } = "";
    public bool HasActual => ActualText.Length > 0;

    public string ResultText { get; }
    public string ResultBrush { get; }
    public string Title { get; }
    public string TimeText { get; }
    public string MineText { get; }
    public string TheirsText { get; }
    public string PredictionText { get; }
    public bool HasTheirs => TheirsText.Length > 0;
    public bool HasPrediction => PredictionText.Length > 0;
}

/// <summary>문장 한 조각. 카드 이름이면 그림·주소를 함께 가진다.</summary>
public sealed class TextSegment
{
    public TextSegment(string text, string? english, CardPresenter presenter)
    {
        Text = text;
        IsCard = english is not null;
        if (english is not null)
        {
            Image = presenter.Image(null, english);
            DbUrl = CardPresenter.DbUrl(english, "Item");
        }
    }

    public string Text { get; }
    public bool IsCard { get; }
    public ImageSource? Image { get; }
    public string DbUrl { get; } = "";
}

/// <summary>가이드 팁 한 줄(카드 이름은 색 · 그림 툴팁).</summary>
public sealed class TipRow
{
    public TipRow(string tip, IEnumerable<string> cardNames, CardPresenter presenter)
    {
        Segments = new[] { new TextSegment("• ", null, presenter) }
            .Concat(presenter.Segments(tip, cardNames).Select(x => new TextSegment(x.Text, x.English, presenter)))
            .ToList();
    }

    public IReadOnlyList<TextSegment> Segments { get; }
}
