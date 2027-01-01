using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>선택지 화면 한 번(offers.jsonl 한 줄): 같이 나온 것 전부 · 그때 내가 가진 것 · 추천 점수 · 실제로 고른 것.</summary>
public sealed class OfferRecord
{
    [JsonPropertyName("time")] public DateTime Time { get; set; }

    /// <summary>같은 런끼리 묶는 이름(그 런의 첫 선택지 시각).</summary>
    [JsonPropertyName("run")] public string Run { get; set; } = "";
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("day")] public int Day { get; set; }
    [JsonPropertyName("hour")] public int Hour { get; set; }
    [JsonPropertyName("wins")] public int Wins { get; set; }
    [JsonPropertyName("losses")] public int Losses { get; set; }
    [JsonPropertyName("level")] public int Level { get; set; }
    [JsonPropertyName("gold")] public int Gold { get; set; }

    /// <summary>게임 단계(Choice · Encounter · LevelUp · Loot · Pedestal …).</summary>
    [JsonPropertyName("state")] public string? State { get; set; }

    /// <summary>어디서 나왔나(상인 · 이벤트 카드 id 와 이름).</summary>
    [JsonPropertyName("encounterId")] public string? EncounterId { get; set; }
    [JsonPropertyName("encounter")] public string? Encounter { get; set; }

    [JsonPropertyName("free")] public bool Free { get; set; }
    [JsonPropertyName("canExit")] public bool CanExit { get; set; }
    [JsonPropertyName("rerollCost")] public int? RerollCost { get; set; }
    [JsonPropertyName("rerollsLeft")] public int? RerollsLeft { get; set; }

    /// <summary>같은 자리에서 몇 번째 리롤로 나온 묶음인지(0 = 처음).</summary>
    [JsonPropertyName("reroll")] public int Reroll { get; set; }

    /// <summary>앱을 껐다 켜서 앞줄과 같은 화면이 다시 적힌 것(확률을 셀 때 뺀다).</summary>
    [JsonPropertyName("resumed")] public bool Resumed { get; set; }

    /// <summary>리롤이 지금 것보다 나은 정도(전투력, 앱의 평가). 계산 안 했으면 null.</summary>
    [JsonPropertyName("rerollGain")] public double? RerollGain { get; set; }

    /// <summary>그때 보드의 승률(과거 상대들과 붙여 본 평균, 0~1).</summary>
    [JsonPropertyName("win")] public double? Win { get; set; }

    /// <summary>그때 어림한 10승 확률과 폭, 계산식 번호 · 1로 버티기가 남았는지(나중에 실제 결과와 견줘 가중치를 다시 맞춘다).</summary>
    [JsonPropertyName("tenWin")] public double? TenWin { get; set; }
    [JsonPropertyName("tenWinLow")] public double? TenWinLow { get; set; }
    [JsonPropertyName("tenWinHigh")] public double? TenWinHigh { get; set; }
    [JsonPropertyName("tenWinModel")] public int? TenWinModel { get; set; }
    [JsonPropertyName("lastStand")] public bool? LastStand { get; set; }

    /// <summary>그때의 계획: 목표 빌드 상위 3개(id · 가능성 · 가진 핵심/전체). 나중에 계획이 맞았는지 되돌려 본다.</summary>
    [JsonPropertyName("plan")] public List<PlanEntry>? Plan { get; set; }

    /// <summary>내 능력치 전부(프레스티지 · 최대 체력 · 수입 · 재생 …, 0 은 뺀다).</summary>
    [JsonPropertyName("attributes")] public Dictionary<string, int>? Attributes { get; set; }

    [JsonPropertyName("cards")] public List<OfferedCard> Cards { get; set; } = new();
    [JsonPropertyName("board")] public List<OwnedCard> Board { get; set; } = new();
    [JsonPropertyName("stash")] public List<OwnedCard> Stash { get; set; } = new();
    [JsonPropertyName("skills")] public List<OwnedCard> Skills { get; set; } = new();

    /// <summary>이 화면이 끝날 때 자동 진행 중이었는지(모르면 null). 아무것도 안 사고 나간 것이 누구 선택인지 본다.</summary>
    [JsonPropertyName("auto")] public bool? Auto { get; set; }

    /// <summary>화면이 끝난 까닭: next(다음 선택지) · reroll · combat · runEnd · appExit.</summary>
    [JsonPropertyName("end")] public string End { get; set; } = "";
}

