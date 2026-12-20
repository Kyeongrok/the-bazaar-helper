using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 앱(BazaarAdvisor)이 계산한 선택지 순위·점수를 게임 화면의 카드 위에 배지로 그린다.
/// 앱이 %LocalAppData%\BazaarAdvisor\overlay.txt 에 한 줄에 한 장씩 쓴다:
/// 카드 InstanceId \t 순위 \t 판정 \t 색(#RRGGBB) \t 점수 \t 한 줄 요약.
/// 읽기·그리기만 하고 게임 입력은 건드리지 않는다.
/// </summary>
internal sealed class ScoreOverlay
{
    private sealed class Badge
    {
        public string Id = "";
        public string Rank = "";
        public string Verdict = "";
        public Color Color = Color.gray;
        public string Score = "";
        public string Summary = "";
    }

    /// <summary>화면 좌우에 띄우는 창(선택지 추천 · 배치 · 상대). 끌어서 옮기면 위치를 기억한다.</summary>
    private sealed class Panel
    {
        public string Key = "";
        public string Title = "";
        public string Body = "";

        /// <summary>설명을 접어도 늘 보이는 첫 줄(이번 상대: 승패).</summary>
        public string Lead = "";

        /// <summary>Body 줄 번호 → 마우스를 올리면 뜨는 설명(전리품).</summary>
        public Dictionary<int, string> Tips = new();
    }

