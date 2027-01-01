using System.IO;

namespace BazaarAdvisor.Main.Services;

public interface IPluginInstaller
{
    /// <summary>게임 폴더 상태(BepInEx 설치 여부, 플러그인 설치 여부)를 사람이 읽을 문장으로.</summary>
    string Describe(string gameDirectory);

    /// <summary>앱과 함께 배포된 플러그인 DLL을 게임의 BepInEx\plugins로 복사한다. 실패하면 이유를 던진다.</summary>
    void Install(string gameDirectory);

    bool IsInstalled(string gameDirectory);

    /// <summary>설치된 플러그인이 앱에 들어 있는 것과 다른지(앱만 새로 배포하고 게임 쪽은 옛 버전인 경우).</summary>
    bool IsOutdated(string gameDirectory);
}

/// <summary>
/// BazaarAdvisor.Plugin.dll을 게임의 BepInEx\plugins 폴더에 복사한다.
/// 앱 빌드 출력의 Plugin\ 폴더에 있는 DLL을 쓴다(BazaarAdvisor.csproj가 빌드 후 복사).
/// </summary>
public sealed class PluginInstaller : IPluginInstaller
{
    public const string PluginFileName = "BazaarAdvisor.Plugin.dll";
    public const string DefaultGameDirectory = @"C:\Program Files (x86)\Steam\steamapps\common\The Bazaar";

    private static string BundledPluginPath => Path.Combine(AppContext.BaseDirectory, "Plugin", PluginFileName);

    private static string PluginsFolder(string gameDirectory) => Path.Combine(gameDirectory, "BepInEx", "plugins");

    public bool IsInstalled(string gameDirectory) =>
        File.Exists(Path.Combine(PluginsFolder(gameDirectory), PluginFileName));

    public bool IsOutdated(string gameDirectory)
    {
        var installed = Path.Combine(PluginsFolder(gameDirectory), PluginFileName);
        if (!File.Exists(installed) || !File.Exists(BundledPluginPath))
            return false;
        try
        {
            return !File.ReadAllBytes(installed).AsSpan().SequenceEqual(File.ReadAllBytes(BundledPluginPath));
        }
        catch (IOException)
        {
            return false;
        }
    }

    public string Describe(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory))
            return Lang.T("게임 폴더를 찾을 수 없습니다.");
        if (!Directory.Exists(Path.Combine(gameDirectory, "BepInEx")))
            return Lang.T("BepInEx가 설치되어 있지 않습니다. 먼저 BepInEx 5를 설치하세요.");
        if (!IsInstalled(gameDirectory))
            return Lang.T("플러그인이 아직 설치되지 않았습니다.");

        return IsOutdated(gameDirectory)
            ? Lang.T("플러그인이 옛 버전입니다. 게임을 끄고 [플러그인 설치]를 다시 누르세요(카드 그림 등 새 기능).")
            : Lang.T("플러그인 설치됨");
    }

    public void Install(string gameDirectory)
    {
        if (!File.Exists(BundledPluginPath))
            throw new FileNotFoundException(
                Lang.T("앱 폴더에 플러그인 DLL이 없습니다. 솔루션을 빌드할 때 게임 폴더가 있어야 플러그인이 함께 빌드됩니다."),
                BundledPluginPath);
        if (!Directory.Exists(Path.Combine(gameDirectory, "BepInEx")))
            throw new DirectoryNotFoundException(Lang.T("게임 폴더에 BepInEx가 없습니다. 먼저 BepInEx 5를 설치하세요."));

        var target = PluginsFolder(gameDirectory);
        Directory.CreateDirectory(target);
        File.Copy(BundledPluginPath, Path.Combine(target, PluginFileName), overwrite: true);
    }
}
