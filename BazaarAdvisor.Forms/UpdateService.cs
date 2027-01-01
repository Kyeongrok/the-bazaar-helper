using Velopack;
using Velopack.Sources;

namespace BazaarAdvisor.Forms;

/// <summary>GitHub 릴리즈의 Velopack 패키지로 설치판을 업데이트한다. Setup.exe 로 설치했을 때만 동작한다.</summary>
public sealed class UpdateService
{
    private const string RepositoryUrl = "https://github.com/Kyeongrok/the-bazaar-helper";

    private readonly UpdateManager _manager = new(new GithubSource(RepositoryUrl, null, false));
    private UpdateInfo? _pending;

    /// <summary>새 버전이 있으면 받아 두고 그 버전을, 없거나 설치판이 아니면 null.</summary>
    public async Task<string?> DownloadNewVersionAsync()
    {
        if (!_manager.IsInstalled)
            return null;
        _pending = await _manager.CheckForUpdatesAsync();
        if (_pending is null)
            return null;
        await _manager.DownloadUpdatesAsync(_pending);
        return _pending.TargetFullRelease.Version.ToString();
    }

    public void ApplyAndRestart()
    {
        if (_pending is not null)
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }
}