    /// <summary>줄 뒤에 "\u001F 설명"(줄바꿈은 \u001E)이 붙어 오면 떼어 Tips 에 둔다.</summary>
    private static Panel SplitTips(Panel panel)
    {
        if (panel.Body.IndexOf('\u001F') < 0)
            return panel;
        var lines = panel.Body.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var cut = lines[i].IndexOf('\u001F');
            if (cut < 0)
                continue;
            panel.Tips[i] = lines[i].Substring(cut + 1).Replace('\u001E', '\n');
            lines[i] = lines[i].Substring(0, cut);
        }
        panel.Body = string.Join("\n", lines);
        return panel;
    }

    private string? _tipPending;
    private Vector2 _tipPendingAt;
    private string? _tipShown;
    private Vector2 _tipAt;
    private GUIStyle? _tipWindow;

    private const float RefreshSeconds = 0.5f;
    private List<Panel> _panels = new();

    /// <summary>앱 설정: 배경 불투명도(0.1~1), 배지 위치(top · above · middle · bottom).</summary>
    private float _opacity = 0.9f;
    private string _position = "top";

    /// <summary>글자 크기 배율(앱 설정). 바뀌면 글꼴 · 스타일을 다시 만든다.</summary>
    private float _fontScale = 1f;

    /// <summary>배치 추천 그림 크기 배율(앱 설정). 배치 창 폭이 이만큼 넓어진다.</summary>
    private float _boardScale = 1f;
    private Texture2D? _panelBack;

    /// <summary>배치 추천 창의 그림: 추천 보드 왼쪽부터(그림 경로, 이름, 칸 수, "up"/"move"/"").</summary>
    private sealed class BoardSlot
    {
        public string Path = "";
        public string Name = "";
        public int Width = 1;
        public string Mark = "";
    }

    private List<BoardSlot> _board = new();

    /// <summary>창 안에 그릴 카드 그림 줄(목표 빌드 "찾아야 할 것" …): 창 키 → (머리글, 카드들). "#icons \t 키 \t 머리글 \t 경로|이름|칸|표시 …".</summary>
    private Dictionary<string, (string Caption, List<BoardSlot> Cards)> _icons = new();

    /// <summary>리롤 버튼 아래에 그릴 "리롤하면 나올 수 있는 것"(#reroll).</summary>
    private (string Caption, List<BoardSlot> Cards)? _reroll;

    /// <summary>앱 설정 "게임 안에서 단축키 쓰기"(끄면 오버레이 파일에 "#hotkeys 0").</summary>
    public bool HotkeysEnabled { get; private set; } = true;

    /// <summary>앱 설정의 단축키 지정(동작 id → [주, 보조] Unity Key 이름). null 이면 기본 키.</summary>
    public Dictionary<string, string[]>? KeyBindings { get; private set; }

    /// <summary>배지에 붙일 키 이름(주 키, 없으면 보조 키).</summary>
    public string KeyLabel(string action, string fallback)
    {
        if (KeyBindings is null || !KeyBindings.TryGetValue(action, out var k))
            return fallback;
        var key = k.FirstOrDefault(x => x.Length > 0) ?? "";
        return key.StartsWith("Digit") ? key.Substring(5) : key.StartsWith("Numpad") && key.Length == 7 ? "N" + key.Substring(6) : key;
    }

    /// <summary>창 하나에 붙는 그림 줄들: 키가 창 키이거나 "창 키#번호"(선택지마다 한 줄, 번호 순).</summary>
    private IEnumerable<(string Caption, List<BoardSlot> Cards)> IconRows(string panelKey) =>
        _icons.Where(kv => kv.Key == panelKey || kv.Key.StartsWith(panelKey + "#", StringComparison.Ordinal))
            .OrderBy(kv => kv.Key.Length).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Value);

    /// <summary>배치 창 상태("best" 지금이 가장 좋음 / "change" 바꾸면 좋아짐)와 30초 총 피해 줄.</summary>
    private string _boardState = "";
    private string _boardText = "";
    /// <summary>앱이 따로 보낸 머리줄("30초 총 피해 A → B")과 내역(속성 | 이름 | 값) — 아이콘 · 색으로 그린다.</summary>
    private string _boardHead = "";

    /// <summary>배치 창 복사 버튼이 클립보드에 넣을 보고서(앱의 "복사"와 같은 글).</summary>
    private string _copy = "";
    private float _copiedAt = -10f;

    /// <summary>배치 창 누적 피해 선그래프(0~30초): 이름, 색, 초마다 값.</summary>
    private List<(string Label, Color Color, List<float> Values)> _curves = new();

    /// <summary>이번 상대 창 남은 체력(%) 선그래프: 나 · 상대.</summary>
    private List<(string Label, Color Color, List<float> Values)> _oppCurves = new();

    private float CurveHeight(float width) => _curves.Count > 0 ? Mathf.Max(80f, width * 0.32f) : 0f;
    private float OppCurveHeight(float width) => _oppCurves.Count > 0 ? Mathf.Max(100f, width * 0.36f) : 0f;

    /// <summary>
    /// 선그래프. 누적 피해(배치 창): 10 · 20 · 30초 눈금, 범례에 10 · 30초 값.
    /// 체력(이번 상대 창, percent): 0~100%, 초 눈금은 길이에 맞춰, 범례에 쓰러지는 시각.
    /// </summary>
    private void DrawCurves(Rect area) => DrawCurves(area, _curves, false);

    private void DrawCurves(Rect area, List<(string Label, Color Color, List<float> Values)> curves, bool percent)
    {
        if (curves.Count == 0)
            return;
        var max = percent ? 100f : 1f;
        var seconds = 1;
        foreach (var c in curves)
        {
            seconds = Mathf.Max(seconds, c.Values.Count - 1);
            if (!percent)
                foreach (var v in c.Values)
                    max = Mathf.Max(max, v);
        }
        var line = _body!.CalcHeight(new GUIContent("가"), 100f);
        // 범례를 먼저 재서 창 폭을 넘으면 다음 줄로 내린다(글자가 그래프 · 눈금과 겹치지 않게 — 사용자 요청).
        var legend = new GUIStyle(_body) { wordWrap = false };
        var items = new List<(Color Color, string Text, float Width)>();
        foreach (var c in curves)
        {
            var dead = c.Values.FindIndex(v => v <= 0f);
            var value = percent
                ? (dead >= 0 ? $"{dead}초에 쓰러짐" : $"{seconds}초에 {c.Values[c.Values.Count - 1]:0}%")
                : $"10초 {c.Values[Mathf.Min(10, c.Values.Count - 1)]:N0} · {c.Values.Count - 1}초 {c.Values[c.Values.Count - 1]:N0}";
            var text = $"<color=#{ColorUtility.ToHtmlStringRGB(c.Color)}>{c.Label} {value}</color>";
            items.Add((c.Color, text, legend.CalcSize(new GUIContent(text)).x));
        }
        var spots = new List<(float X, int Row)>();
        var lx0 = area.x + 2;
        var row = 0;
        foreach (var it in items)
        {
            if (lx0 > area.x + 2 && lx0 + 18 + it.Width > area.xMax)
            {
                row++;
                lx0 = area.x + 2;
            }
            spots.Add((lx0, row));
            lx0 += 18 + it.Width + 16;
        }
        var legendHeight = (row + 1) * line;
        // 범례가 두 줄 이상이면 그래프를 위에, 범례는 x축 눈금 아래에(사용자 "두 줄로 추천이 나오는 경우 그래프는 위쪽에").
        var legendBelow = row > 0;
        var plot = legendBelow
            ? new Rect(area.x + 2, area.y + 2, area.width - 4, area.height - legendHeight - line - 8)
            : new Rect(area.x + 2, area.y + legendHeight + 4, area.width - 4, area.height - legendHeight - line - 6);
        var legendTop = legendBelow ? plot.yMax + line + 4 : area.y;
        Fill(plot, new Color(0f, 0f, 0f, 0.35f));
        var grid = new Color(1f, 1f, 1f, 0.15f);
        var tick = new GUIStyle(_body) { alignment = TextAnchor.UpperCenter, wordWrap = false };
        var secStep = seconds <= 15 ? 5 : seconds <= 40 ? 10 : 20;
        for (var sec = secStep; sec <= seconds; sec += secStep)
        {
            var x = plot.x + plot.width * sec / seconds;
            Fill(new Rect(x - 0.5f, plot.y, 1f, plot.height), grid);
            GUI.Label(new Rect(x - (sec + secStep > seconds ? 60 : 30), plot.yMax + 1, 60, line), $"{sec}초", tick);
        }
        // y축 눈금: 1 · 2 · 5 × 10ⁿ 간격으로 2~4줄, 값은 왼쪽 안쪽에(사용자 요청 "y축 눈금").
        var raw = max / 3f;
        var mag = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(raw, 1f))));
        var step = raw / mag <= 1f ? mag : raw / mag <= 2f ? 2 * mag : raw / mag <= 5f ? 5 * mag : 10 * mag;
        // 눈금 값은 줄 바로 아래(그래프 안쪽)에: 맨 위 100% 가 범례와 겹치지 않는다.
        var ytick = new GUIStyle(_body) { alignment = TextAnchor.UpperLeft, wordWrap = false };
        for (var v = step; v <= max * 1.001f; v += step)
        {
            var y = plot.yMax - plot.height * v / max;
            Fill(new Rect(plot.x, y - 0.5f, plot.width, 1f), grid);
            if (y + line > plot.yMax)
                continue;
            var text = percent ? $"{v:0}%" : v >= 10000 ? $"{v / 1000f:0.#}k" : $"{v:N0}";
            GUI.Label(new Rect(plot.x + 3, y + 1, 80, line), $"<color=#AAAAAA>{text}</color>", ytick);
        }
        for (var i = 0; i < items.Count; i++)
        {
            var ly = legendTop + spots[i].Row * line;
            Fill(new Rect(spots[i].X, ly + line * 0.5f - 1.5f, 14, 3), items[i].Color);
            GUI.Label(new Rect(spots[i].X + 18, ly, items[i].Width + 4, line), items[i].Text, legend);
        }
        foreach (var c in curves)
        {
            Vector2 P(int i) => new Vector2(plot.x + plot.width * i / (float)seconds,
                plot.yMax - plot.height * Mathf.Clamp01(c.Values[i] / max));
            for (var i = 1; i < c.Values.Count; i++)
                Line(P(i - 1), P(i), c.Color, 2.5f);
        }
        DrawCurveHover(plot, curves, seconds, max, percent, line);
    }

    /// <summary>
    /// 그래프 위에 마우스를 올리면 그 초의 세로줄과 값 툴팁. 선이 둘이면 차이(누적 피해는 %, 체력은 %p)도
    /// (사용자 "배치 추천 라인그래프에 마우스 오버 하면 툴팁으로 둘 차이 몇% 나는지").
    /// </summary>
    private void DrawCurveHover(Rect plot, List<(string Label, Color Color, List<float> Values)> curves, int seconds, float max, bool percent, float line)
    {
        var mouse = Event.current.mousePosition;
        if (!plot.Contains(mouse) || seconds <= 0)
            return;
        var sec = Mathf.Clamp(Mathf.RoundToInt((mouse.x - plot.x) / plot.width * seconds), 0, seconds);
        var x = plot.x + plot.width * sec / seconds;
        Fill(new Rect(x - 0.5f, plot.y, 1f, plot.height), new Color(1f, 1f, 1f, 0.6f));
        string Value(float v) => percent ? $"{v:0}%" : $"{v:N0}";
        float At(List<float> values) => values[Mathf.Min(sec, values.Count - 1)];
        var rows = new List<string> { $"<b>{sec}초</b>" };
        foreach (var c in curves)
        {
            var v = At(c.Values);
            var dot = $"<color=#{ColorUtility.ToHtmlStringRGB(c.Color)}>●</color>";
            Vector2 point = new Vector2(x, plot.yMax - plot.height * Mathf.Clamp01(v / max));
            Fill(new Rect(point.x - 3, point.y - 3, 6, 6), c.Color);
            rows.Add($"{dot} {c.Label} {Value(v)}");
        }
        if (curves.Count == 2)
        {
            float a = At(curves[0].Values), b = At(curves[1].Values);
            string diff;
            if (percent)
                diff = $"{b - a:+0;-0;0}%p";
            else if (a > 0f)
                diff = $"{(b - a) / a * 100f:+0.0;-0.0;0}%";
            else
                diff = b > 0f ? "새로 생김" : "0%";
            var color = percent ? "#E3B341" : Mathf.Approximately(a, b) ? "#CCCCCC" : b > a ? "#7EE787" : "#FF7B72";
            rows.Add($"차이 <color={color}><b>{diff}</b></color> ({curves[1].Label} − {curves[0].Label} {(b - a >= 0 ? "+" : "")}{Value(b - a)})");
        }
        var style = new GUIStyle(_body) { wordWrap = false, richText = true };
        var text = string.Join("\n", rows);
        var size = style.CalcSize(new GUIContent(text));
        var w = size.x + 12;
        var h = size.y + 8;
        var bx = x + 10 + w > plot.xMax ? x - 10 - w : x + 10;
        var by = Mathf.Clamp(mouse.y - h - 6, plot.y, Mathf.Max(plot.y, plot.yMax - h));
        var box = new Rect(Mathf.Max(plot.x, bx), by, w, h);
        Fill(box, new Color(0.05f, 0.05f, 0.06f, 0.92f));
        GUI.Label(new Rect(box.x + 6, box.y + 4, size.x + 2, size.y), text, style);
    }

    /// <summary>두 점을 잇는 굵은 선(IMGUI 엔 선 그리기가 없어 회전한 네모로).</summary>
    private void Line(Vector2 a, Vector2 b, Color color, float width)
    {
        var d = b - a;
        var len = d.magnitude;
        if (len < 0.01f)
            return;
        var matrix = GUI.matrix;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
        Fill(new Rect(a.x, a.y - width / 2, len + 0.5f, width), color);
        GUI.matrix = matrix;
    }
    private List<(string Attr, string Label, string Value)> _boardStats = new();

    /// <summary>바꾸라고 할 때 지금 보드(그림)와 그 내역: 추천과 나란히 비교한다.</summary>
    private List<BoardSlot> _boardNow = new();
    private List<(string Attr, string Label, string Value)> _boardStatsNow = new();
    private readonly Dictionary<string, Texture2D?> _textures = new();

    /// <summary>설명을 펼친 창(제목 아래 "설명" 단추로 연다). 배치 창은 처음엔 그림만.</summary>
    private readonly HashSet<string> _expanded = new() { "options" };
    private readonly Dictionary<string, Rect> _layout = new();
    private readonly string _layoutPath;
    private bool _layoutDirty;
    private GUIStyle? _window;
    private GUIStyle? _body;
    private GUIStyle? _caption;

    private readonly string _path;
    private readonly string _busyPath;
    private DateTime _busyFileTime;
    private readonly Action<string> _warn;
    private DateTime _fileTime;
    private List<Badge> _badges = new();
    private string _bottom = "";
    private string _bottom2 = "";
    private readonly Dictionary<string, CardController> _cards = new();
    private HashSet<string> _stash = new();
    private HashSet<string> _mine = new();
    private bool _stashOpen;
    private float _nextRefresh;
    private string? _lastError;

    private GUIStyle? _title;
    private GUIStyle? _summary;
    private GUIStyle? _line;
    private GUIStyle? _line2;
    private Texture2D? _white;

    public ScoreOverlay(string folder, Action<string> warn)
    {
        _path = Path.Combine(folder, "overlay.txt");
        _busyPath = Path.Combine(folder, "overlay-busy.txt");
        _layoutPath = Path.Combine(folder, "overlay-layout.txt");
        _warn = warn;
        KeywordIcons.Log = warn;
        LoadLayout();
    }

    /// <summary>Update 에서 부른다: 0.5초마다 파일과 화면의 카드 목록을 다시 읽는다.</summary>
    public void Tick()
    {
        if (Time.unscaledTime < _nextRefresh)
            return;
        _nextRefresh = Time.unscaledTime + RefreshSeconds;
        try
        {
            ReadFile();
            ReadBusyFile();
            _cards.Clear();
            _stashOpen = false;
            if (_badges.Count == 0)
                return; // 요약 줄은 카드 위치가 필요 없다.
            var camera = Camera.main;
            foreach (var controller in UnityEngine.Object.FindObjectsOfType<CardController>())
            {
                var data = controller != null ? controller.CardData : null;
                if (data == null || !controller!.isActiveAndEnabled)
                    continue;
                var id = data.InstanceId.Value;
                _cards[id] = controller;
                // 보관함 카드가 화면 안에 보이면 보관함이 열린 것.
                if (!_stashOpen && camera != null && _stash.Contains(id) && ScreenRect(camera, controller) is Rect r &&
                    r.center.x > 0 && r.center.x < Screen.width && r.center.y > 0 && r.center.y < Screen.height)
                    _stashOpen = true;
            }
            _lastError = null;
        }
        catch (Exception ex)
        {
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                _warn($"overlay refresh failed: {ex}");
            }
        }
    }

    /// <summary>앱이 계산하는 동안 쓰는 지금 단계(overlay-busy.txt: "단계\t상세(줄바꿈 \u001E)"). 비면 상세 없음.</summary>
    private void ReadBusyFile()
    {
        if (!File.Exists(_busyPath))
        {
            _busyHead = _busyDetail = "";
            return;
        }
        var time = File.GetLastWriteTimeUtc(_busyPath);
        if (time == _busyFileTime)
            return;
        _busyFileTime = time;
        var text = File.ReadAllText(_busyPath, Encoding.UTF8);
        var tab = text.IndexOf('\t');
        _busyHead = tab < 0 ? text.Trim() : text.Substring(0, tab);
        _busyDetail = tab < 0 ? "" : text.Substring(tab + 1).Replace('\u001E', '\n');
    }

    private void ReadFile()
    {
        if (!File.Exists(_path))
        {
            _badges = new List<Badge>();
            _panels = new List<Panel>();
            _bottom = _bottom2 = "";
            return;
        }
        var time = File.GetLastWriteTimeUtc(_path);
        if (time == _fileTime)
            return;
        _fileTime = time;

        var badges = new List<Badge>();
        string summary = "", summary2 = "";
        HashSet<string> stash = new(), mine = new();
        var panels = new List<Panel>();
        var board = new List<BoardSlot>();
        var icons = new Dictionary<string, (string, List<BoardSlot>)>();
        (string Caption, List<BoardSlot> Cards)? reroll = null;
        var hotkeys = true;
        var busy = "";
        var rerollBest = "";
        var exitBest = false;
        Dictionary<string, string[]>? keys = null;
        string boardState = "", boardText = "", boardHead = "", copy = "";
        var curves = new List<(string Label, Color Color, List<float> Values)>();
        var oppCurves = new List<(string Label, Color Color, List<float> Values)>();
        var boardStats = new List<(string, string, string)>();
        var boardStatsNow = new List<(string, string, string)>();
        var boardNow = new List<BoardSlot>();
        foreach (var line in File.ReadAllLines(_path, Encoding.UTF8))
        {
            var parts = line.Split('\t');
            // "#summary \t 지금 보드 30초: … \t 추천 배치로 바꾸면 …" → 화면 아래쪽 가운데.
            if (parts[0] == "#stash" || parts[0] == "#mine")
            {
                var ids = new HashSet<string>();
                for (var i = 1; i < parts.Length; i++)
                    if (parts[i].Length > 0)
                        ids.Add(parts[i]);
                if (parts[0] == "#stash") stash = ids; else mine = ids;
                continue;
            }
            if (parts[0] == "#copy")
            {
                // 앱의 "복사" 보고서(줄바꿈은 \u001F 로 보냄).
                copy = parts.Length > 1 ? parts[1].Replace('\u001F', '\n') : "";
                continue;
            }
            if (parts[0] == "#oppcurve")
            {
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 3)
                        continue;
                    var values = new List<float>();
                    foreach (var v in f[2].Split(','))
                        values.Add(float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : 0f);
                    ColorUtility.TryParseHtmlString(f[1], out var col);
                    if (values.Count > 1)
                        oppCurves.Add((f[0], col, values));
                }
                continue;
            }
            if (parts[0] == "#boardcurve")
            {
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 3)
                        continue;
                    var values = new List<float>();
                    foreach (var v in f[2].Split(','))
                        values.Add(float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : 0f);
                    ColorUtility.TryParseHtmlString(f[1], out var col);
                    if (values.Count > 1)
                        curves.Add((f[0], col, values));
                }
                continue;
            }
            if (parts[0] == "#boardhead")
            {
                boardHead = parts.Length > 1 ? parts[1] : "";
                continue;
            }
            if (parts[0] == "#boardstats" || parts[0] == "#boardstatsnow")
            {
                var target = parts[0] == "#boardstats" ? boardStats : boardStatsNow;
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length >= 3)
                        target.Add((f[0], f[1], f[2]));
                }
                continue;
            }
            if (parts[0] == "#boardnow")
            {
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 3)
                        continue;
                    boardNow.Add(new BoardSlot
                    {
                        Path = f[0],
                        Name = f[1],
                        Width = int.TryParse(f[2], out var w) ? Mathf.Clamp(w, 1, 3) : 1,
                        Mark = f.Length > 3 ? f[3] : "",
                    });
                }
                continue;
            }
            if (parts[0] == "#boardinfo")
            {
                boardState = parts.Length > 1 ? parts[1] : "";
                boardText = parts.Length > 2 ? parts[2] : "";
                continue;
            }
            if (parts[0] == "#exitbest")
            {
                exitBest = true;
                continue;
            }
            if (parts[0] == "#rerollbest")
            {
                rerollBest = parts.Length > 1 ? parts[1] : "+";
                continue;
            }
            if (parts[0] == "#busy")
            {
                busy = parts.Length > 1 ? parts[1] : "";
                continue;
            }
            if (parts[0] == "#keys")
            {
                var map = new Dictionary<string, string[]>();
                foreach (var part in parts.Skip(1))
                {
                    var eq = part.IndexOf('=');
                    if (eq > 0)
                        map[part.Substring(0, eq)] = part.Substring(eq + 1).Split(',');
                }
                keys = map;
                continue;
            }
            if (parts[0] == "#hotkeys")
            {
                hotkeys = parts.Length < 2 || parts[1] != "0";
                continue;
            }
            if (parts[0] == "#reroll")
            {
                var cards = new List<BoardSlot>();
                for (var i = 2; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 3)
                        continue;
                    cards.Add(new BoardSlot { Path = f[0], Name = f[1], Width = int.TryParse(f[2], out var w) ? Mathf.Clamp(w, 1, 3) : 1, Mark = f.Length > 3 ? f[3] : "" });
                }
                if (cards.Count > 0)
                    reroll = (parts.Length > 1 ? parts[1] : "", cards);
                continue;
            }
            if (parts[0] == "#icons")
            {
                if (parts.Length >= 3 && parts[1].Length > 0)
                {
                    var cards = new List<BoardSlot>();
                    for (var i = 3; i < parts.Length; i++)
                    {
                        var f = parts[i].Split('|');
                        if (f.Length < 3)
                            continue;
                        cards.Add(new BoardSlot
                        {
                            Path = f[0],
                            Name = f[1],
                            Width = int.TryParse(f[2], out var w) ? Mathf.Clamp(w, 1, 3) : 1,
                            Mark = f.Length > 3 ? f[3] : "",
                        });
                    }
                    if (cards.Count > 0)
                        icons[parts[1]] = (parts[2], cards);
                }
                continue;
            }
            if (parts[0] == "#board")
            {
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 4)
                        continue;
                    board.Add(new BoardSlot
                    {
                        Path = f[0],
                        Name = f[1],
                        Width = int.TryParse(f[2], out var w) ? Mathf.Clamp(w, 1, 3) : 1,
                        Mark = f[3],
                    });
                }
                continue;
            }
            if (parts[0] == "#style")
            {
                if (parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var o))
                    _opacity = Mathf.Clamp(o, 0.1f, 1f);
                if (parts.Length > 2 && parts[2].Length > 0)
                    _position = parts[2];
                if (parts.Length > 3 && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fs) &&
                    Mathf.Abs(Mathf.Clamp(fs, 0.6f, 2f) - _fontScale) > 0.001f)
                {
                    _fontScale = Mathf.Clamp(fs, 0.6f, 2f);
                    _title = null; // EnsureStyles 가 새 크기로 다시 만든다.
                    _panelBack = null;
                }
                if (parts.Length > 4 && float.TryParse(parts[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bs))
                    _boardScale = Mathf.Clamp(bs, 1f, 3f);
                continue;
            }
            if (parts[0] == "#panel")
            {
                // 이번 상대 창: 첫 줄(승패)은 늘 보이고 나머지는 접어 둔다.
                if (parts.Length >= 3 && parts[1].Length > 0)
                    panels.Add(SplitTips(parts[1] == "opponent" && parts.Length >= 4
                        ? new Panel { Key = parts[1], Title = parts[2], Lead = parts[3], Body = string.Join("\n", parts, 4, parts.Length - 4) }
                        : new Panel
                        {
                            Key = parts[1],
                            Title = parts[2],
                            Body = string.Join("\n", parts, 3, parts.Length - 3),
                        }));
                continue;
            }
            if (parts[0] == "#summary")
            {
                summary = parts.Length > 1 ? parts[1] : "";
                summary2 = parts.Length > 2 ? parts[2] : "";
                continue;
            }
            if (parts.Length < 6 || parts[0].Length == 0)
                continue;
            badges.Add(new Badge
            {
                Id = parts[0],
                Rank = parts[1],
                Verdict = parts[2],
                Color = ColorUtility.TryParseHtmlString(parts[3], out var c) ? c : Color.gray,
                Score = parts[4],
                Summary = parts[5],
            });
        }
        _badges = badges;
        _panels = panels;
        _board = board;
        _icons = icons;
        _reroll = reroll;
        HotkeysEnabled = hotkeys;
        _busy = busy;
        RerollBest = rerollBest;
        ExitBest = exitBest;
        KeyBindings = keys;
        _boardState = boardState;
        _boardText = boardText;
        _boardHead = boardHead;
        _copy = copy;
        _curves = curves;
        _oppCurves = oppCurves;
        _boardStats = boardStats;
        _boardStatsNow = boardStatsNow;
        _boardNow = boardNow;
        _stash = stash;
        _mine = mine;
        _bottom = summary;
        _bottom2 = summary2;
    }

    /// <summary>OnGUI 에서 부른다.</summary>
    public void Draw()
    {
        // 창은 끌기(마우스 이벤트)도 받아야 해서 모든 이벤트에서 그린다. 배지·요약은 Repaint 때만.
        if (_panels.Count > 0)
        {
            EnsureStyles();
            DrawPanels();
        }
        // 리롤 후보 창: 끌어서 옮길 수 있게(사용자 "리롤 오버레이는 지금 겹치는데 내가 이동 못 시키나") 모든 이벤트에서.
        if (_reroll is { } rr)
        {
            EnsureStyles();
            DrawReroll(rr.Caption, rr.Cards);
        }
        if (Event.current.type != EventType.Repaint)
            return;
        if (_bottom.Length > 0)
        {
            EnsureStyles();
            DrawSummary();
        }
        if (HotkeysEnabled)
        {
            EnsureStyles();
            DrawKeyHints();
        }
        if (_badges.Count == 0 || _cards.Count == 0)
            return;
        var camera = Camera.main;
        if (camera == null)
            return;
        EnsureStyles();

        foreach (var badge in _badges)
        {
            if (!_cards.TryGetValue(badge.Id, out var card) || card == null || !card.isActiveAndEnabled)
                continue;
            // 보관함이 열려 있으면 그 뒤에 가려진 상점·선택지 카드 배지는 숨긴다(내 카드 배지만).
            if (_stashOpen && !_mine.Contains(badge.Id))
                continue;
            if (ScreenRect(camera, card) is not Rect rect)
                continue;

            // 한 줄: "1 추천 16.5 +1647" (마지막 값은 작게, 판정 색 없이).
            // 고르기 단축키(Q W E R T = 1~5번)가 켜져 있으면 번호 앞에 그 키를 붙인다: "[Q] 1 추천 …".
            var pickable = !_mine.Contains(badge.Id) || TheBazaar.AppState.CurrentState is TheBazaar.PedestalState;
            var keyName = HotkeysEnabled && pickable && int.TryParse(badge.Rank, out var r) && r is >= 1 and <= 10
                ? KeyLabel($"choice{r}", "QWERTYUIOP"[r - 1].ToString()) : "";
            // 1순위는 추천 고르기 키(N)도 같이: "[N·Q]".
            if (keyName.Length > 0 && badge.Rank == "1" && RerollBest.Length == 0 && !ExitBest && KeyLabel("recommend", "N") is { Length: > 0 } rec && rec != keyName)
                keyName = $"{rec}·{keyName}";
            var key = keyName.Length > 0 ? $"[{keyName}] " : "";
            // 판정 글자(추천 · 보통 · 패스)는 빼고 색으로만(사용자 "겹치는데 추천, 보통, 패스 이런건 빼 색으로 알 수 있으니").
            var title = $"{key}{badge.Rank} {badge.Score}";
            var titleSize = _title!.CalcSize(new GUIContent(title));
            var extraSize = badge.Summary.Length > 0 ? _summary!.CalcSize(new GUIContent(badge.Summary)) : Vector2.zero;
            // 카드 폭보다 넓으면 작은 값(+61)은 뺀다: 옆 카드 배지와 겹치지 않게.
            if (extraSize.x > 0 && titleSize.x + 8 + extraSize.x + 16 > rect.width + 8)
                extraSize = Vector2.zero;
            var gap = extraSize.x > 0 ? 8 : 0;
            var width = titleSize.x + gap + extraSize.x + 16;
            var height = Mathf.Max(titleSize.y, extraSize.y) + 6;

            // 위치(설정): 카드 윗변에 걸침(기본) · 카드 위 바깥(수치 안 가림) · 가운데 · 카드 아래.
            var y = _position switch
            {
                "above" => rect.yMin - height - 4,
                "middle" => rect.center.y - height / 2,
                "bottom" => rect.yMax + 2,
                _ => rect.yMin - height * 0.6f,
            };
            var box = new Rect(rect.center.x - width / 2, y, width, height);
            box.x = Mathf.Clamp(box.x, 2, Screen.width - width - 2);
            box.y = Mathf.Clamp(box.y, 2, Screen.height - height - 2);

            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2),
                new Color(badge.Color.r, badge.Color.g, badge.Color.b, Mathf.Min(1f, _opacity + 0.1f)));
            Fill(box, new Color(badge.Color.r * 0.55f, badge.Color.g * 0.55f, badge.Color.b * 0.55f, _opacity));
            var x = box.x + 7;
            GUI.Label(new Rect(x, box.y, titleSize.x + 2, box.height), title, _title);
            if (extraSize.x > 0)
                GUI.Label(new Rect(x + titleSize.x + gap, box.y, extraSize.x + 2, box.height), badge.Summary, _summary);
        }
    }

    private void DrawPanels()
    {
        // 창 배경 불투명도가 바뀌면 배경 텍스처를 다시 만든다.
        if (_panelBack == null || Mathf.Abs(_panelBack.GetPixel(0, 0).a - _opacity) > 0.01f)
        {
            _panelBack = new Texture2D(1, 1);
            _panelBack.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, _opacity));
            _panelBack.Apply();
            _window!.normal.background = _panelBack;
            _window.onNormal.background = _panelBack;
        }
        for (var i = 0; i < _panels.Count; i++)
        {
            var panel = _panels[i];
            if (!_layout.TryGetValue(panel.Key, out var rect))
                rect = DefaultRect(panel.Key, i);
            // 배치 창은 그림 크기 설정만큼 넓힌다(화면 밖으로 나가면 안쪽으로 당긴다).
            if (panel.Key == "placement" && _board.Count > 0)
            {
                rect.width = Mathf.Min(Screen.width * 0.175f * _boardScale, Screen.width * 0.95f);
                _boardInner = rect.width - 16;
                // 그래프는 그림 오른쪽에(사용자 "그래프는 이미지 오른쪽에 … 아래로 너무 길어"): 창을 그만큼 넓힌다.
                if (SideCurves)
                    rect.width = Mathf.Min(rect.width + SideCurveWidth() + 10 + SideStatsWidth() + 10, Screen.width * 0.95f);
                rect.x = Mathf.Min(rect.x, Screen.width - rect.width);
            }
            // 높이는 내용에 맞춘다(폭은 그대로): 그림 줄 + 설명 단추 + (펼쳤으면) 설명.
            var inner = rect.width - 16;
            var height = _window!.padding.top + 12 + ButtonHeight();
            if (panel.Key == "placement" && _board.Count > 0)
                height += BoardRowHeight() + 4;
            if (panel.Key == "placement" && _busy == "sim" && _busyOpen && _busyDetail.Length > 0)
                height += _body!.CalcHeight(new GUIContent(_busyDetail), inner) + 6;
            // 지금 배치(그림 + 내역)와 "지금 / 추천" 머리글 두 줄.
            if (panel.Key == "placement" && Compare)
                height += BoardHeight(_boardInner) + 4 + StatsHeight(inner, _boardStatsNow) + 4 + 2 * (_body!.CalcHeight(new GUIContent("지금"), inner) + 2);
            if (panel.Key == "placement" && UseStats)
                height += SideCurves ? 0 : (_curves.Count > 0 ? CurveHeight(inner) : _body!.CalcHeight(new GUIContent(_boardHead), inner)) + StatsHeight(inner) + 4;
            else if (panel.Key == "placement" && _boardText.Length > 0)
                height += _body!.CalcHeight(new GUIContent(_boardText), inner) + 2;
            if (panel.Lead.Length > 0)
                height += _body!.CalcHeight(new GUIContent(panel.Lead), inner) + 2;
            if (panel.Key == "opponent" && _oppCurves.Count > 0)
                height += OppCurveHeight(inner) + 4;
            foreach (var iconRow in IconRows(panel.Key))
                height += _body!.CalcHeight(new GUIContent(iconRow.Caption), inner) + IconsHeight(iconRow.Cards, inner) + 4;
            if (_expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0))
                height += _body!.CalcHeight(new GUIContent(panel.Body), inner);
            if (_collapsed.Contains(panel.Key))
                height = _window!.padding.top + 4;
            rect.height = Mathf.Min(height, Screen.height * 0.9f);
            var size = rect.size;
            var moved = GUI.Window(0x5BA2A0 + i, rect, id => DrawPanel(panel, size), panel.Title, _window);
            moved.x = Mathf.Clamp(moved.x, 0, Screen.width - 40);
            moved.y = Mathf.Clamp(moved.y, 0, Screen.height - 30);
            if (moved.x != rect.x || moved.y != rect.y)
                _layoutDirty = true;
            _layout[panel.Key] = moved;
        }
        if (_layoutDirty && Event.current.type == EventType.MouseUp)
            SaveLayout();
        DrawTip();
    }

    /// <summary>전리품 줄에 마우스를 올리면 그 설명을 맨 위 창으로(창 안 콜백은 그리기 끝에 돌아 한 프레임 늦게 보인다).</summary>
    private void DrawTip()
    {
        if (Event.current.type == EventType.Layout)
        {
            _tipShown = _tipPending;
            _tipAt = _tipPendingAt;
            _tipPending = null;
        }
        if (_tipShown == null)
            return;
        if (_tipWindow == null)
        {
            var back = new Texture2D(1, 1);
            back.SetPixel(0, 0, new Color(0.03f, 0.03f, 0.05f, 0.97f));
            back.Apply();
            _tipWindow = new GUIStyle(GUI.skin.box) { padding = new RectOffset(0, 0, 0, 0), border = new RectOffset(0, 0, 0, 0) };
            _tipWindow.normal.background = back;
            _tipWindow.onNormal.background = back;
        }
        var text = _tipShown;
        var w = Mathf.Min(Screen.width * 0.3f, 520f * Mathf.Max(1f, Screen.height / 1080f) * _fontScale);
        var h = _body!.CalcHeight(new GUIContent(text), w - 16) + 16;
        var x = _tipAt.x + 18 + w > Screen.width ? _tipAt.x - 18 - w : _tipAt.x + 18;
        var y = Mathf.Clamp(_tipAt.y + 18, 0, Mathf.Max(0, Screen.height - h));
        const int id = 0x5BA2FF;
        GUI.Window(id, new Rect(Mathf.Max(0, x), y, w, h), _ => GUI.Label(new Rect(8, 8, w - 16, h - 16), text, _body), GUIContent.none, _tipWindow);
        GUI.BringWindowToFront(id);
    }

    private float ButtonHeight() => _body!.fontSize + 10;

    private bool UseStats => _boardHead.Length > 0 && _boardStats.Count > 0;

    /// <summary>바꾸라고 할 때: 지금 배치를 추천과 나란히 그린다.</summary>
    private bool Compare => _boardNow.Count > 0 && _board.Count > 0;

    /// <summary>누적 피해 그래프를 배치 그림 오른쪽에 둘지(그래프 · 그림이 다 있을 때).</summary>
    private bool SideCurves => UseStats && _curves.Count > 0 && _board.Count > 0;

    /// <summary>배치 그림 칸 폭(창 안쪽 폭에서 옆 그래프를 뺀 것).</summary>
    private float _boardInner = 300f;

    private float SideCurveWidth() => Mathf.Max(240f, _boardInner * 0.7f);

    /// <summary>추천 배치 그림 줄 높이: 옆 그래프가 있으면 그래프가 읽힐 만큼(최소 130).</summary>
    private float SideStatsWidth() => Mathf.Max(200f, _boardInner * 0.45f);

    private float BoardRowHeight() => SideCurves
        ? Mathf.Max(Mathf.Max(BoardHeight(_boardInner), 130f), StatsHeight(SideStatsWidth()))
        : BoardHeight(_boardInner);

    private float StatLine => _body!.fontSize * 1.45f;

    /// <summary>내역 칩(아이콘 + 이름 + 값)을 폭에 맞춰 줄바꿈한 자리.</summary>
    private List<(Rect Rect, int Index)> LayoutStats(float width, List<(string Attr, string Label, string Value)> stats)
    {
        var result = new List<(Rect, int)>();
        var icon = _body!.fontSize * 1.15f;
        float x = 0, y = 0;
        for (var i = 0; i < stats.Count; i++)
        {
            var (_, label, value) = stats[i];
            // 그릴 때와 같은 글(값은 굵게)로 잰다: 굵은 숫자가 더 넓어 줄이 넘어가 값이 가려지던 것(피해 · 연소 값 안 보임).
            var w = icon + 3 + _body.CalcSize(new GUIContent($"{label} <b>{value}</b>")).x + 16;
            w = Mathf.Min(w, width);
            if (x > 0 && x + w > width)
            {
                x = 0;
                y += StatLine;
            }
            result.Add((new Rect(x, y, w, StatLine), i));
            x += w;
        }
        return result;
    }

    private float StatsHeight(float width) => StatsHeight(width, _boardStats);

    private float StatsHeight(float width, List<(string Attr, string Label, string Value)> stats)
    {
        var chips = LayoutStats(width, stats);
        return chips.Count == 0 ? 0 : chips[chips.Count - 1].Rect.y + StatLine;
    }

    /// <summary>게임 툴팁처럼: 키워드 아이콘 + 그 색의 이름 · 값(연소 주황, 독 초록, 빙결 파랑 …).</summary>
    private void DrawStats(Rect area) => DrawStats(area, _boardStats);

    private void DrawStats(Rect area, List<(string Attr, string Label, string Value)> stats)
    {
        var icon = _body!.fontSize * 1.15f;
        foreach (var (rect, i) in LayoutStats(area.width, stats))
        {
            var (attr, label, value) = stats[i];
            var color = KeywordIcons.ColorOf(attr);
            var at = new Rect(area.x + rect.x, area.y + rect.y, rect.width, rect.height);
            var iconRect = new Rect(at.x, at.y + (StatLine - icon) / 2, icon, icon);
            if (KeywordIcons.IconOf(attr) is { } sprite)
                GUI.DrawTextureWithTexCoords(iconRect, sprite.Texture, sprite.Uv);
            else
                Fill(new Rect(iconRect.x + icon * 0.3f, iconRect.y + icon * 0.3f, icon * 0.4f, icon * 0.4f), color);
            var hex = ColorUtility.ToHtmlStringRGB(color);
            GUI.Label(new Rect(iconRect.xMax + 3, at.y, at.width - icon - 3, StatLine),
                $"<color=#{hex}>{label}</color> <b>{value}</b>", _body);
        }
    }

    /// <summary>보드 그림 높이: 10칸이 창 폭을 채우고, 카드는 세로로 1.5배.</summary>
    private float BoardHeight(float width) => width / 10f * 1.5f + CaptionHeight() + 4;

    /// <summary>카드 이름 자리: 두 줄.</summary>
    private float CaptionHeight() => (_caption?.fontSize ?? 10) * 2.6f + 4;

    /// <summary>제목줄 오른쪽 위 토글로 접어 둔 창(제목만 보임).</summary>
    private readonly HashSet<string> _collapsed = new();

    /// <summary>제목줄 오른쪽 위 접기 토글(▴ 접기 / ▾ 펼치기). 누르면 true.</summary>
    private void DrawCollapseToggle(Panel panel, Vector2 size)
    {
        var h = _window!.padding.top;
        var b = new Rect(size.x - h - 4, 1, h, h - 2);
        var collapsed = _collapsed.Contains(panel.Key);
        var style = new GUIStyle(_body!) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontSize = Mathf.RoundToInt(_body!.fontSize * 1.1f) };
        var hover = b.Contains(Event.current.mousePosition);
        if (GUI.Button(b, $"<color={(hover ? "#FFFFFF" : "#BBBBBB")}>{(collapsed ? "▾" : "▴")}</color>", style))
        {
            if (!_collapsed.Remove(panel.Key))
                _collapsed.Add(panel.Key);
        }
    }

    /// <summary>앱이 알려 준 계산 상태: "" · "wait"(자리 옮기기 끝나길 2초 기다림) · "sim"(추천 계산 · 시뮬레이션 중).</summary>
    private string _busy = "";

    /// <summary>리롤이 추천 1순위면 그 이득("+1.2"), 아니면 "". N(추천 키)이 리롤을 누르고 리롤 버튼에 추천 표시.</summary>
    public string RerollBest { get; private set; } = "";

    /// <summary>살(고를) 만한 게 없어 나가기가 추천이면 true: N = 나가기, 나가기 버튼에 추천 표시.</summary>
    public bool ExitBest { get; private set; }

    /// <summary>
    /// 배치 창 제목 오른쪽 계산 상태 아이콘(사용자 "배치 추천 타이틀 오른쪽에 아이콘으로 연산중인지 시뮬레이션중인지").
    /// 시뮬레이션 중 = 도는 점 고리(금색) + "계산 중", 기다림 = 일시정지 막대(회색) + "2초 뒤 계산".
    /// </summary>
    private void DrawBusyIcon(Panel panel, Vector2 size)
    {
        if (panel.Key != "placement" || _busy.Length == 0)
            return;
        var titleWidth = _window!.CalcSize(new GUIContent(panel.Title)).x;
        var rowHeight = (float)_window.padding.top;
        var r = rowHeight * 0.26f;
        var cx = _window.padding.left + titleWidth + 6 + r;
        var cy = rowHeight * 0.5f;
        var gray = new Color(0.75f, 0.75f, 0.78f);
        var style = new GUIStyle(_body!) { wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, fontSize = Mathf.RoundToInt(_body!.fontSize * 0.85f) };
        // 오른쪽 위 복사 · 접기 아이콘 앞까지.
        var labelRect = new Rect(cx + r + 6, 0, Mathf.Max(40f, size.x - rowHeight * 2 - 14 - (cx + r + 6)), rowHeight);
        string label;
        if (_busy == "sim")
        {
            // "계산 중 · 과거 상대와 붙여 보기 ▾": 누르면 상세(보는 항목 · 경과 · 끝난 단계)가 창 맨 위에 펼쳐진다
            // (사용자 "뭐 계산중인지 나오게, 누르면 어떤 항목인지도").
            var more = _busyDetail.Length > 0 ? (_busyOpen ? " ▴" : " ▾") : "";
            var hover = _busyDetail.Length > 0 && labelRect.Contains(Event.current.mousePosition);
            label = $"<color=#E3B341>계산 중</color>{(_busyHead.Length > 0 ? $" <color={(hover ? "#FFFFFF" : "#C9D1D9")}>· {_busyHead}{more}</color>" : "")}";
            if (_busyDetail.Length > 0 && GUI.Button(labelRect, GUIContent.none, GUIStyle.none))
                _busyOpen = !_busyOpen;
        }
        else
            label = "<color=#AAAAAA>2초 뒤 계산</color>";
        if (Event.current.type != EventType.Repaint)
            return;
        if (_busy == "sim")
        {
            var gold = new Color(0.89f, 0.70f, 0.25f);
            var head = Mathf.FloorToInt(Time.unscaledTime * 10f) % 8;
            for (var i = 0; i < 8; i++)
            {
                var a = i / 8f * Mathf.PI * 2f;
                var age = (head - i + 8) % 8;
                var color = new Color(gold.r, gold.g, gold.b, 1f - age * 0.11f);
                var d = r * (age == 0 ? 0.42f : 0.32f);
                Fill(new Rect(cx + Mathf.Cos(a) * r - d / 2, cy + Mathf.Sin(a) * r - d / 2, d, d), color);
            }
        }
        else
        {
            var w = r * 0.45f;
            Fill(new Rect(cx - r * 0.6f, cy - r, w, r * 2), gray);
            Fill(new Rect(cx + r * 0.6f - w, cy - r, w, r * 2), gray);
        }
        GUI.Label(labelRect, label, style);
    }

    /// <summary>"계산 중" 상세를 펼쳤으면 창 맨 위에 그린다(계산이 끝나면 사라진다).</summary>
    private void DrawBusyDetail(Panel panel)
    {
        if (panel.Key != "placement" || _busy != "sim" || !_busyOpen || _busyDetail.Length == 0)
            return;
        GUILayout.Label($"<color=#C9D1D9>{_busyDetail}</color>", _body);
        GUILayout.Space(4);
    }

    private string _busyHead = "";
    private string _busyDetail = "";
    private bool _busyOpen;

    private void DrawPanel(Panel panel, Vector2 size)
    {
        DrawCollapseToggle(panel, size);
        DrawBusyIcon(panel, size);
        if (_collapsed.Contains(panel.Key))
        {
            GUI.DragWindow(new Rect(0, 0, 10000, _window!.padding.top));
            return;
        }
        DrawBusyDetail(panel);
        // 배치 창 테두리: 지금이 가장 좋으면 초록, 다시 놓아야 하면 주황.
        if (panel.Key == "placement" && _boardState.Length > 0)
        {
            var edge = _boardState == "best" ? new Color(0.25f, 0.75f, 0.35f) : new Color(1f, 0.6f, 0.15f);
            const float t = 3f;
            Fill(new Rect(0, 0, size.x, t), edge);
            Fill(new Rect(0, size.y - t, size.x, t), edge);
            Fill(new Rect(0, 0, t, size.y), edge);
            Fill(new Rect(size.x - t, 0, t, size.y), edge);
        }
        if (panel.Key == "placement" && Compare)
        {
            // 지금 배치: 그림 + 30초 내역. 그 아래 추천 배치(그림 + 내역, 값 옆에 지금 대비 차이).
            var w = size.x - 16;
            GUILayout.Label("<color=#9DA5AE><b>지금 배치</b></color>", _body);
            var nowRow = GUILayoutUtility.GetRect(10, BoardHeight(_boardInner), GUILayout.ExpandWidth(true));
            DrawBoard(new Rect(nowRow.x, nowRow.y, _boardInner, nowRow.height), _boardNow);
            DrawStats(GUILayoutUtility.GetRect(w, StatsHeight(w, _boardStatsNow), GUILayout.ExpandWidth(true)), _boardStatsNow);
            GUILayout.Space(4);
            GUILayout.Label("<color=#FFB454><b>추천 배치</b></color>", _body);
        }
        if (panel.Key == "placement" && _board.Count > 0)
        {
            var row = GUILayoutUtility.GetRect(10, BoardRowHeight(), GUILayout.ExpandWidth(true));
            DrawBoard(new Rect(row.x, row.y, _boardInner, BoardHeight(_boardInner)));
            if (SideCurves)
            {
                // 그림 | 누적 피해 그래프 | 30초 내역(피해 · 화상 …) 한 줄(사용자 "피해도 그래프 오른쪽으로").
                var curveW = SideCurveWidth();
                DrawCurves(new Rect(row.x + _boardInner + 10, row.y, curveW, row.height));
                var sx = row.x + _boardInner + 10 + curveW + 10;
                DrawStats(new Rect(sx, row.y, row.xMax - sx, StatsHeight(SideStatsWidth())));
            }
        }
        if (panel.Key == "placement" && UseStats)
        {
            var color = _boardState == "best" ? "#7EE787" : "#FFB454";
            var w = size.x - 16;
            if (!SideCurves)
            {
                if (_curves.Count > 0)
                    DrawCurves(GUILayoutUtility.GetRect(w, CurveHeight(w), GUILayout.ExpandWidth(true)));
                else
                    GUILayout.Label($"<color={color}>{_boardHead}</color>", _body);
                DrawStats(GUILayoutUtility.GetRect(w, StatsHeight(w), GUILayout.ExpandWidth(true)));
            }
        }
        else if (panel.Key == "placement" && _boardText.Length > 0)
        {
            var color = _boardState == "best" ? "#7EE787" : "#FFB454";
            GUILayout.Label($"<color={color}>{_boardText}</color>", _body);
        }
        foreach (var row in IconRows(panel.Key))
        {
            GUILayout.Label($"<color=#FFB454>{row.Caption}</color>", _body);
            var w = size.x - 16;
            DrawIcons(GUILayoutUtility.GetRect(w, IconsHeight(row.Cards, w), GUILayout.ExpandWidth(true)), row.Cards);
        }
        if (panel.Lead.Length > 0)
            GUILayout.Label(panel.Lead, _body);
        if (panel.Key == "opponent" && _oppCurves.Count > 0)
        {
            var w = size.x - 16;
            DrawCurves(GUILayoutUtility.GetRect(w, OppCurveHeight(w), GUILayout.ExpandWidth(true)), _oppCurves, true);
        }
        var open = _expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0);
        if (panel.Body.Length > 0 && GUILayout.Button(open ? "설명 접기 ▴" : "설명 보기 ▾", _body, GUILayout.Height(ButtonHeight())))
        {
            if (!_expanded.Remove(panel.Key))
                _expanded.Add(panel.Key);
        }
        if (open && panel.Tips.Count == 0)
            GUILayout.Label(panel.Body, _body);
        else if (open)
        {
            // 설명이 붙은 줄은 따로 그려 마우스가 그 위에 있는지 본다(설명 창은 모든 창 위에 DrawTip 이 그린다).
            var lines = panel.Body.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                GUILayout.Label(lines[i], _body);
                if (panel.Tips.TryGetValue(i, out var tip) && Event.current.type == EventType.Repaint &&
                    GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
                {
                    _tipPending = tip;
                    _tipPendingAt = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
                }
            }
        }
        // 제목줄을 잡고 끌면 옮겨진다.
        // 배치 창 제목줄 오른쪽 복사 아이콘: 앱의 "복사" 보고서를 클립보드에(겹친 두 네모, 누르면 잠깐 초록).
        if (panel.Key is "placement" or "options" && _copy.Length > 0)
        {
            var h = _window!.padding.top;
            var b = new Rect(size.x - h * 2 - 8, 2, h - 2, h - 4);
            if (GUI.Button(b, GUIContent.none, GUIStyle.none))
            {
                GUIUtility.systemCopyBuffer = _copy;
                _copiedAt = Time.realtimeSinceStartup;
            }
            var done = Time.realtimeSinceStartup - _copiedAt < 1.5f;
            var c = done ? new Color(0.3f, 0.85f, 0.4f) : b.Contains(Event.current.mousePosition) ? Color.white : new Color(0.75f, 0.75f, 0.75f);
            var u = b.height / 6f;
            void Frame(Rect r)
            {
                Fill(new Rect(r.x, r.y, r.width, 1.5f), c);
                Fill(new Rect(r.x, r.yMax - 1.5f, r.width, 1.5f), c);
                Fill(new Rect(r.x, r.y, 1.5f, r.height), c);
                Fill(new Rect(r.xMax - 1.5f, r.y, 1.5f, r.height), c);
            }
            Frame(new Rect(b.x + u, b.y + u, b.width * 0.55f, b.height * 0.6f));
            Frame(new Rect(b.x + u * 2.2f, b.y + u * 2.2f, b.width * 0.55f, b.height * 0.6f));
        }
        GUI.DragWindow(new Rect(0, 0, 10000, _window!.padding.top));
    }

    /// <summary>추천 보드를 칸 크기대로 그린다: 카드 그림 + 아래 이름. 보관함에서 올라오면 초록, 자리 바뀌면 파랑 테두리.</summary>
    private void DrawBoard(Rect area) => DrawBoard(area, _board);

    private void DrawBoard(Rect area, List<BoardSlot> cards)
    {
        var slot = area.width / 10f;
        var cardHeight = slot * 1.5f;
        var x = area.x;
        foreach (var card in cards)
        {
            var box = new Rect(x + 1, area.y, slot * card.Width - 2, cardHeight);
            var edge = card.Mark == "up" ? new Color(0.2f, 0.8f, 0.3f) : card.Mark == "move" ? new Color(0.2f, 0.55f, 1f) : new Color(0.4f, 0.4f, 0.4f);
            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), edge);
            if (Texture(card.Path) is { } tex)
                GUI.DrawTexture(box, tex, ScaleMode.ScaleAndCrop);
            else
                Fill(box, new Color(0.15f, 0.15f, 0.18f, 1f));
            DrawCaption(new Rect(box.x - 1, box.yMax + 2, box.width + 2, CaptionHeight()), card.Name);
            x += slot * card.Width;
        }
    }

    /// <summary>카드 그림 줄의 칸 크기: 창 폭의 1/8(배치 그림과 비슷한 크기), 넘치면 다음 줄로.</summary>
    private static float IconSlot(float width) => width / 8f;

    private List<Rect> LayoutIcons(List<BoardSlot> cards, float width)
    {
        var slot = IconSlot(width);
        var height = slot * 1.5f + CaptionHeight() + 4;
        var result = new List<Rect>();
        float x = 0, y = 0;
        foreach (var card in cards)
        {
            var w = slot * card.Width;
            if (x > 0 && x + w > width)
            {
                x = 0;
                y += height;
            }
            result.Add(new Rect(x, y, w, height));
            x += w;
        }
        return result;
    }

    private float IconsHeight(List<BoardSlot> cards, float width)
    {
        var rects = LayoutIcons(cards, width);
        return rects.Count == 0 ? 0 : rects[rects.Count - 1].yMax;
    }

    /// <summary>카드 그림 + 아래 이름(배치 그림과 같은 모양, 회색 테두리).</summary>
    private void DrawIcons(Rect area, List<BoardSlot> cards)
    {
        var slot = IconSlot(area.width);
        var rects = LayoutIcons(cards, area.width);
        for (var i = 0; i < cards.Count; i++)
        {
            var r = rects[i];
            var box = new Rect(area.x + r.x + 1, area.y + r.y, r.width - 2, slot * 1.5f);
            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), new Color(0.9f, 0.6f, 0.2f));
            if (Texture(cards[i].Path) is { } tex)
                GUI.DrawTexture(box, tex, ScaleMode.ScaleAndCrop);
            else
                Fill(box, new Color(0.15f, 0.15f, 0.18f, 1f));
            DrawCaption(new Rect(box.x - 1, box.yMax + 2, box.width + 2, CaptionHeight()), cards[i].Name);
            // 표시 "+1,617 · 1.6%": 이득은 그림 아래 띠, 확률은 그림 위 띠. 줄바꿈 없이 칸에 맞게 글자를 줄인다(이름과 겹치던 것).
            if (cards[i].Mark.Length > 0)
            {
                var parts = cards[i].Mark.Split(new[] { " · " }, StringSplitOptions.None);
                DrawBand(new Rect(box.x, box.yMax, box.width, 0), parts[0], "#7EE787", bottom: true);
                if (parts.Length > 1)
                    DrawBand(new Rect(box.x, box.y, box.width, 0), parts[1], "#FFD866", bottom: false);
            }
        }
    }

    /// <summary>그림 위/아래 안쪽에 반투명 띠 한 줄(줄바꿈 없이, 넘치면 글자를 줄임).</summary>
    private void DrawBand(Rect edge, string text, string color, bool bottom)
    {
        _band ??= new GUIStyle(_caption!) { wordWrap = false, alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
        // 그림을 덜 가리게: 띠 대신 모서리의 작은 딱지(위 왼쪽 = 확률, 아래 오른쪽 = 이득), 글자 작게 · 배경 옅게.
        var size = Mathf.RoundToInt(_caption!.fontSize * 0.85f);
        var content = new GUIContent($"<b>{text}</b>");
        _band.fontSize = size;
        while (_band.fontSize > 6 && _band.CalcSize(content).x > edge.width - 4)
            _band.fontSize--;
        var h = _band.fontSize * 1.3f;
        var w = Mathf.Min(edge.width, _band.CalcSize(content).x + 6);
        var band = new Rect(bottom ? edge.xMax - w : edge.x, bottom ? edge.y - h : edge.y, w, h);
        Fill(band, new Color(0f, 0f, 0f, 0.6f));
        GUI.Label(band, $"<color={color}><b>{text}</b></color>", _band);
    }

    private GUIStyle? _band;

    /// <summary>이름을 자르지 않는다: 두 줄로 감싸고, 그래도 넘치면 들어갈 때까지 글자를 줄인다(최소 60%).</summary>
    private void DrawCaption(Rect rect, string name)
    {
        var size = _caption!.fontSize;
        var content = new GUIContent(name);
        try
        {
            // 두 줄에 들어갈 때까지 줄이고(최소 45%), 그래도 넘치면 이름 칸 밖은 잘라 아래 글자와 겹치지 않게.
            while (_caption.fontSize > Mathf.Max(6, size * 0.45f) &&
                   (_caption.CalcHeight(content, rect.width) > rect.height || LongestWord(name, rect.width)))
                _caption.fontSize--;
            GUI.BeginGroup(rect);
            GUI.Label(new Rect(0, 0, rect.width, rect.height), content, _caption);
            GUI.EndGroup();
        }
        finally
        {
            _caption.fontSize = size;
        }
    }

    /// <summary>띄어쓰기 없는 한 단어가 폭보다 넓은가(감싸도 잘리는 경우).</summary>
    private bool LongestWord(string name, float width)
    {
        foreach (var word in name.Split(' '))
            if (_caption!.CalcSize(new GUIContent(word)).x > width)
                return true;
        return false;
    }

    private Texture2D? Texture(string path)
    {
        if (path.Length == 0)
            return null;
        if (_textures.TryGetValue(path, out var cached))
            return cached;
        Texture2D? tex = null;
        try
        {
            if (File.Exists(path))
            {
                tex = new Texture2D(2, 2);
                if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(path)))
                    tex = null;
            }
        }
        catch
        {
            tex = null;
        }
        _textures[path] = tex;
        return tex;
    }

    /// <summary>처음 위치: 선택지는 왼쪽 빈 곳, 배치·상대는 오른쪽 빈 곳(게임 보드는 가운데 약 60%).</summary>
    private static Rect DefaultRect(string key, int index)
    {
        var width = Screen.width * 0.175f;
        return key switch
        {
            "options" => new Rect(Screen.width * 0.01f, Screen.height * 0.08f, width, 100),
            "placement" => new Rect(Screen.width * 0.815f, Screen.height * 0.16f, width, 100),
            "opponent" => new Rect(Screen.width * 0.815f, Screen.height * 0.55f, width, 100),
            _ => new Rect(Screen.width * 0.01f, Screen.height * (0.5f + 0.1f * index), width, 100),
        };
    }

    private void LoadLayout()
    {
        try
        {
            if (!File.Exists(_layoutPath))
                return;
            foreach (var line in File.ReadAllLines(_layoutPath))
            {
                var p = line.Split('\t');
                if (p.Length == 4 && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) &&
                    float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y) &&
                    float.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w))
                    _layout[p[0]] = new Rect(x, y, w, 100);
            }
        }
        catch (Exception ex)
        {
            _warn($"overlay layout load failed: {ex.Message}");
        }
    }

    private void SaveLayout()
    {
        _layoutDirty = false;
        try
        {
            var lines = new List<string>();
            foreach (var kv in _layout)
                lines.Add(string.Join("\t", kv.Key,
                    kv.Value.x.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    kv.Value.y.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    kv.Value.width.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            File.WriteAllLines(_layoutPath, lines);
        }
        catch (Exception ex)
        {
            _warn($"overlay layout save failed: {ex.Message}");
        }
    }

    /// <summary>내 영웅 아래(화면 아래쪽 가운데)에 지금 보드의 30초 전투 요약을 띄운다.</summary>
    private void DrawSummary()
    {
        var first = new GUIContent(_bottom);
        var size1 = _bottom.Length > 0 ? _line!.CalcSize(first) : Vector2.zero;
        var size2 = _bottom2.Length > 0 ? _line2!.CalcSize(new GUIContent(_bottom2)) : Vector2.zero;
        var width = Mathf.Max(size1.x, size2.x) + 28;
        var height = size1.y + (size2.y > 0 ? size2.y + 2 : 0) + 12;
        var box = new Rect((Screen.width - width) / 2, Screen.height - height - Screen.height * 0.012f, width, height);
        Fill(box, new Color(0.05f, 0.05f, 0.07f, _opacity));
        GUI.Label(new Rect(box.x, box.y + 6, box.width, size1.y), _bottom, _line);
        if (size2.y > 0)
            GUI.Label(new Rect(box.x, box.y + 8 + size1.y, box.width, size2.y), _bottom2, _line2);
    }

    /// <summary>
    /// 숫자 단축키(1 · 2 · 3 …): 오버레이가 그 번호를 붙인 조우 카드를 고른다(사용자 요청 "1, 2, 3 누르면 각 항목 선택").
    /// 게임이 자체로 쓰는 대리 클릭(CardController.ProxyClick → SelectEncounterCommand)을 부른다 — 마우스로 누른 것과 같다.
    /// 상점 아이템이면 산다(사용자 "여기도 1, 2, 3 눌러서 사고 싶은거 사게"), 스킬이면 고르고, 조우면 들어간다.
    /// </summary>
    public bool SelectByRank(int rank)
    {
        var badge = _badges.FirstOrDefault(b => b.Rank == rank.ToString());
        if (badge is null || !_cards.TryGetValue(badge.Id, out var controller) || controller == null || !controller.isActiveAndEnabled)
            return false;
        // 업그레이드 · 강화 받침대 이벤트(내 아이템 중 하나 고르기): 그 아이템을 받침대에 올린 것과 같은 경로
        // (사용자 "이런 이벤트들도 단축키 되게 … 아이템 중 하나를 고르는 이벤트").
        if (TheBazaar.AppState.CurrentState is TheBazaar.PedestalState pedestal && _mine.Contains(badge.Id))
        {
            if (controller is not ItemController item || !pedestal.CanBeUpgraded(item.CardData))
                return false;
            TriggerDroppedOnPedestal(item);
            global::BoardManager.Instance?.MarkUpgradeOrFuseOrEnchantProcessing();
            pedestal.CommitToPedestalCommand(item.CardData.InstanceId);
            return true;
        }
        // 지금 고를 수 있는 카드(SelectionSet — 상점 아이템 · 스킬 · 조우)일 때만: 보드 · 보관함 카드에 번호가 붙어 있어도 누르지 않는다.
        var set = TheBazaar.Data.CurrentState?.SelectionSet;
        if (set == null || !set.Contains(badge.Id))
            return false;
        controller.ProxyClick();
        return true;
    }

    /// <summary>게임이 받침대에 올릴 때 부르는 Events.ItemDroppedOnPedestal(internal — 리플렉션). 화면 연출용이라 실패해도 계속.</summary>
    private static void TriggerDroppedOnPedestal(ItemController item)
    {
        try
        {
            var events = typeof(TheBazaar.PedestalState).Assembly.GetType("TheBazaar.Events");
            var evt = events?.GetField("ItemDroppedOnPedestal", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(null);
            evt?.GetType().GetMethod("Trigger", new[] { typeof(ItemController) })?.Invoke(evt, new object[] { item });
        }
        catch
        {
        }
    }

    private TheBazaar.RerollButton? _rerollButton;
    private float _rerollFindAt;

    /// <summary>
    /// 리롤 버튼 바로 아래에 "리롤하면 나올 수 있는 것" 그림 줄(사용자 "리롤이 선택지 추천 오버레이 말고 리롤 버튼 쪽에").
    /// 버튼이 화면에 없거나(상점이 아님) 전투 중이면 그리지 않는다.
    /// </summary>
    private void DrawReroll(string caption, List<BoardSlot> cards)
    {
        if (_rerollButton == null && Time.unscaledTime >= _rerollFindAt)
        {
            _rerollFindAt = Time.unscaledTime + 1f;
            _rerollButton = UnityEngine.Object.FindObjectOfType<TheBazaar.RerollButton>();
        }
        var button = _rerollButton;
        var camera = Camera.main;
        if (button == null || !button.isActiveAndEnabled || camera == null)
            return;
        var width = Mathf.Min(Screen.width * 0.42f, 560f);
        var titleHeight = (float)_window!.padding.top;
        var height = titleHeight + IconsHeight(cards, width - 16) + 10;
        if (!_layout.TryGetValue("reroll", out var rect))
        {
            // 처음 한 번만 리롤 버튼 위쪽(자리가 없으면 화면 맨 위)에 둔다. 그다음은 끌어 놓은 자리(저장됨).
            if (RendererRect(camera, button) is not Rect r)
                return;
            var y = r.y - height - 4 >= 4 ? r.y - height - 4 : 4;
            rect = new Rect(Mathf.Clamp(r.x, 4, Screen.width - width - 4), y, width, height);
        }
        rect.width = width;
        rect.height = height;
        var moved = GUI.Window(0x5BA2E0, rect, _ =>
        {
            DrawIcons(new Rect(8, titleHeight, width - 16, height - titleHeight - 6), cards);
            GUI.DragWindow(new Rect(0, 0, 10000, titleHeight));
        }, caption, _window);
        moved.x = Mathf.Clamp(moved.x, 0, Screen.width - 40);
        moved.y = Mathf.Clamp(moved.y, 0, Screen.height - 30);
        if (!_layout.TryGetValue("reroll", out var old) || old.x != moved.x || old.y != moved.y)
        {
            _layout["reroll"] = moved;
            _rerollMoved = true;
        }
        if (_rerollMoved && Event.current.type == EventType.MouseUp)
        {
            _rerollMoved = false;
            SaveLayout();
        }
    }

    private bool _rerollMoved;

    private TheBazaar.ExitButton? _exitButton;
    private TheBazaar.BoardRecapReplayButtonsController? _recap;
    private float _hintFindAt;
    private static readonly System.Reflection.MethodInfo? s_exitCanInteract = typeof(TheBazaar.ExitButton)
        .GetMethod("CanInteract", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
    private GUIStyle? _keyChip;

    /// <summary>
    /// 게임 버튼 위에 지정된 단축키 표시: 나가기 · 계속(D), 리롤(F), 보관함(A)
    /// (사용자 "이런것도 단축키 오버레이 나오게" — 인카운터 나가기 버튼 스크린샷).
    /// </summary>
    private void DrawKeyHints()
    {
        var camera = Camera.main;
        if (camera == null)
            return;
        if (Time.unscaledTime >= _hintFindAt)
        {
            _hintFindAt = Time.unscaledTime + 1f;
            _exitButton = UnityEngine.Object.FindObjectOfType<TheBazaar.ExitButton>();
            _recap = UnityEngine.Object.FindObjectOfType<TheBazaar.BoardRecapReplayButtonsController>();
            if (_rerollButton == null)
                _rerollButton = UnityEngine.Object.FindObjectOfType<TheBazaar.RerollButton>();
        }
        var play = MenuHotkey.PlayButton;
        if (play != null && play.gameObject.activeInHierarchy)
            KeyChip(UiRect(play.transform as RectTransform), JoinKeys(KeyLabel("recommend", "N"), KeyLabel("resume", "Q")));
        // 전투 뒤 "계속"(UI 버튼)이 보이면 그 위에, 아니면 나가기 버튼 위에.
        var shownContinue = _recap != null && _recap.isActiveAndEnabled ? _recap.ShownContinue : null;
        if (shownContinue != null)
            KeyChip(UiRect(shownContinue.transform as RectTransform), JoinKeys(KeyLabel("recommend", "N"), KeyLabel("exit", "D")));
        else if (_exitButton != null && _exitButton.isActiveAndEnabled && s_exitCanInteract?.Invoke(_exitButton, null) is true)
        {
            if (ExitBest)
                KeyChip(RendererRect(camera, _exitButton), $"{JoinKeys(KeyLabel("recommend", "N"), KeyLabel("exit", "D"))} 나가기 추천", recommended: true);
            else
                KeyChip(RendererRect(camera, _exitButton), KeyLabel("exit", "D"));
        }
        if (_rerollButton != null && _rerollButton.isActiveAndEnabled)
        {
            if (RerollBest.Length > 0)
                KeyChip(RendererRect(camera, _rerollButton), $"{JoinKeys(KeyLabel("recommend", "N"), KeyLabel("reroll", "F"))} 리롤 추천 {RerollBest}", recommended: true);
            else
                KeyChip(RendererRect(camera, _rerollButton), KeyLabel("reroll", "F"));
        }
        var state = TheBazaar.Data.CurrentState?.StateName;
        var storage = global::BoardManager.Instance?.activeStorageToy;
        if (storage != null && storage.isActiveAndEnabled
            && state is not BazaarGameShared.Domain.Runs.ERunState.Combat and not BazaarGameShared.Domain.Runs.ERunState.PVPCombat)
            KeyChip(StorageRect(camera, storage), KeyLabel("storage", "A"), outsideLeft: true);
    }

    private static readonly System.Reflection.FieldInfo? s_storageSlots = typeof(TheBazaar.StorageToy)
        .GetField("storageSlots", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

    /// <summary>보관함 장치의 칸 표시 줄(storageSlots — 장치 위 파란 칸들) 화면 사각형. 없으면 콜라이더 · 메시.</summary>
    private static Rect? StorageRect(Camera camera, TheBazaar.StorageToy toy)
    {
        if (s_storageSlots?.GetValue(toy) is MeshRenderer[] slots && slots.Length > 0)
        {
            var bounds = slots[0].bounds;
            foreach (var r in slots)
                if (r != null)
                    bounds.Encapsulate(r.bounds);
            var rect = ProjectBounds(camera, bounds);
            if (rect is not null)
                return rect;
        }
        return RendererRect(camera, toy);
    }

    private static string JoinKeys(string a, string b) => a.Length == 0 ? b : b.Length == 0 || a == b ? a : $"{a}·{b}";

    private void KeyChip(Rect? area, string key, bool outsideLeft = false, bool recommended = false)
    {
        if (area is not Rect r || key.Length == 0)
            return;
        _keyChip ??= new GUIStyle(_caption!) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontStyle = FontStyle.Bold };
        var size = _keyChip.CalcSize(new GUIContent(key));
        var w = Mathf.Max(size.x + 12, size.y + 6);
        var h = size.y + 4;
        var chip = outsideLeft
            ? new Rect(Mathf.Clamp(r.x - w - 6, 0, Screen.width - w), Mathf.Clamp(r.center.y - h / 2, 0, Screen.height - h), w, h)
            : new Rect(Mathf.Clamp(r.x + 4, 0, Screen.width - w), Mathf.Clamp(r.y + 4, 0, Screen.height - h), w, h);
        var edge = recommended ? new Color(0.25f, 0.75f, 0.35f, 0.95f) : new Color(0.89f, 0.70f, 0.25f, 0.95f);
        Fill(chip, edge);
        Fill(new Rect(chip.x + 2, chip.y + 2, chip.width - 4, chip.height - 4), new Color(0.08f, 0.08f, 0.1f, 0.92f));
        GUI.Label(chip, $"<color={(recommended ? "#7EE787" : "#E3B341")}>{key}</color>", _keyChip);
    }

    /// <summary>자식 렌더러 경계를 화면 GUI 좌표(위가 0) 사각형으로.</summary>
    private static Rect? RendererRect(Camera camera, Component target)
    {
        // 클릭 판정 상자(콜라이더)가 있으면 그것, 없으면 보이는 메시만: 파티클(반짝이 효과)은 경계가 화면 밖까지 커서
        // 키 표시가 엉뚱한 데 붙었다(사용자 "단축키 a 엉뚱한데 나오는데").
        var colliders = target.GetComponentsInChildren<Collider>().Where(c => c.enabled).ToList();
        var renderers = target.GetComponentsInChildren<Renderer>()
            .Where(r => r.enabled && r.isVisible && r.GetType().Name is not ("ParticleSystemRenderer" or "TrailRenderer" or "LineRenderer")).ToList();
        Bounds bounds;
        if (colliders.Count > 0)
        {
            bounds = colliders[0].bounds;
            foreach (var c in colliders)
                bounds.Encapsulate(c.bounds);
        }
        else if (renderers.Count > 0)
        {
            bounds = renderers[0].bounds;
            foreach (var r in renderers)
                bounds.Encapsulate(r.bounds);
        }
        else
            return null;
        return ProjectBounds(camera, bounds);
    }

    /// <summary>월드 경계 상자의 여덟 꼭짓점을 화면 GUI 좌표(위가 0) 사각형으로. 화면 밖 · 카메라 뒤면 null.</summary>
    private static Rect? ProjectBounds(Camera camera, Bounds bounds)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x, (i & 2) == 0 ? bounds.min.y : bounds.max.y, (i & 4) == 0 ? bounds.min.z : bounds.max.z);
            var p = camera.WorldToScreenPoint(corner);
            if (p.z <= 0)
                return null;
            minX = Mathf.Min(minX, p.x);
            maxX = Mathf.Max(maxX, p.x);
            minY = Mathf.Min(minY, Screen.height - p.y);
            maxY = Mathf.Max(maxY, Screen.height - p.y);
        }
        if (maxX < 0 || minX > Screen.width || maxY < 0 || minY > Screen.height)
            return null;
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>UI 요소(RectTransform)를 화면 GUI 좌표 사각형으로(오버레이 · 카메라 캔버스 모두).</summary>
    private static Rect? UiRect(RectTransform? rt)
    {
        if (rt == null)
            return null;
        var canvas = rt.GetComponentInParent<Canvas>();
        var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        var corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var c in corners)
        {
            var p = RectTransformUtility.WorldToScreenPoint(cam, c);
            minX = Mathf.Min(minX, p.x);
            maxX = Mathf.Max(maxX, p.x);
            minY = Mathf.Min(minY, Screen.height - p.y);
            maxY = Mathf.Max(maxY, Screen.height - p.y);
        }
        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>카드 충돌 상자의 여덟 꼭짓점을 화면에 투영해 GUI 좌표(위가 0)의 사각형을 만든다.</summary>
    private static Rect? ScreenRect(Camera camera, CardController card)
    {
        Bounds bounds;
        var collider = card.BoxCollider;
        if (collider != null)
            bounds = collider.bounds;
        else
            bounds = new Bounds(card.transform.position, Vector3.one);

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        var min = bounds.min;
        var max = bounds.max;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            var p = camera.WorldToScreenPoint(corner);
            if (p.z <= 0)
                return null;
            var y = Screen.height - p.y;
            minX = Mathf.Min(minX, p.x);
            maxX = Mathf.Max(maxX, p.x);
            minY = Mathf.Min(minY, y);
            maxY = Mathf.Max(maxY, y);
        }
        if (maxX < 0 || minX > Screen.width || maxY < 0 || minY > Screen.height)
            return null;
        return Rect.MinMaxRect(minX, minY, maxX, maxY);
    }

    private void Fill(Rect rect, Color color)
    {
        var old = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, _white!);
        GUI.color = old;
    }

    private void EnsureStyles()
    {
        if (_title != null)
            return;
        _white = Texture2D.whiteTexture;
        var scale = Mathf.Max(1f, Screen.height / 1080f) * _fontScale;
        // 기본 GUI 글꼴은 한글이 없을 수 있어 윈도우 글꼴(맑은 고딕)을 쓴다.
        Font? font = null;
        try
        {
            font = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "맑은 고딕", "Arial" }, Mathf.RoundToInt(12 * scale));
        }
        catch
        {
            // 없으면 기본 글꼴.
        }
        _title = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.RoundToInt(12 * scale),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = Color.white },
            // 줄바꿈·잘림 없이 한 줄로(상자는 글자 크기에 맞춰 잰다).
            wordWrap = false,
            clipping = TextClipping.Overflow,
            padding = new RectOffset(0, 0, 0, 0),
            margin = new RectOffset(0, 0, 0, 0),
        };
        _summary = new GUIStyle(_title)
        {
            fontSize = Mathf.RoundToInt(11 * scale),
            fontStyle = FontStyle.Normal,
            normal = { textColor = new Color(0.75f, 1f, 0.75f) },
        };
        _line = new GUIStyle(_title) { fontSize = Mathf.RoundToInt(16 * scale) };
        _line2 = new GUIStyle(_summary) { normal = { textColor = new Color(0.45f, 0.85f, 0.5f) } };
        // 창: 어두운 반투명 배경, 제목줄(끌기 손잡이)은 조금 밝게.
        var back = new Texture2D(1, 1);
        back.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, 0.86f));
        back.Apply();
        _window = new GUIStyle(GUI.skin.window)
        {
            fontSize = Mathf.RoundToInt(14 * scale),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.UpperLeft,
            padding = new RectOffset(8, 8, Mathf.RoundToInt(24 * scale), 6),
            contentOffset = new Vector2(0, -Mathf.RoundToInt(20 * scale)),
            normal = { background = back, textColor = new Color(1f, 0.85f, 0.4f) },
            onNormal = { background = back, textColor = new Color(1f, 0.85f, 0.4f) },
            border = new RectOffset(0, 0, 0, 0),
        };
        _band = null;
        _caption = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.RoundToInt(10 * scale),
            alignment = TextAnchor.UpperCenter,
            wordWrap = true,
            clipping = TextClipping.Overflow,
            padding = new RectOffset(0, 0, 0, 0),
            richText = true,
            normal = { textColor = new Color(0.85f, 0.85f, 0.85f) },
        };
        _body = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.RoundToInt(13 * scale),
            wordWrap = true,
            richText = true,
            normal = { textColor = new Color(0.92f, 0.92f, 0.92f) },
        };
        if (font != null)
        {
            _title.font = font;
            _summary.font = font;
            _line.font = font;
            _line2.font = font;
            _window.font = font;
            _body.font = font;
            _caption!.font = font;
        }
    }
}
