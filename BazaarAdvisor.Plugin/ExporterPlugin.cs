using System;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 게임 안에서 현재 런 상태(데이·골드·보드·스태시·스킬·지금 고를 수 있는 카드)를 읽어
/// %LocalAppData%\BazaarAdvisor\state.json 으로 내보낸다. 추천 계산은 WPF 앱(BazaarAdvisor)이 한다.
/// 게임 규칙은 건드리지 않는다. 입력은 단축키(MenuHotkey)뿐: 숫자 = 자리 배치, Q W E R T = 선택지, F = 리롤, A = 보관함, D = 계속 · 나가기, 메인 메뉴 Q · D = 재개.
/// 메인 메뉴에 들어올 때 설정한 모드(일반 · 랭크 · 토너먼트)를 한 번 골라 둔다(StartPlayMode).
/// </summary>
[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class ExporterPlugin : BaseUnityPlugin
{
    public const string PluginGuid = "com.kyeongrok.bazaaradvisor.exporter";
    public const string PluginName = "BazaarAdvisor Exporter";
    public const string PluginVersion = "1.0.0";

    // 상태가 바뀌어도 0.5초 간격이면 앱 쪽 반응은 충분히 빠르다(매 프레임 직렬화는 낭비).
    private const float IntervalSeconds = 0.5f;

    private string _statePath = "";
    private string? _lastJson;
    private string? _lastError;
    private float _nextTime;
    private ArtExporter? _art;
    private ScoreOverlay? _overlay;
    private CombatExporter? _combat;
    private MenuHotkey? _hotkey;
    private StartPlayMode? _startMode;
    private RunMenu? _runMenu;

    private void Awake()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BazaarAdvisor");
        Directory.CreateDirectory(dir);
        _statePath = Path.Combine(dir, "state.json");
        _art = new ArtExporter(dir, message => Logger.LogWarning(message));
        _overlay = new ScoreOverlay(dir, message => Logger.LogWarning(message));
        _combat = new CombatExporter(dir, message => Logger.LogWarning(message));
        _runMenu = _overlay.RunMenu = new RunMenu(message => Logger.LogInfo(message));
        _hotkey = new MenuHotkey(message => Logger.LogWarning(message), _overlay);
        _hotkey.WatchesServer = ServerErrorWatch.Install(message => Logger.LogWarning(message));
        _startMode = new StartPlayMode(message => Logger.LogInfo(message), () => _overlay?.StartMode ?? "");
        Logger.LogInfo($"{PluginName} {PluginVersion} loaded → {_statePath}");
    }

    /// <summary>앱이 계산한 순위·점수를 선택지 카드 위에 그린다.</summary>
    private void OnGUI() => _overlay?.Draw();

    private void Update()
    {
        // 카드 그림은 매 프레임 한 장씩만 확인한다(로딩은 비동기).
        _art?.Tick();
        _overlay?.Tick();
        _combat?.Tick();
        _hotkey?.Tick();
        _startMode?.Tick();
        _runMenu?.Tick();

        if (Time.unscaledTime < _nextTime)
            return;
        _nextTime = Time.unscaledTime + IntervalSeconds;

        try
        {
            var json = StateSerializer.Serialize(_art is null ? null : _art.Request);
            if (json == _lastJson)
                return;

            // 앱이 쓰다 만 파일을 읽지 않도록 임시 파일에 쓰고 바꿔치기한다.
            var tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(_statePath))
                File.Replace(tmp, _statePath, null);
            else
                File.Move(tmp, _statePath);
            _lastJson = json;
            _lastError = null;
        }
        catch (Exception ex)
        {
            // 같은 오류를 매 0.5초마다 찍지 않는다.
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                Logger.LogWarning($"state export failed: {ex}");
            }
        }
    }
}
