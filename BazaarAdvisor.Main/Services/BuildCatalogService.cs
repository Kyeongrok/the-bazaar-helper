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
        _catalogs = byHero.Values.ToList();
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
