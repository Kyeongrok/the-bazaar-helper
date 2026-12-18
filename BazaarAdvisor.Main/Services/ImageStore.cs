using System.IO;

namespace BazaarAdvisor.Main.Services;

public interface IImageStore : IDisposable
{
    /// <summary>그림 파일 경로. 아직 없으면 null을 돌려주고 플러그인에 요청해 둔다(다음 게임 실행 중 저장됨).</summary>
    string? PathFor(string? artKey);

    /// <summary>새 그림 파일이 생겼을 때(UI가 다시 그리도록). 연속으로 생기면 한 번으로 묶는다.</summary>
    event Action? ImagesChanged;

    void Start();
}

/// <summary>
/// 플러그인이 저장한 카드 그림(%LocalAppData%\BazaarAdvisor\cards\&lt;ArtKey&gt;.png)을 찾는다.
/// 없는 그림은 wanted.txt에 적어 두면 게임 안 플러그인이 한 장씩 만들어 준다.
/// </summary>
public sealed class ImageStore : IImageStore
{
    private readonly string _imageDir;

    /// <summary>예전 플러그인이 저장하던 폴더(레이어 한 장짜리 그림). 새 그림이 없을 때만 대신 쓴다.</summary>
    private readonly string _legacyDir;
    private readonly string _wantedPath;
    private readonly object _gate = new();
    private readonly HashSet<string> _wanted = new();
    private FileSystemWatcher? _watcher;
    private FileSystemWatcher? _legacyWatcher;
    private Timer? _debounce;

    public ImageStore()
        : this(GamePaths.AdvisorData)
    {
    }

    public ImageStore(string baseDir)
    {
        // 플러그인 ArtExporter.ImageFolder와 같은 이름. 예전 "images"는 레이어 한 장만 저장한 그림이라 쓰지 않는다.
        // cards2: 512px(새 플러그인). 옛 플러그인이 아직 깔려 있으면 cards(256px)를 대신 쓴다.
        _imageDir = Path.Combine(baseDir, "cards2");
        _legacyDir = Path.Combine(baseDir, "cards");
        _wantedPath = Path.Combine(baseDir, "wanted.txt");
        try
        {
            if (File.Exists(_wantedPath))
                _wanted.UnionWith(File.ReadAllLines(_wantedPath).Select(l => l.Trim()).Where(l => l.Length > 0));
        }
        catch (IOException)
        {
        }
    }

    public event Action? ImagesChanged;

    public void Start()
    {
        Directory.CreateDirectory(_imageDir);
        _debounce = new Timer(_ => ImagesChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(_imageDir, "*.png")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            EnableRaisingEvents = true,
        };
        _watcher.Created += (_, _) => _debounce.Change(700, Timeout.Infinite);
        _watcher.Renamed += (_, _) => _debounce.Change(700, Timeout.Infinite);
        // 옛 플러그인이 아직 깔려 있으면 그림이 images\ 에 생긴다. 그것도 보고 다시 그린다.
        if (Directory.Exists(_legacyDir))
        {
            _legacyWatcher = new FileSystemWatcher(_legacyDir, "*.png")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            _legacyWatcher.Created += (_, _) => _debounce.Change(700, Timeout.Infinite);
            _legacyWatcher.Renamed += (_, _) => _debounce.Change(700, Timeout.Infinite);
        }
    }

    public string? PathFor(string? artKey)
    {
        if (string.IsNullOrEmpty(artKey) || artKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        var path = Path.Combine(_imageDir, artKey + ".png");
        if (File.Exists(path))
            return path;
        Want(artKey);
        // 플러그인을 아직 새로 설치하지 않았으면 옛 그림이라도 보여 준다(새 그림이 생기면 ImagesChanged로 바뀜).
        var legacy = Path.Combine(_legacyDir, artKey + ".png");
        return File.Exists(legacy) ? legacy : null;
    }

    private void Want(string artKey)
    {
        lock (_gate)
        {
            if (!_wanted.Add(artKey))
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_wantedPath)!);
                File.AppendAllLines(_wantedPath, new[] { artKey });
            }
            catch (IOException)
            {
                // 플러그인이 읽는 순간과 겹치면 다음 요청 때 다시 쓴다.
                _wanted.Remove(artKey);
            }
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _legacyWatcher?.Dispose();
        _debounce?.Dispose();
    }
}
