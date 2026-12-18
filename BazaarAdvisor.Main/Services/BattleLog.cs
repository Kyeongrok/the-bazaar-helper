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
    [JsonPropertyName("record")] public string Record { get; set; } = "";
    [JsonPropertyName("health")] public int Health { get; set; }
    [JsonPropertyName("healthMax")] public int HealthMax { get; set; }
    [JsonPropertyName("board")] public List<BattleCard> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<BattleCard> Skills { get; set; } = new();
    [JsonPropertyName("opponent")] public BattleOpponent? Opponent { get; set; }

    /// <summary>싸우기 전 시뮬레이션 예측(맞았는지 나중에 비교).</summary>
    [JsonPropertyName("predicted")] public BattlePrediction? Predicted { get; set; }

    /// <summary>앱이 꺼져 있던 동안 끝난 전투를 나중에 채운 기록(내 보드는 그 뒤 상태일 수 있다).</summary>
    [JsonPropertyName("recovered")] public bool Recovered { get; set; }
}

public sealed class BattleOpponent
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("hero")] public string? Hero { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("healthMax")] public int HealthMax { get; set; }
    [JsonPropertyName("board")] public List<BattleCard> Board { get; set; } = new();
    [JsonPropertyName("skills")] public List<BattleCard> Skills { get; set; } = new();
}

public sealed class BattleCard
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("templateId")] public string? TemplateId { get; set; }
    [JsonPropertyName("tier")] public string? Tier { get; set; }
    [JsonPropertyName("enchantment")] public string? Enchantment { get; set; }
    [JsonPropertyName("size")] public string? Size { get; set; }
    [JsonPropertyName("socket")] public int? Socket { get; set; }

    /// <summary>그때 카드의 실제 수치(피해 · 독 · 재사용 대기 …). 나중에 다시 시뮬레이션해 볼 때 쓴다.</summary>
    [JsonPropertyName("attributes")] public Dictionary<string, int>? Attributes { get; set; }

    public static BattleCard Of(CardInfo c) => new()
    {
        Name = c.DisplayName, TemplateId = c.TemplateId, Tier = c.Tier, Enchantment = c.Enchantment, Size = c.Size, Socket = c.Socket,
        Attributes = c.Attributes.Count > 0 ? new Dictionary<string, int>(c.Attributes) : null,
    };
}

public sealed class BattlePrediction
{
    [JsonPropertyName("win")] public bool? Win { get; set; }
    [JsonPropertyName("myKill")] public double? MyKill { get; set; }
    [JsonPropertyName("theirKill")] public double? TheirKill { get; set; }
    [JsonPropertyName("myDamage30")] public double MyDamage30 { get; set; }
    [JsonPropertyName("theirDamage30")] public double TheirDamage30 { get; set; }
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
    private OpponentInfo? _opponent;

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

    public void Observe(GameSnapshot snapshot)
    {
        lock (_gate)
        {
            if (!snapshot.InRun)
            {
                _last = null;
                _combatStart = null;
                _opponent = null;
                return;
            }

            var runKey = snapshot.Hero;
            if (_lastRunKey != runKey || (_last is { } prev && snapshot.Victories + snapshot.Losses < prev.Wins + prev.Losses))
            {
                // 새 런: 기준만 다시 잡는다.
                _last = null;
                _combatStart = null;
                _opponent = null;
            }
            _lastRunKey = runKey;

            if (snapshot.Opponent is { Board.Count: > 0 } opp)
                _opponent = opp;
            if (snapshot.InCombat && _combatStart is null)
                _combatStart = snapshot;

            var now = (snapshot.Victories, snapshot.Losses);
            if (_last is null)
                RecoverMissed(snapshot, now);
            if (_last is { } before && (now.Victories != before.Wins || now.Losses != before.Losses))
            {
                var win = now.Victories > before.Wins;
                Write(Build(_combatStart ?? snapshot, snapshot, win, _opponent));
                _combatStart = null;
                _opponent = null;
            }
            _last = now;
        }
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
                Board = opponent.Board.Where(c => c.IsItem || c.Type is null).OrderBy(c => c.Socket ?? 99).Select(BattleCard.Of).ToList(),
                Skills = opponent.Skills.Select(BattleCard.Of).ToList(),
            };
            if (_simulator is not null)
            {
                try
                {
                    _simulator.Calibrate(board, start.Skills, start.Attributes);
                    _simulator.Calibrate(opponent.Board, opponent.Skills, opponent.Attributes);
                    var mine = _simulator.Run(board, start.Skills);
                    var theirs = _simulator.Run(opponent.Board.OrderBy(c => c.Socket ?? 99), opponent.Skills);
                    record.Predicted = new BattlePrediction
                    {
                        MyDamage30 = Math.Round(mine.TotalDamage),
                        TheirDamage30 = Math.Round(theirs.TotalDamage),
                    };
                }
                catch
                {
                    // 예측은 덤이다.
                }
            }
        }
        return record;
    }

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
