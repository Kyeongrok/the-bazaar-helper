using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>전투 한 번의 기록(battles.jsonl 한 줄).</summary>
public sealed class BattleRecord
{
    [JsonPropertyName("time")] public DateTime Time { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("day")] public int Day { get; set; }
    [JsonPropertyName("hour")] public int Hour { get; set; }
    [JsonPropertyName("win")] public bool Win { get; set; }

    /// <summary>"pvp"(다른 플레이어, 승패 수에 들어감) 또는 "npc"(몬스터 · 이벤트 전투).</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "pvp";
    [JsonPropertyName("record")] public string Record { get; set; } = "";
    [JsonPropertyName("health")] public int Health { get; set; }
    [JsonPropertyName("healthMax")] public int HealthMax { get; set; }

    /// <summary>전투 시작 때 내 능력치(분노 최대치 RageMax · 재생 …): 시뮬과 실제를 비교할 때 같은 값으로 돌리려고.</summary>
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int>? Attributes { get; set; }
    [JsonPropertyName("board")] public List<BattleCard> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<BattleCard> Skills { get; set; } = new();
    [JsonPropertyName("opponent")] public BattleOpponent? Opponent { get; set; }

    /// <summary>싸우기 전 시뮬레이션 예측(맞았는지 나중에 비교).</summary>
    [JsonPropertyName("predicted")] public BattlePrediction? Predicted { get; set; }

    /// <summary>서버가 계산한 실제 전투 결과(플러그인 combats.jsonl). 시뮬레이터 예측과 비교한다.</summary>
    [JsonPropertyName("actual")] public BattleActual? Actual { get; set; }

    /// <summary>앱이 꺼져 있던 동안 끝난 전투를 나중에 채운 기록(내 보드는 그 뒤 상태일 수 있다).</summary>
    [JsonPropertyName("recovered")] public bool Recovered { get; set; }
}

public sealed class BattleOpponent
{
    [JsonPropertyName("name"), JsonConverter(typeof(SharedStringConverter))] public string? Name { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("healthMax")] public int HealthMax { get; set; }

    /// <summary>상대 플레이어 속성(분노 최대치 · 격노 시간 · 체력 재생). NPC 분노 최대치가 몬스터마다 달라 다시 돌려 볼 때 쓴다.</summary>
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int>? Attributes { get; set; }

    [JsonPropertyName("board")] public List<BattleCard> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<BattleCard> Skills { get; set; } = new();
}

/// <summary>실제 전투 결과: 걸린 시간과 카드별 통계(서버 CombatSim.CardStats).</summary>
public sealed class BattleActual
{
    [JsonPropertyName("seconds")] public double Seconds { get; set; }
    [JsonPropertyName("winner")] public string? Winner { get; set; }
    [JsonPropertyName("cards")] public List<BattleActualCard> Cards { get; set; } = new();
}

public sealed class BattleActualCard
{
    [JsonPropertyName("name"), JsonConverter(typeof(SharedStringConverter))] public string? Name { get; set; }
    [JsonPropertyName("mine")] public bool Mine { get; set; }
    [JsonPropertyName("damage")] public int Damage { get; set; }
    [JsonPropertyName("uses")] public int Uses { get; set; }
    [JsonPropertyName("shield")] public int Shield { get; set; }
    [JsonPropertyName("heal")] public int Heal { get; set; }
    [JsonPropertyName("burn")] public int Burn { get; set; }
    [JsonPropertyName("poison")] public int Poison { get; set; }
    [JsonPropertyName("haste")] public int Haste { get; set; }
}

