using System.Text.Json.Serialization;

namespace BazaarAdvisor.Main.Models;

/// <summary>
/// 영웅 한 명의 빌드 가이드 모음(Data/&lt;hero&gt;_builds.json).
/// Mobalytics의 Kripparrian 빌드 가이드를 아이템/스킬/시너지 목록으로 옮긴 것이며, 점수 룰의 근거가 된다.
/// </summary>
public sealed class BuildCatalog
{
    [JsonPropertyName("hero")] public string Hero { get; set; } = "";
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("weights")] public RoleWeights Weights { get; set; } = new();

    /// <summary>옛 이름이나 다른 표기 → 가이드에서 쓰는 이름 (예: Fossilized Femur → Magnus' Femur).</summary>
    [JsonPropertyName("aliases")] public Dictionary<string, string> Aliases { get; set; } = new();

    [JsonPropertyName("builds")] public List<BuildGuide> Builds { get; set; } = new();

    /// <summary>가이드가 없는 영웅용: 빈 빌드 하나(가산점 없이 전투력 · 시뮬만으로 추천).</summary>
    public static BuildCatalog Empty(string hero) => new()
    {
        Hero = hero,
        Source = Lang.T("가이드 없음 — 전투력으로만"),
        Builds = { new BuildGuide { Id = "none", Name = Lang.T("(가이드 없음)"), NameKo = Lang.T("(가이드 없음)") } },
    };
}

/// <summary>가이드 안에서 아이템/스킬이 맡는 역할별 기본 점수.</summary>
public sealed class RoleWeights
{
    [JsonPropertyName("core")] public double Core { get; set; } = 10;
    [JsonPropertyName("early")] public double Early { get; set; } = 6;
    [JsonPropertyName("mid")] public double Mid { get; set; } = 6;
    [JsonPropertyName("late")] public double Late { get; set; } = 7;
    [JsonPropertyName("support")] public double Support { get; set; } = 4;
    [JsonPropertyName("filler")] public double Filler { get; set; } = 2;
    [JsonPropertyName("skill_key")] public double SkillKey { get; set; } = 8;
    [JsonPropertyName("skill_ok")] public double SkillOk { get; set; } = 4;
    [JsonPropertyName("synergy")] public double Synergy { get; set; } = 5;
}

public sealed class BuildGuide
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    /// <summary>화면에 보여 줄 한글 이름(없으면 Name).</summary>
    [JsonPropertyName("name_ko")] public string? NameKo { get; set; }

    /// <summary>빌드 점수에 곱하는 믿음(마지막에 진 내 덱은 1보다 작다).</summary>
    [JsonIgnore] public double Trust { get; set; } = 1;

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(NameKo) || !Lang.IsKorean && Name.Length > 0 ? Name : NameKo!;
    [JsonPropertyName("url")] public string? Url { get; set; }

    /// <summary>가이드가 권하는 "이 날까지는 빌드에 들어가라" 기준. 지나면 목표 빌드 쪽으로 추천을 더 몰아 준다.</summary>
    [JsonPropertyName("commit_by_day")] public int CommitByDay { get; set; } = 7;

    [JsonPropertyName("core")] public List<string> Core { get; set; } = new();
    /// <summary>잡으면 이 빌드로 가는 카드(물약 증류소 → 물약). 다른 핵심 한 장보다 훨씬 크게 친다.</summary>
    [JsonPropertyName("anchor")] public List<string> Anchor { get; set; } = new();
    [JsonPropertyName("early")] public List<string> Early { get; set; } = new();
    [JsonPropertyName("mid")] public List<string> Mid { get; set; } = new();
    [JsonPropertyName("late")] public List<string> Late { get; set; } = new();
    [JsonPropertyName("support")] public List<string> Support { get; set; } = new();
    [JsonPropertyName("filler")] public List<string> Filler { get; set; } = new();
    [JsonPropertyName("skills_key")] public List<string> SkillsKey { get; set; } = new();
    [JsonPropertyName("skills_ok")] public List<string> SkillsOk { get; set; } = new();

    /// <summary>함께 있으면 강해지는 두 카드 쌍.</summary>
    [JsonPropertyName("synergies")] public List<List<string>> Synergies { get; set; } = new();

    /// <summary>아이템 이름 → 가이드가 권하는 인챈트. "*"는 모든 아이템.</summary>
    [JsonPropertyName("enchants")] public Dictionary<string, List<string>> Enchants { get; set; } = new();

    /// <summary>티어 업그레이드를 서둘러야 하는 아이템.</summary>
    [JsonPropertyName("upgrade_priority")] public List<string> UpgradePriority { get; set; } = new();

    /// <summary>보드에서 서로 붙여 둬야 하는 쌍.</summary>
    [JsonPropertyName("adjacent")] public List<List<string>> Adjacent { get; set; } = new();

    [JsonPropertyName("tips")] public List<string> Tips { get; set; } = new();

    /// <summary>화면 언어로 바꾼 팁. 내 보드 · 상대 보드에서 자동 저장한 빌드의 팁은 한국어 문장으로 저장돼 있어 다른 언어에서는 이름(날짜 포함)으로 갈음한다.</summary>
    [JsonIgnore] public IEnumerable<string> ShownTips => Lang.IsKorean ? Tips
        : Id.StartsWith("won-", StringComparison.Ordinal) || Id.StartsWith("mine-", StringComparison.Ordinal) || Id.StartsWith("beat-", StringComparison.Ordinal)
            ? new[] { $"{Name} — " + Lang.T("전투 기록에서 자동 저장(아이템 순서 = 그때 배치).") }
            : Tips.Select(Lang.T);

    /// <summary>상인/이벤트 이름에 이 단어가 있으면 이 빌드와 관련 있다고 본다(이름 기준 추정).</summary>
    [JsonPropertyName("keywords")] public List<string> Keywords { get; set; } = new();
}