public sealed class OfferedCard
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("templateId")] public string? TemplateId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("tier")] public string? Tier { get; set; }
    [JsonPropertyName("size")] public string? Size { get; set; }
    [JsonPropertyName("enchantment")] public string? Enchantment { get; set; }
    [JsonPropertyName("price")] public int? Price { get; set; }
    [JsonPropertyName("heroes")] public List<string>? Heroes { get; set; }
    [JsonPropertyName("tags")] public List<string>? Tags { get; set; }

    /// <summary>그때 수치(0 은 뺀다).</summary>
    [JsonPropertyName("attributes")] public Dictionary<string, int>? Attributes { get; set; }

    [JsonPropertyName("score")] public double? Score { get; set; }
    [JsonPropertyName("rank")] public int? Rank { get; set; }
    [JsonPropertyName("verdict")] public string? Verdict { get; set; }
    [JsonPropertyName("powerGain")] public double? PowerGain { get; set; }

    /// <summary>골랐을 때의 승률(0~1).</summary>
    [JsonPropertyName("win")] public double? Win { get; set; }

    /// <summary>골랐을 때의 10승 확률(0~1).</summary>
    [JsonPropertyName("tenWin")] public double? TenWin { get; set; }

    /// <summary>고른 차례(1부터). 안 골랐으면 null.</summary>
    [JsonPropertyName("picked")] public int? Picked { get; set; }

    /// <summary>누가 골랐나: manual(직접) · key(추천 1번 키) · auto(자동 진행). 옛 플러그인이면 null.</summary>
    [JsonPropertyName("by")] public string? PickedBy { get; set; }

    /// <summary>같은 카드인지 보는 열쇠. id 가 없으면(옛 플러그인) 카드 종류 · 등급.</summary>
    internal static string KeyOf(CardInfo c) => c.Id ?? $"{c.TemplateId}/{c.Tier}";

    internal string Key => Id ?? $"{TemplateId}/{Tier}";

    internal static OfferedCard Of(CardInfo c)
    {
        var values = c.Attributes.Where(a => a.Value != 0).ToDictionary(a => a.Key, a => a.Value);
        return new OfferedCard
        {
            Id = c.Id, TemplateId = c.TemplateId, Name = c.DisplayName, Type = c.Type, Tier = c.Tier, Size = c.Size,
            Enchantment = c.Enchantment, Price = c.BuyPrice,
            Heroes = c.Heroes.Count > 0 ? new List<string>(c.Heroes) : null,
            Tags = c.Tags.Count > 0 ? new List<string>(c.Tags) : null,
            Attributes = values.Count > 0 ? values : null,
        };
    }
}

/// <summary>선택지가 떴을 때 내가 가진 카드(가진 것이 나올 확률에 영향을 주는지 볼 때 쓴다).</summary>
public sealed class OwnedCard
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("templateId")] public string? TemplateId { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("tier")] public string? Tier { get; set; }
    [JsonPropertyName("enchantment")] public string? Enchantment { get; set; }
    [JsonPropertyName("tags")] public List<string>? Tags { get; set; }

    internal static OwnedCard Of(CardInfo c) => new()
    {
        Id = c.Id, TemplateId = c.TemplateId, Name = c.DisplayName, Tier = c.Tier, Enchantment = c.Enchantment,
        Tags = c.Tags.Count > 0 ? new List<string>(c.Tags) : null,
    };
}