public sealed class BattleCard
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name"), JsonConverter(typeof(SharedStringConverter))] public string? Name { get; set; }
    [JsonPropertyName("templateId"), JsonConverter(typeof(SharedStringConverter))] public string? TemplateId { get; set; }
    [JsonPropertyName("tier"), JsonConverter(typeof(SharedStringConverter))] public string? Tier { get; set; }
    [JsonPropertyName("enchantment"), JsonConverter(typeof(SharedStringConverter))] public string? Enchantment { get; set; }
    [JsonPropertyName("size"), JsonConverter(typeof(SharedStringConverter))] public string? Size { get; set; }
    [JsonPropertyName("socket")] public int? Socket { get; set; }

    /// <summary>그때 카드의 실제 수치(피해 · 독 · 재사용 대기 …). 나중에 다시 시뮬레이션해 볼 때 쓴다.</summary>
    [JsonPropertyName("attributes"), JsonConverter(typeof(SharedAttributesConverter))] public Dictionary<string, int>? Attributes { get; set; }

    /// <summary>그때 카드의 종류 태그(유압 프레스처럼 런 중 얻은 종류 포함 — "기술 아이템 충전" 같은 효과 대상이 달라진다).</summary>
    [JsonPropertyName("tags"), JsonConverter(typeof(SharedListConverter))] public List<string>? Tags { get; set; }

    public static BattleCard Of(CardInfo c) => new()
    {
        Id = c.Id, Name = c.DisplayName, TemplateId = c.TemplateId, Tier = c.Tier, Enchantment = c.Enchantment, Size = c.Size, Socket = c.Socket,
        Attributes = c.Attributes.Count > 0 ? new Dictionary<string, int>(c.Attributes) : null,
        Tags = c.Tags.Count > 0 ? new List<string>(c.Tags) : null,
    };
}

public sealed class BattlePrediction
{
    [JsonPropertyName("win")] public bool? Win { get; set; }
    [JsonPropertyName("myKill")] public double? MyKill { get; set; }
    [JsonPropertyName("theirKill")] public double? TheirKill { get; set; }
    [JsonPropertyName("myDamage30")] public double MyDamage30 { get; set; }
    [JsonPropertyName("theirDamage30")] public double TheirDamage30 { get; set; }

    /// <summary>내 카드별 30초 피해 예측.</summary>
    [JsonPropertyName("myByCard")] public Dictionary<string, double>? MyByCard { get; set; }
}

