using System.IO;
using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

public interface IBuildCatalogService
{
    /// <summary>영웅 이름(EHero, 예: "Mak")에 맞는 빌드 가이드. 없으면 null.</summary>
    BuildCatalog? Get(string? hero);

    IReadOnlyList<BuildCatalog> All { get; }

    /// <summary>사용자가 고쳐 쓸 수 있는 가이드 폴더(%AppData%\BazaarAdvisor\builds).</summary>
    string UserFolder { get; }

    void Reload();
}

/// <summary>
/// 앱과 함께 배포하는 Data\*_builds.json을 읽는다.
/// %AppData%\BazaarAdvisor\builds에 같은 영웅 파일이 있으면 그쪽을 우선한다(가중치·아이템 목록을 직접 고칠 때).
/// </summary>
public sealed class BuildCatalogService : IBuildCatalogService
{
    private readonly string _bundledFolder;
    private List<BuildCatalog> _catalogs = new();

    public BuildCatalogService()
        : this(Path.Combine(AppContext.BaseDirectory, "Data"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BazaarAdvisor", "builds"))
    {
        // 앱에서만 실제 전투 기록의 "나를 이긴 상대" 보드를 붙인다(테스트 · 다른 폴더는 붙이지 않음).
        BattlesPath = Path.Combine(GamePaths.AdvisorData, "battles.jsonl");
        Reload();
    }

    public BuildCatalogService(string bundledFolder, string userFolder)
    {
        _bundledFolder = bundledFolder;
        UserFolder = userFolder;
        Reload();
    }

    public string UserFolder { get; }

    public IReadOnlyList<BuildCatalog> All => _catalogs;

    public BuildCatalog? Get(string? hero)
    {
        if (string.IsNullOrEmpty(hero))
            return null;
        return _catalogs.FirstOrDefault(c => string.Equals(c.Hero, hero, StringComparison.OrdinalIgnoreCase));
    }

    public void Reload()
    {
        var byHero = new Dictionary<string, BuildCatalog>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { _bundledFolder, UserFolder })
        {
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.GetFiles(folder, "*_builds.json"))
            {
                var catalog = TryLoad(file);
                if (catalog is not null && !string.IsNullOrEmpty(catalog.Hero))
                    byHero[catalog.Hero] = catalog; // 나중 폴더(사용자 폴더)가 덮어쓴다.
            }
        }
        // 10승한 보드(won\<hero>_won.json)를 그 영웅 목표 빌드 목록 뒤에 붙인다.
        var wonFolder = Path.Combine(UserFolder, "won");
        if (Directory.Exists(wonFolder))
            foreach (var file in Directory.GetFiles(wonFolder, "*_won.json"))
            {
                var hero = Path.GetFileName(file)[..^"_won.json".Length];
                var won = LoadWon(file);
                if (won.Count == 0)
                    continue;
                if (!byHero.TryGetValue(hero, out var catalog))
                    byHero[hero] = catalog = new BuildCatalog { Hero = hero, Source = "내 10승 보드" };
                // 같은 아이템 묶음은 한 번만(같은 판이 1초 간격으로 여러 번 저장된 적이 있다 — 목표 빌드 창에 같은 것이 3개).
                foreach (var w in won.GroupBy(w => string.Join("|", w.Core.OrderBy(x => x, StringComparer.Ordinal))).Select(g => g.Last()))
                    if (catalog.Builds.All(b => b.Id != w.Id))
                        catalog.Builds.Add(w);
            }
        // 나를 이긴 상대 보드(전투 기록)를 그 상대 영웅의 목표 빌드로(사용자 "상대방 거 목표 덱에도 … 카르녹일 때 넣으면 되지").
        // 내가 그 영웅으로 할 때 목표 빌드 후보가 된다.
        foreach (var (hero, guide) in BattlesPath is null ? new() : BeatenBy(BattlesPath))
        {
            if (!byHero.TryGetValue(hero, out var catalog))
                byHero[hero] = catalog = new BuildCatalog { Hero = hero, Source = "나를 이긴 상대 보드" };
            if (catalog.Builds.All(b => b.Id != guide.Id))
                catalog.Builds.Add(guide);
        }
        _catalogs = byHero.Values.ToList();
    }

    /// <summary>나를 이긴 상대 보드를 읽을 전투 기록 경로. null 이면 읽지 않는다(기본 생성자만 설정).</summary>
    public string? BattlesPath { get; set; }

