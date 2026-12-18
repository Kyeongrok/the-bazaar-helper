using System.Windows.Media;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;

namespace BazaarAdvisor.Forms.ViewModels;

// 화면에 그대로 바인딩하는 표시용 행들. 색은 문자열(#RRGGBB)로 두면 WPF가 Brush로 바꿔 준다(변환기 불필요).

/// <summary>빌드 순위 한 줄.</summary>
public sealed class BuildRow
{
    public BuildRow(BuildScore score, bool isTarget, CardPresenter presenter)
    {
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
        TypeText = TypeLabel(card.Type);
        TierText = presenter.Term(card.Tier);
        TierBrush = TierColor(card.Tier);
        EnchantText = presenter.Term(card.Enchantment);
        PriceText = card.BuyPrice is int price ? $"{price}G" : "";
        ScoreText = advice.Score.ToString("0.#");
        (VerdictText, VerdictBrush) = advice.Verdict switch
        {
            OptionVerdict.Best => ("추천", "#2EA043"),
            OptionVerdict.Good => ("좋음", "#0078D4"),
            OptionVerdict.Okay => ("보통", "#9E6A03"),
            _ => ("패스", "#3C3C3C"),
        };
        BuildText = advice.BestBuild is null ? "" : $"→ {advice.BestBuild}";
        ReasonsText = string.Join("\n", advice.Reasons);
        Warning = !advice.Affordable ? "골드 부족" : advice.IsGuess ? "이름으로 추정" : "";
        HasWarning = Warning.Length > 0;
        IsHighlighted = advice.Verdict == OptionVerdict.Best;
        BorderBrush = IsHighlighted ? "#2EA043" : "#3C3C3C";
        DbUrl = card.IsItem || card.IsSkill ? CardPresenter.DbUrl(card.DisplayName, card.Type) : "";
        HasDbUrl = DbUrl.Length > 0;
    }

    public string RankText { get; }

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
    public string ScoreText { get; }
    public string VerdictText { get; }
    public string VerdictBrush { get; }
    public string BuildText { get; }
    public string ReasonsText { get; }
    public string Warning { get; }
    public bool HasWarning { get; }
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
        RoleText = advice.SellCandidate ? "판매 후보" : advice.RoleInTarget ?? (advice.Value > 0 ? "다른 빌드용" : "");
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
}

/// <summary>배치 추천 보드의 한 칸(아이템 또는 빈칸). 폭은 칸 수 × SlotWidth.</summary>
public sealed class PlacedRow
{
    public const double SlotWidth = 60;

    public PlacedRow(PlacedCard placed, CardPresenter presenter)
    {
        var card = placed.Card;
        Name = presenter.Name(card.DisplayName);
        Image = presenter.Image(card.ArtKey, card.DisplayName);
        HasImage = Image is not null;
        Initial = HasImage || Name.Length == 0 ? "" : Name[..1];
        Width = placed.Width * SlotWidth - 4;
        BorderBrush = placed.FromStash ? "#2EA043" : placed.Moved ? "#0078D4" : OptionRow.TierColor(card.Tier);
        MarkText = placed.FromStash ? "▲ 보관함에서" : placed.Moved ? "↔ 자리 이동" : placed.Role ?? "";
        MarkBrush = placed.FromStash ? "#2EA043" : placed.Moved ? "#4FA3E0" : "#888888";
        DbUrl = CardPresenter.DbUrl(card.DisplayName, card.Type);
        ToolTip = $"{Name}\n{(placed.Role ?? "가이드에 없는 아이템")}";
    }

    private PlacedRow(int slots)
    {
        Name = "";
        Initial = "";
        Width = slots * SlotWidth - 4;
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
    public string BorderBrush { get; }
    public string MarkText { get; }
    public string MarkBrush { get; }
    public string DbUrl { get; }
    public string ToolTip { get; }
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
    public BattleRow(BattleRecord r, Func<string, string> name)
    {
        string Names(IEnumerable<BattleCard> cards) => string.Join(", ", cards.Select(c => name(c.Name ?? "?")));
        ResultText = r.Win ? "승" : "패";
        ResultBrush = r.Win ? "#4CAF50" : "#E57373";
        var who = r.Opponent is null
            ? "상대 정보 없음(플러그인 업데이트 필요)"
            : (string.IsNullOrEmpty(r.Opponent.Name) ? "" : r.Opponent.Name + " ") + $"({r.Opponent.Hero}" +
              (r.Opponent.HealthMax > 0 ? $", HP {r.Opponent.HealthMax}" : "") + ")";
        Title = $"{r.Day}일차 {r.Hour}시 · {who} · {r.Record}";
        TimeText = r.Time.ToString("MM-dd HH:mm");
        MineText = "내 보드: " + Names(r.Board);
        TheirsText = r.Opponent is null ? "" : "상대 보드: " + Names(r.Opponent.Board) +
                     (r.Opponent.Skills.Count > 0 ? " · 스킬: " + Names(r.Opponent.Skills) : "");
        PredictionText = r.Predicted is { } p ? $"30초 피해 예측: 나 {p.MyDamage30:0} / 상대 {p.TheirDamage30:0}" : "";
    }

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