/// <summary>
/// 상태를 지켜보다가 승/패 수가 늘면 전투 한 번을 기록한다(%LocalAppData%\BazaarAdvisor\battles.jsonl).
/// 상대 보드는 전투 중·직후 상태에 실려 오므로(플러그인 새 버전) 마지막으로 본 상대를 기억해 둔다.
/// 내 보드는 전투가 시작될 때의 보드를 쓴다(전투 뒤 바꿀 수 있으므로).
/// </summary>
public sealed class BattleLog
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _path;
    private readonly BattleSimulator? _simulator;
    private readonly object _gate = new();
    private (int Wins, int Losses)? _last;
    private string? _lastRunKey;
    private GameSnapshot? _combatStart;

    /// <summary>전투 밖의 마지막 스냅샷. 전투 중 첫 스냅샷은 이미 몇 초 지나 전투 중 강화(극대화 대기 감소, 막자사발 피해 + …)가 붙어 있다.</summary>
    private GameSnapshot? _lastIdle;
    private OpponentInfo? _opponent;
    private OpponentInfo? _combatOpponent;

    public BattleLog(BattleSimulator simulator)
        : this(Path.Combine(GamePaths.AdvisorData, "battles.jsonl"), simulator)
    {
    }

    public BattleLog(string path, BattleSimulator? simulator)
    {
        _path = path;
        _simulator = simulator;
    }

    public string FilePath => _path;

    /// <summary>새 기록이 생기면 알린다.</summary>
    public event Action<BattleRecord>? Recorded;

    /// <summary>지고 나서 회고(이길 수 있던 조합 찾기)가 끝나면 알린다. 뒤에서 계산하므로 몇 초 늦게 온다.</summary>
    public event Action<LossReviewResult>? LossReviewed;

    /// <summary>카드 이름을 화면 언어로(회고 문구용). 앱이 정한다.</summary>
    public Func<string, string>? CardName { get; set; }

    private readonly HashSet<string> _seenIds = new();
    private string SeenPath => Path.Combine(Path.GetDirectoryName(_path)!, "choices.jsonl");

    /// <summary>선택지(상점 · 보상)에 나온 아이템을 런마다 한 번씩 choices.jsonl 에 남긴다: 패배 회고의 후보.</summary>
    private void RecordSeen(GameSnapshot snapshot)
    {
        if (snapshot.InCombat || snapshot.Selection.Count == 0)
            return;
        var lines = new List<string>();
        foreach (var card in snapshot.Selection.Where(c => c.IsItem))
        {
            var key = card.Id ?? $"{card.TemplateId}/{card.Tier}/{snapshot.Day}";
            if (!_seenIds.Add(key))
                continue;
            lines.Add(JsonSerializer.Serialize(new SeenCard
            {
                Time = DateTime.Now, Hero = snapshot.Hero, Day = snapshot.Day, Hour = snapshot.Hour, Gold = snapshot.Gold, Card = card,
            }, Json));
        }
        if (lines.Count == 0)
            return;
        try
        {
            File.AppendAllLines(SeenPath, lines);
        }
        catch
        {
            // 기록 실패는 조용히 넘긴다.
        }
    }

    /// <summary>
    /// 이번 런에 본 선택지 아이템: 같은 영웅 기록을 뒤에서부터, 날짜가 거꾸로 커지면(앞 런) · 12시간 넘게 비면 멈춘다.
    /// </summary>
    public IReadOnlyList<SeenCard> SeenThisRun(string? hero, int day)
    {
        try
        {
            if (!File.Exists(SeenPath))
                return Array.Empty<SeenCard>();
            var all = File.ReadLines(SeenPath).Select(l =>
            {
                try { return JsonSerializer.Deserialize<SeenCard>(l, Json); }
                catch { return null; }
            }).Where(s => s is not null && s.Hero == hero).Select(s => s!).ToList();
            var result = new List<SeenCard>();
            var limit = day;
            DateTime? later = null;
            for (var i = all.Count - 1; i >= 0; i--)
            {
                var s = all[i];
                if (s.Day > limit || (later is { } t && t - s.Time > TimeSpan.FromHours(12)))
                    break;
                limit = s.Day;
                later = s.Time;
                result.Add(s);
            }
            return result;
        }
        catch
        {
            return Array.Empty<SeenCard>();
        }
    }

    /// <summary>진 전투를 뒤에서 회고한다(게임을 방해하지 않게 낮은 우선순위로).</summary>
    private void StartReview(GameSnapshot start, OpponentInfo? opponent)
    {
        if (_simulator is null || opponent is not { Board.Count: > 0 })
            return;
        var seen = SeenThisRun(start.Hero, start.Day);
        var simulator = _simulator;
        var names = CardName;
        var thread = new Thread(() =>
        {
            try
            {
                if (LossReview.Review(simulator, start, opponent, seen, names) is { } result)
                {
                    try
                    {
                        File.AppendAllText(Path.Combine(Path.GetDirectoryName(_path)!, "reviews.jsonl"),
                            JsonSerializer.Serialize(new { time = DateTime.Now, hero = start.Hero, result.Day, result.Opponent, result.Found, result.PredictedWin, result.Headline, result.Lines }, Json) + Environment.NewLine);
                    }
                    catch
                    {
                    }
                    LossReviewed?.Invoke(result);
                }
            }
            catch
            {
                // 회고는 덤이다.
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "LossReview" };
        thread.Start();
    }

    public void Observe(GameSnapshot snapshot)
    {
        lock (_gate)
        {
            if (!snapshot.InRun)
            {
                _seenIds.Clear();
                _last = null;
                _combatStart = null;
                _opponent = null;
                _combatOpponent = null;
                return;
            }

            var runKey = snapshot.Hero;
            if (_lastRunKey != runKey || (_last is { } prev && snapshot.Victories + snapshot.Losses < prev.Wins + prev.Losses))
            {
                // 새 런: 기준만 다시 잡는다.
                _seenIds.Clear();
                _last = null;
                _combatStart = null;
                _opponent = null;
                _combatOpponent = null;
            }
            _lastRunKey = runKey;
            RecordSeen(snapshot);

            // 상대는 전투가 시작되기 전(또는 시작 순간)의 것만 쓴다. 전투 중 스냅샷의 상대 수치에는 전투 중 강화
            // (Trained "둔화할 때마다 무기 피해 +", 대기 감소 …)가 이미 붙어 있어, 기록 · 예측 비교가 부풀려진다.
            if (snapshot.Opponent is { Board.Count: > 0 } opp)
            {
                if (_combatStart is null && !snapshot.InCombat)
                    _opponent = opp;
                // NPC 상대는 전투가 시작돼야 들어오고, 전투 밖 상태엔 직전 PvP 상대가 남아 있기도 하다:
                // 전투 중 처음 보인 상대를 따로 둔다(그 뒤 스냅샷은 전투 중 강화가 붙으므로 덮어쓰지 않는다).
                if (snapshot.InCombat && _combatOpponent is null)
                    _combatOpponent = opp;
            }
            if (snapshot.InCombat && _combatStart is null)
                _combatStart = StartOf(snapshot);
            if (!snapshot.InCombat)
                _lastIdle = snapshot;

            // NPC(몬스터) 전투는 승패 수가 바뀌지 않는다: 전투 상태(Combat)가 끝나면 그 전투를 기록한다.
            // 승패는 플러그인의 실제 전투 기록(combats.jsonl)에서 읽는다.
            if (!snapshot.InCombat && _combatStart is { State: "Combat" } npcStart)
            {
                var record = Build(npcStart, snapshot, win: false, _combatOpponent ?? _opponent);
                record.Kind = "npc";
                // NPC 전투는 플러그인이 상대 이름을 따로 보내지 않아 직전 PvP 상대 이름이 남아 있다: 조우 카드의 몬스터 이름으로 바꾼다.
                if (record.Opponent is not null)
                    record.Opponent.Name = MonsterName(npcStart) ?? MonsterName(snapshot) ?? "NPC";
                record.Win = record.Actual?.Winner == "Player";
                Write(record);
                if (!record.Win && record.Actual is not null)
                    StartReview(npcStart, _combatOpponent ?? _opponent);
                _combatStart = null;
                _opponent = null;
                _combatOpponent = null;
            }

            var now = (snapshot.Victories, snapshot.Losses);
            if (_last is null)
                RecoverMissed(snapshot, now);
            if (_last is { } before && (now.Victories != before.Wins || now.Losses != before.Losses))
            {
                var win = now.Victories > before.Wins;
                var pvpOpponent = PvpOpponent(_opponent, _combatOpponent);
                Write(Build(_combatStart ?? snapshot, snapshot, win, pvpOpponent));
                if (!win)
                    StartReview(_combatStart ?? snapshot, pvpOpponent);
                _combatStart = null;
                _opponent = null;
                _combatOpponent = null;
            }
            _last = now;
        }
    }

    /// <summary>
    /// PvP 전투의 상대: 전투 전 스냅샷에 직전 NPC(영웅 "Common") 보드가 남아 있는 때가 있다 — 그러면 전투 중 처음 본 상대(실제 플레이어)를 쓴다.
    /// 예전엔 전투 전 것을 먼저 써서 12-19 14:50 · 15:04 · 15:28 · 15:31 · 15:36 PvP 패배가 몬스터 보드로 기록되고
    /// 승패 예측이 "이김"으로 틀렸다(상대 HP 300 · 피해 0 같은 기록).
    /// </summary>
    internal static OpponentInfo? PvpOpponent(OpponentInfo? before, OpponentInfo? during)
    {
        static bool Npc(OpponentInfo? o) => string.Equals(o?.Hero, "Common", StringComparison.OrdinalIgnoreCase);
        if (before is not null && !Npc(before))
            return before;
        if (during is not null && !Npc(during))
            return during;
        return before ?? during;
    }

    /// <summary>
    /// 전투 시작 상태: 바로 전 전투 밖 스냅샷의 보드 · 스킬 · 능력치(같은 카드들일 때)에 전투 상태 표시만 이번 것으로.
    /// 보드가 달라졌으면(전투 밖 스냅샷이 오래됨) 이번 스냅샷을 그대로 쓴다.
    /// </summary>
    private GameSnapshot StartOf(GameSnapshot combat)
    {
        if (_lastIdle is not { } idle)
            return combat;
        static string Key(GameSnapshot s) => string.Join(",", s.Board.Where(c => c.IsItem).Select(c => c.Id).OrderBy(x => x));
        if (Key(idle) != Key(combat))
            return combat;
        return new GameSnapshot
        {
            InRun = combat.InRun, InCombat = true, Hero = combat.Hero, Day = combat.Day, Hour = combat.Hour,
            Victories = combat.Victories, Losses = combat.Losses, State = combat.State, EncounterId = combat.EncounterId ?? idle.EncounterId,
            Attributes = idle.Attributes, Board = idle.Board, Stash = idle.Stash, Skills = idle.Skills,
            UnlockedSockets = idle.UnlockedSockets, Opponent = combat.Opponent,
        };
    }

    private string? MonsterName(GameSnapshot snapshot)
    {
        var db = _simulator?.Database;
        if (db is null || db.FindById(snapshot.EncounterId) is not { } entry)
            return null;
        return db.FindMonster(entry.MonsterId)?.Name ?? entry.Name;
    }

    /// <summary>
    /// 앱을 켠 직후: 파일의 마지막 기록보다 승패가 정확히 한 번 늘어 있으면(앱이 꺼져 있던 동안 싸움) 그 전투를 채워 넣는다.
    /// 같은 영웅 · 12시간 이내 기록일 때만. 상대는 상태에 남아 있는 마지막 상대.
    /// </summary>
    private void RecoverMissed(GameSnapshot snapshot, (int Victories, int Losses) now)
    {
        var last = Recent(1).FirstOrDefault();
        if (last is null || last.Hero != snapshot.Hero || DateTime.Now - last.Time > TimeSpan.FromHours(12))
            return;
        var m = System.Text.RegularExpressions.Regex.Match(last.Record, @"(\d+)승 (\d+)패");
        if (!m.Success)
            return;
        var (wins, losses) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        if (now.Victories + now.Losses != wins + losses + 1 || now.Victories < wins || now.Losses < losses)
            return;
        var record = Build(snapshot, snapshot, now.Victories > wins, _opponent);
        record.Day = last.Day + 1;
        record.Hour = last.Hour;
        record.Recovered = true;
        Write(record);
    }

    private BattleRecord Build(GameSnapshot start, GameSnapshot end, bool win, OpponentInfo? opponent)
    {
        var board = start.Board.Where(c => c.IsItem).OrderBy(c => c.Socket ?? 99).ToList();
        var record = new BattleRecord
        {
            Time = DateTime.Now,
            Hero = end.Hero,
            Day = start.Day,
            Hour = start.Hour,
            Win = win,
            Record = $"{end.Victories}승 {end.Losses}패",
            Health = end.Health,
            HealthMax = end.HealthMax,
            Attributes = new Dictionary<string, int>(start.Attributes),
            Board = board.Select(BattleCard.Of).ToList(),
            Skills = start.Skills.Select(BattleCard.Of).ToList(),
        };
        if (opponent is not null)
        {
            record.Opponent = new BattleOpponent
            {
                Name = opponent.Name,
                Hero = opponent.Hero,
                Level = opponent.Level,
                HealthMax = opponent.HealthMax,
                Attributes = opponent.Attributes.Count > 0 ? new Dictionary<string, int>(opponent.Attributes) : null,
                Board = opponent.Board.Where(c => c.IsItem || c.Type is null).OrderBy(c => c.Socket ?? 99).Select(BattleCard.Of).ToList(),
                Skills = opponent.Skills.Select(BattleCard.Of).ToList(),
            };
            if (_simulator is not null)
            {
                var previousDay = BattleSimulator.AmbientDay;
                BattleSimulator.AmbientDay = start.Day;
                try
                {
                    _simulator.Calibrate(board, start.Skills, start.Attributes);
                    _simulator.Calibrate(opponent.Board, opponent.Skills, opponent.Attributes);
                    var mine = _simulator.Run(board, start.Skills, BattleSimulator.Seconds);
                    var theirs = _simulator.Run(opponent.Board.OrderBy(c => c.Socket ?? 99), opponent.Skills, BattleSimulator.Seconds);
                    var forecast = FightForecast.Predict(_simulator, start, opponent);
                    record.Predicted = new BattlePrediction
                    {
                        Win = forecast?.Win,
                        MyKill = forecast?.MyKill,
                        TheirKill = forecast?.TheirKill,
                        MyDamage30 = Math.Round(mine.TotalDamage),
                        TheirDamage30 = Math.Round(theirs.TotalDamage),
                        MyByCard = mine.DamageByCard.ToDictionary(k => k.Key, k => Math.Round(k.Value)),
                    };
                }
                catch
                {
                    // 예측은 덤이다.
                }
                finally
                {
                    BattleSimulator.AmbientDay = previousDay;
                }
            }
        }
        record.Actual = ReadActual(record);
        return record;
    }

    /// <summary>
    /// 플러그인이 남긴 마지막 실제 전투(combats.jsonl)를 붙인다. 5분 안에 기록된 것만(다른 전투와 섞이지 않게).
    /// 카드는 인스턴스 id(itm_…)로 내 보드 · 상대 보드에서 이름을 찾는다.
    /// </summary>
    private BattleActual? ReadActual(BattleRecord record)
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(_path)!, "combats.jsonl");
            if (!File.Exists(path))
                return null;
            var line = File.ReadLines(path).LastOrDefault(l => l.Trim().Length > 0);
            if (line is null)
                return null;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("time", out var t) || !DateTime.TryParse(t.GetString(), out var when) ||
                (DateTime.Now - when).Duration() > TimeSpan.FromMinutes(5))
                return null;
            var mine = record.Board.Concat(record.Skills).Where(c => c.Id is not null).ToDictionary(c => c.Id!, c => c.Name);
            var theirs = (record.Opponent?.Board ?? new()).Concat(record.Opponent?.Skills ?? new())
                .Where(c => c.Id is not null).GroupBy(c => c.Id!).ToDictionary(g => g.Key, g => g.First().Name);
            var actual = new BattleActual
            {
                Seconds = root.TryGetProperty("frames", out var f) ? f.GetInt32() * 0.05 : 0,
                Winner = root.TryGetProperty("winner", out var w) ? w.GetString() : null,
            };
            if (root.TryGetProperty("cards", out var cards) && cards.ValueKind == JsonValueKind.Object)
            {
                foreach (var card in cards.EnumerateObject())
                {
                    int Stat(string key) => card.Value.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                    var isMine = mine.TryGetValue(card.Name, out var myName);
                    // 전투 중 변신으로 생긴 카드는 어느 보드에도 없는 id 다: 변신 카드를 가진 쪽 것으로 본다.
                    // 예전엔 모두 상대 것으로 적어, 내 재활용 쓰레기통이 만든 물약 9병(피해 281 · 501 …)이 상대 피해가 됐다(12-23).
                    if (!isMine && !theirs.ContainsKey(card.Name) && Transforms(record.Board) && !Transforms(record.Opponent?.Board))
                        (isMine, myName) = (true, card.Name);
                    actual.Cards.Add(new BattleActualCard
                    {
                        Name = isMine ? myName : theirs.GetValueOrDefault(card.Name) ?? card.Name,
                        Mine = isMine,
                        Damage = Stat("DamageDone"), Uses = Stat("UseCount"), Shield = Stat("ShieldAdded"), Heal = Stat("HealAdded"),
                        Burn = Stat("BurnAdded"), Poison = Stat("PoisonAdded"), Haste = Stat("HastedCardsCount"),
                    });
                }
            }
            return actual;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>전투 중 아이템을 다른 아이템으로 바꾸는 카드가 보드에 있는지.</summary>
    private bool Transforms(IEnumerable<BattleCard>? board) =>
        board is not null && _simulator is not null && board.Any(c => c.Name is not null && _simulator.TransformsInCombat(c.Name));

    private void Write(BattleRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.AppendAllText(_path, JsonSerializer.Serialize(record, Json) + Environment.NewLine);
        }
        catch
        {
            // 기록 실패는 조용히 넘긴다(앱 동작과 무관).
        }
        Recorded?.Invoke(record);
    }

    /// <summary>최근 기록(최신이 먼저).</summary>
    public IReadOnlyList<BattleRecord> Recent(int count = 30)
    {
        try
        {
            if (!File.Exists(_path))
                return Array.Empty<BattleRecord>();
            return File.ReadLines(_path)
                .Reverse()
                .Select(line =>
                {
                    try { return JsonSerializer.Deserialize<BattleRecord>(line, Json); }
                    catch { return null; }
                })
                .OfType<BattleRecord>()
                .Take(count)
                .ToList();
        }
        catch
        {
            return Array.Empty<BattleRecord>();
        }
    }
}
