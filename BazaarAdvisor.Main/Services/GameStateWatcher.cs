using System.IO;
using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

public interface IGameStateWatcher : IDisposable
{
    /// <summary>플러그인이 상태를 쓰는 파일(%LocalAppData%\BazaarAdvisor\state.json).</summary>
    string StatePath { get; }

    GameSnapshot? Current { get; }

    /// <summary>마지막으로 상태 파일이 바뀐 시각(로컬). 아직 없으면 null.</summary>
    DateTime? LastUpdated { get; }

    /// <summary>새 상태를 읽었을 때. 백그라운드 스레드에서 올라오므로 UI에서 쓸 땐 Dispatcher로 넘긴다.</summary>
    event Action<GameSnapshot>? SnapshotChanged;

    void Start();
}

/// <summary>
/// 플러그인이 내보내는 state.json을 지켜본다.
/// FileSystemWatcher가 이벤트를 놓치는 경우가 있어 1초 간격 폴링도 같이 돌린다(수정 시각이 바뀐 경우에만 다시 읽음).
/// </summary>
public sealed class GameStateWatcher : IGameStateWatcher
{
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private DateTime _lastWrite;

    public GameStateWatcher()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BazaarAdvisor", "state.json"))
    {
    }

    public GameStateWatcher(string statePath)
    {
        StatePath = statePath;
    }

    public string StatePath { get; }
    public GameSnapshot? Current { get; private set; }
    public DateTime? LastUpdated { get; private set; }

    public event Action<GameSnapshot>? SnapshotChanged;

    public void Start()
    {
        var dir = Path.GetDirectoryName(StatePath)!;
        Directory.CreateDirectory(dir);

        _watcher = new FileSystemWatcher(dir, Path.GetFileName(StatePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += (_, _) => TryRead();
        _watcher.Created += (_, _) => TryRead();
        _watcher.Renamed += (_, _) => TryRead();

        _timer = new Timer(_ => TryRead(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    private void TryRead()
    {
        GameSnapshot? snapshot;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(StatePath))
                    return;
                var write = File.GetLastWriteTimeUtc(StatePath);
                if (write == _lastWrite)
                    return;

                // 플러그인이 바꿔치기하는 순간과 겹치면 잠깐 못 읽을 수 있다. 다음 폴링에서 다시 시도한다.
                string json;
                using (var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    json = reader.ReadToEnd();

                snapshot = Parse(json);
                if (snapshot is null)
                    return;
                _lastWrite = write;
                Current = snapshot;
                LastUpdated = write.ToLocalTime();
            }
            catch (IOException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    public static GameSnapshot? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<GameSnapshot>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _timer?.Dispose();
    }
}