/// <summary>
/// 서버가 준 선택지(아이템 · 스킬 · 이벤트 · 상인 · 전투)를 화면마다 한 줄로 offers.jsonl 에 남긴다
/// (사용자 "다 기록에 남기게 해"). 일차 · 시간별로 무엇이 나오는지, 가진 카드가 영향을 주는지, 추천을 따랐는지 보려고.
/// 화면이 끝날 때 적으므로 고른 것까지 한 줄에 들어간다. choices.jsonl(패배 회고용)은 그대로 따로 쌓인다.
/// </summary>
public sealed class ChoiceLog : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _path;
    private readonly ICardDatabase? _cards;
    private readonly object _gate = new();

    private OfferRecord? _open;
    private Dictionary<string, string> _ownedAtOpen = new();
    private int _goldBefore;
    private HashSet<string> _shownBefore = new();
    private string? _run;
    private string? _hero;
    private int _day;

    /// <summary>앱을 켜기 전 마지막 줄: 같은 런 · 같은 화면이 이어지는지 본다. 한 번 쓰고 비운다.</summary>
    private OfferRecord? _previous;

    public ChoiceLog(ICardDatabase cards)
        : this(Path.Combine(GamePaths.AdvisorData, "offers.jsonl"), cards)
    {
    }

    public ChoiceLog(string path, ICardDatabase? cards)
    {
        _path = path;
        _cards = cards;
        _previous = ReadLast();
    }

    /// <summary>런이 끝나 마지막 화면까지 적었을 때.</summary>
    public event Action? RunEnded;

    public string FilePath => _path;

    public void Observe(GameSnapshot s)
    {
        lock (_gate)
        {
            if (!s.InRun)
            {
                Close("runEnd");
                _run = null;
                _previous = null;
                return;
            }
            // 전투 중 카드 수치 · 등급은 전투 효과로 바뀌므로 고른 것 판정에는 전투 조우를 골랐는지만 본다.
            if (_run is not null && (s.Hero != _hero || s.Day < _day))
            {
                if (s.Selection.Count == 0)
                    return;     // 런 사이 잠깐 오는 빈 상태(영웅 Common, 1일차).
                Close("runEnd");
                _run = null;
            }
            if (_open is not null)
                FindPicks(s);
            if (s.InCombat)
            {
                Close("combat");
                return;
            }
            if (s.Selection.Count == 0)
                return;

            var keys = s.Selection.Select(OfferedCard.KeyOf).ToHashSet();
            if (_open is { } open)
            {
                var known = open.Cards.Select(c => c.Key).ToHashSet();
                var sameplace = SamePlace(open, s);
                if (keys.IsSubsetOf(known) && (sameplace || s.Selection.All(c => c.Id is not null)))
                {
                    Remember(s, keys);
                    return;
                }
                // 카드가 한 장씩 늦게 들어오는 때: 아직 고른 것이 없고 앞의 것이 다 그대로면 같은 화면이 채워지는 중이다.
                if (sameplace && known.IsSubsetOf(keys) && open.Cards.All(c => c.Picked is null) && s.RerollsRemaining == open.RerollsLeft)
                {
                    open.Cards.AddRange(s.Selection.Where(c => !known.Contains(OfferedCard.KeyOf(c))).Select(OfferedCard.Of));
                    Remember(s, keys);
                    return;
                }
                var rerolled = sameplace && open.RerollsLeft is { } before && s.RerollsRemaining is { } left && left < before;
                Close(rerolled ? "reroll" : "next");
                Open(s, rerolled ? open.Reroll + 1 : 0);
            }
            else
                Open(s, 0);
            Remember(s, keys);
        }
    }

    /// <summary>추천 계산이 끝나면 지금 화면의 카드에 점수를 붙인다(계산 전에 골랐으면 점수 없이 남는다).</summary>
    public void Score(AdvisorResult result)
    {
        lock (_gate)
        {
            if (_open is not { } open)
                return;
            var byKey = new Dictionary<string, OptionAdvice>();
            foreach (var o in result.Options)
                byKey.TryAdd(OfferedCard.KeyOf(o.Card), o);
            // 하나라도 산 뒤의 순위는 남은 것끼리의 순위라 처음 것을 덮지 않는다.
            var whole = open.Cards.All(c => c.Picked is null && byKey.ContainsKey(c.Key));
            var any = false;
            foreach (var c in open.Cards)
            {
                if (!byKey.TryGetValue(c.Key, out var o))
                    continue;
                any = true;
                if (whole || c.Win is null)
                {
                    c.Win = o.WinChance is { } w ? Math.Round(w, 3) : c.Win;
                    c.TenWin = o.TenWinChance is { } t ? Math.Round(t, 3) : c.TenWin;
                }
                if (!whole && c.Score is not null)
                    continue;
                c.Score = Round(o.Score);
                c.Rank = o.Rank;
                c.Verdict = o.Verdict.ToString();
                c.PowerGain = Round(o.PowerGain ?? o.PredictedRaw);
            }
            if (any && (whole || open.Win is null) && result.WinNow is { } now)
                open.Win = Math.Round(now, 3);
            if (any && (whole || open.TenWin is null) && result.TenWin is { } ten)
            {
                open.TenWin = Math.Round(ten.Chance, 3);
                open.TenWinLow = Math.Round(ten.Low, 3);
                open.TenWinHigh = Math.Round(ten.High, 3);
                open.TenWinModel = TenWin.Model;
                open.LastStand = ten.LastStand;
            }
            if (any && (whole || open.Plan is null))
                open.Plan = result.Builds.Take(3).Select(b => new PlanEntry(b.Guide.Id, Math.Round(b.Probability, 3), b.CoreOwned, b.CoreTotal)).ToList();
            if (any && (whole || open.RerollGain is null))
                open.RerollGain = Round(result.Reroll?.Gain);
        }
    }

    /// <summary>앱을 끌 때 열려 있던 화면을 적는다.</summary>
    public void Dispose()
    {
        lock (_gate)
            Close("appExit");
    }

    private static double? Round(double? v) => v is { } x && double.IsFinite(x) ? Math.Round(x, 1) : null;

    private static bool SamePlace(OfferRecord o, GameSnapshot s) =>
        o.Day == s.Day && o.Hour == s.Hour && o.State == s.State && o.EncounterId == s.EncounterId;

    private void Remember(GameSnapshot s, HashSet<string> keys)
    {
        _goldBefore = s.Gold;
        _shownBefore = keys;
    }

    private void Open(GameSnapshot s, int reroll)
    {
        var last = _previous;
        _previous = null;
        var resumed = false;
        if (_run is null)
        {
            var goesOn = last is not null && last.End != "runEnd" && last.Hero == s.Hero && last.Day <= s.Day && last.Wins <= s.Victories
                         && last.Losses <= s.Losses && DateTime.Now - last.Time < TimeSpan.FromHours(12);
            _run = goesOn ? last!.Run : DateTime.Now.ToString("yyyyMMdd-HHmmss");
            resumed = goesOn && s.Selection.All(c => c.Id is not null && last!.Cards.Any(x => x.Id == c.Id));
        }
        _hero = s.Hero;
        _day = s.Day;
        _ownedAtOpen = Owned(s).GroupBy(OfferedCard.KeyOf).ToDictionary(g => g.Key, g => Signature(g.First()));
        _open = new OfferRecord
        {
            Time = DateTime.Now, Run = _run, Hero = s.Hero, Day = s.Day, Hour = s.Hour, Wins = s.Victories, Losses = s.Losses,
            Level = s.Level, Gold = s.Gold, State = s.State, EncounterId = s.EncounterId, Encounter = _cards?.FindById(s.EncounterId)?.Name,
            Free = s.SelectionIsFree, CanExit = s.CanExit, RerollCost = s.RerollCost, RerollsLeft = s.RerollsRemaining, Reroll = reroll, Resumed = resumed,
            Attributes = s.Attributes.Where(a => a.Value != 0).ToDictionary(a => a.Key, a => a.Value),
            Cards = s.Selection.Select(OfferedCard.Of).ToList(),
            Board = s.Board.Select(OwnedCard.Of).ToList(), Stash = s.Stash.Select(OwnedCard.Of).ToList(), Skills = s.Skills.Select(OwnedCard.Of).ToList(),
        };
    }

    private static IEnumerable<CardInfo> Owned(GameSnapshot s) => s.Board.Concat(s.Stash).Concat(s.Skills);

    private static string Signature(CardInfo c) => $"{c.TemplateId}/{c.Tier}/{c.Enchantment}";

    /// <summary>
    /// 고른 것 찾기: 그 카드가 내 것이 됐거나(id 가 그대로다), 그 조우로 들어갔거나, 가진 같은 카드와 합쳐졌다
    /// (선택지에서 빠지고 값만큼 골드가 줄거나 가진 같은 카드의 등급이 오름).
    /// </summary>
    private void FindPicks(GameSnapshot s)
    {
        var open = _open!;
        open.Auto = s.AutoOn ?? open.Auto;
        // 전리품은 내 것이 된 뒤에도 선택지 목록에 잠깐 남아, 누가 골랐는지는 다음 상태에야 온다: 자동이 고른 것이 "직접"으로 적혔다(21판).
        if (s.PickedBy is { Count: > 0 } late)
            foreach (var c in open.Cards.Where(c => c.PickedBy == "manual"))
                c.PickedBy = late.GetValueOrDefault(c.Key) ?? c.PickedBy;
        var now = new Dictionary<string, CardInfo>();
        foreach (var c in Owned(s))
            now.TryAdd(OfferedCard.KeyOf(c), c);
        var shown = s.Selection.Select(OfferedCard.KeyOf).ToHashSet();
        var next = open.Cards.Max(c => c.Picked ?? 0) + 1;
        foreach (var card in open.Cards.Where(c => c.Picked is null))
        {
            bool picked;
            if (card.Type?.Contains("Encounter") == true)
                // 들어가지 않고 바로 효과를 받는 방(재생 팅크 · 간식 시간 …)은 조우가 안 바뀐다: 자동 · 추천 키로 눌러 선택지에서 빠졌으면 고른 것.
                // 전에는 방 선택 2224번 중 161번이 "고른 것 없음"으로 남았다. 직접 고른 것은 표시가 오지 않아 여전히 모른다.
                picked = s.EncounterId is not null && s.EncounterId != open.EncounterId && (s.EncounterId == card.TemplateId || s.EncounterId == card.Id)
                         || s.PickedBy?.ContainsKey(card.Key) == true && !shown.Contains(card.Key);
            else if (s.InCombat)
                picked = false;
            else if (now.TryGetValue(card.Key, out var mine))
                // 받침대처럼 내 카드를 고르는 화면이면 그 카드가 바뀌었을 때만.
                picked = !_ownedAtOpen.TryGetValue(card.Key, out var was) || was != Signature(mine);
            else if (shown.Contains(card.Key) || !_shownBefore.Contains(card.Key))
                picked = false;
            else
                picked = (SamePlace(open, s) && s.Selection.Count > 0 && s.RerollsRemaining == open.RerollsLeft && card.Price is > 0 and var price && _goldBefore - s.Gold == price)
                         || now.Any(o => o.Value.TemplateId is not null && o.Value.TemplateId == card.TemplateId
                                         && _ownedAtOpen.TryGetValue(o.Key, out var old) && old != Signature(o.Value));
            if (picked)
            {
                card.Picked = next++;
                card.PickedBy = s.PickedBy is not { } by ? null : by.GetValueOrDefault(card.Key) ?? "manual";
            }
        }
    }

    private void Close(string end)
    {
        if (_open is not { } open)
            return;
        _open = null;
        open.End = end;
        var ended = end == "runEnd";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, JsonSerializer.Serialize(open, Json) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 기록 실패로 추천을 막지 않는다.
        }
        if (ended)
            RunEnded?.Invoke();
    }

    private OfferRecord? ReadLast()
    {
        try
        {
            return File.Exists(_path) && File.ReadLines(_path).LastOrDefault(l => l.Length > 0) is { } line
                ? JsonSerializer.Deserialize<OfferRecord>(line, Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>목표 빌드 하나의 그때 평가.</summary>
public sealed record PlanEntry(
    [property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("p")] double Probability,
    [property: JsonPropertyName("core")] int CoreOwned, [property: JsonPropertyName("of")] int CoreTotal);
