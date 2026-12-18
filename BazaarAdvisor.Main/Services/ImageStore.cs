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
/// 플러그인이 저장한 카드 그림(%LocalAppData%\BazaarAdvisor\images\&lt;ArtKey&gt;.png)을 찾는다.
/// 없는 그림은 wanted.txt에 적어 두면 게임 안 플러그인이 한 장씩 만들어 준다.
/// </summary>
public sealed class ImageStore : IImageStore
{
    private readonly string _imageDir;
    private readonly string _wantedPath;
    private readonly object _gate = new();
    private readonly HashSet<string> _wanted = new();
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;

    public ImageStore()
        : this(GamePaths.AdvisorData)
    {
    }

    public ImageStore(string baseDir)
    {
        _imageDir = Path.Combine(baseDir, "images");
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
    }

    public string? PathFor(string? artKey)
    {
        if (string.IsNullOrEmpty(artKey) || artKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        var path = Path.Combine(_imageDir, artKey + ".png");
        if (File.Exists(path))
            return path;
        Want(artKey);
        return null;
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
        _debounce?.Dispose();
    }
}