    /// <summary>
    /// 전투 기록에서 나를 이긴 PvP 상대(8일차 이후)의 보드. 같은 아이템 묶음은 한 번, 영웅마다 최근 8개.
    /// </summary>
    private static List<(string Hero, BuildGuide Guide)> BeatenBy(string path)
    {
        var found = new List<(string Hero, string Key, BuildGuide Guide)>();
        if (!File.Exists(path))
            return new();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || !line.Contains("\"opponent\""))
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("win", out var win) || win.ValueKind != JsonValueKind.False)
                        continue;
                    if (root.TryGetProperty("kind", out var kind) && kind.GetString() != "pvp")
                        continue;
                    var day = root.TryGetProperty("day", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 0;
                    if (day < 8 || !root.TryGetProperty("opponent", out var opp) || opp.ValueKind != JsonValueKind.Object)
                        continue;
                    var hero = opp.TryGetProperty("hero", out var h) ? h.GetString() : null;
                    if (string.IsNullOrEmpty(hero) || hero == "Common" || !opp.TryGetProperty("board", out var board) || board.ValueKind != JsonValueKind.Array)
                        continue;
                    var items = board.EnumerateArray()
                        .OrderBy(c => c.TryGetProperty("socket", out var so) && so.ValueKind == JsonValueKind.Number ? so.GetInt32() : 99)
                        .Select(c => c.TryGetProperty("name", out var n) ? n.GetString() : null)
                        .Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList();
                    if (items.Count < 3)
                        continue;
                    var skills = opp.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array
                        ? sk.EnumerateArray().Select(c => c.TryGetProperty("name", out var n) ? n.GetString() : null).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList()
                        : new List<string>();
                    var name = opp.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                    var time = root.TryGetProperty("time", out var t) && t.TryGetDateTime(out var dt) ? dt : DateTime.Now;
                    var key = string.Join("|", items.OrderBy(x => x, StringComparer.Ordinal));
                    found.RemoveAll(f => f.Hero == hero && f.Key == key);
                    found.Add((hero, key, new BuildGuide
                    {
                        Id = $"beat-{time:yyyyMMdd-HHmmss}",
                        Name = $"Beaten by {name} {time:MM-dd}",
                        NameKo = $"나를 이긴 {name ?? "상대"} ({time:MM-dd} · {day}일차) — {string.Join(" · ", items.Take(3))}",
                        CommitByDay = Math.Max(1, day - 3),
                        Core = items.Distinct().ToList(),
                        SkillsKey = skills.Distinct().ToList(),
                        Tips = { $"{time:yyyy-MM-dd HH:mm} {day}일차에 나를 이긴 상대 보드에서 자동 저장(아이템 순서 = 그때 배치)." },
                    }));
                }
                catch (JsonException)
                {
                }
            }
        }
        catch (IOException)
        {
            return new();
        }
        return found.GroupBy(f => f.Hero, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.TakeLast(8).Select(f => (f.Hero, f.Guide)))
            .ToList();
    }

    private static List<BuildGuide> LoadWon(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<List<BuildGuide>>(File.ReadAllText(path)) ?? new();
        }
        catch
        {
            return new();
        }
    }

    /// <summary>
    /// 10승으로 끝난 보드를 목표 빌드로 저장한다(won\&lt;hero&gt;_won.json). 같은 아이템 묶음이 이미 있으면 그대로 둔다.
    /// 새로 저장했으면 true(다시 읽음).
    /// </summary>
    public bool AddWonBuild(string hero, int day, IReadOnlyList<string> items, IReadOnlyList<string> skills, int victories = 10)
    {
        if (string.IsNullOrEmpty(hero) || items.Count == 0)
            return false;
        var folder = Path.Combine(UserFolder, "won");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, hero + "_won.json");
        var won = File.Exists(path) ? LoadWon(path) : new List<BuildGuide>();
        var key = string.Join("|", items.OrderBy(x => x, StringComparer.Ordinal));
        if (won.Any(w => string.Join("|", w.Core.OrderBy(x => x, StringComparer.Ordinal)) == key))
            return false;
        var now = DateTime.Now;
        // 9승부터 저장한다(사용자 "9승 해도 목표 빌드에 넣어"). 같은 판(3시간 안에 저장한 것)은 새로 늘리지 않고 바꾼다.
        won.RemoveAll(w => w.Id.StartsWith("won-") &&
            DateTime.TryParseExact(w.Id[4..], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var at) &&
            now - at < TimeSpan.FromHours(3));
        won.Add(new BuildGuide
        {
            Id = $"won-{now:yyyyMMdd-HHmmss}",
            Name = $"{victories} wins {now:MM-dd}",
            NameKo = $"내 {victories}승 ({now:MM-dd} · {day}일차) — {string.Join(" · ", items.Take(3))}",
            CommitByDay = Math.Max(1, day - 3),
            Core = items.Distinct().ToList(),
            SkillsKey = skills.Distinct().ToList(),
            Tips = { $"{now:yyyy-MM-dd HH:mm} 실제로 {victories}승한 보드에서 자동 저장(아이템 순서 = 그때 배치)." },
        });
        File.WriteAllText(path, JsonSerializer.Serialize(won, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Reload();
        return true;
    }

    public static BuildCatalog? TryLoad(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<BuildCatalog>(File.ReadAllText(path));
        }
        catch
        {
            // 손으로 고치다 깨진 파일은 건너뛴다.
            return null;
        }
    }
}
