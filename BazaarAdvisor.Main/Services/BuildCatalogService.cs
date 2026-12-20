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
                catalog.Builds.AddRange(won.Where(w => catalog.Builds.All(b => b.Id != w.Id)));
            }
        _catalogs = byHero.Values.ToList();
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
    public bool AddWonBuild(string hero, int day, IReadOnlyList<string> items, IReadOnlyList<string> skills)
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
        won.Add(new BuildGuide
        {
            Id = $"won-{now:yyyyMMdd-HHmmss}",
            Name = $"10 wins {now:MM-dd}",
            NameKo = $"내 10승 ({now:MM-dd} · {day}일차) — {string.Join(" · ", items.Take(3))}",
            CommitByDay = Math.Max(1, day - 3),
            Core = items.Distinct().ToList(),
            SkillsKey = skills.Distinct().ToList(),
            Tips = { $"{now:yyyy-MM-dd HH:mm} 실제로 10승한 보드에서 자동 저장(아이템 순서 = 그때 배치)." },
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
