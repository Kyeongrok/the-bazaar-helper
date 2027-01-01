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

    /// <summary>배치 창 테두리 두께(px) · 색(앱 설정, 사용자 "테두리 두께랑 색상은 내가 조절할 수 있게").</summary>
    private float _borderWidth = 3f;
    private Color _borderBest = new(0.25f, 0.75f, 0.35f), _borderChange = new(1f, 0.6f, 0.15f);

    /// <summary>창별 배경 불투명도(앱 설정, 없으면 공통 _opacity).</summary>
    private readonly Dictionary<string, float> _panelOpacity = new();
    private readonly Dictionary<int, Texture2D> _backs = new();

    private Texture2D BackTexture(float alpha)
    {
        var k = Mathf.RoundToInt(alpha * 100);
        if (!_backs.TryGetValue(k, out var tex) || tex == null)
        {
            tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, k / 100f));
            tex.Apply();
            _backs[k] = tex;
        }
        return tex;
    }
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
        /// <summary>스킬: 둥근 그림으로 그린다.</summary>
        public bool Skill;
    }

    private List<BoardSlot> _board = new();

    /// <summary>창 안에 그릴 카드 그림 줄(목표 빌드 "찾아야 할 것" …): 창 키 → (머리글, 카드들). "#icons \t 키 \t 머리글 \t 경로|이름|칸|표시 …".</summary>
    private Dictionary<string, (string Caption, List<BoardSlot> Cards)> _icons = new();

    /// <summary>리롤 버튼 아래에 그릴 "리롤하면 나올 수 있는 것"(#reroll).</summary>
    private (string Caption, List<BoardSlot> Cards)? _reroll;

    /// <summary>앱 설정 "게임 안에서 단축키 쓰기"(끄면 오버레이 파일에 "#hotkeys 0").</summary>
    public bool HotkeysEnabled { get; private set; } = true;

    /// <summary>게임을 켰을 때 하던 런을 자동으로 재개할지(지금은 늘 켬).</summary>
    public bool AutoResume { get; private set; } = true;

    /// <summary>런 도중 종료 · 항복(단추는 여기서 그린다).</summary>
    public RunMenu? RunMenu { get; set; }

    /// <summary>앱 설정 "런 시작 모드"(Unranked · Ranked · Tournament, 빈 문자열 = 게임이 기억한 대로). "#playmode \t 모드".</summary>
    public string StartMode { get; private set; } = "";

    /// <summary>앱 설정 "추천 진행 횟수". "#autosteps \t 횟수", 없으면 3.</summary>
    public int AutoStepCount { get; private set; } = 3;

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
    private IEnumerable<(string Caption, List<BoardSlot> Cards, float Scale)> IconRows(string panelKey) =>
        _icons.Where(kv => kv.Key == panelKey || kv.Key.StartsWith(panelKey + "#", StringComparison.Ordinal))
            .OrderBy(kv => kv.Key.Length).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Value.Caption, kv.Value.Cards, IconScale(kv.Key)));

    /// <summary>목표 빌드 1~5위 줄은 작은 그림(이름은 마우스를 올리면), 나머지는 보통 크기.</summary>
    private static float IconScale(string key) => key.StartsWith("build#", StringComparison.Ordinal) ? 0.6f : 1f;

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

    /// <summary>몬스터 고르기: 후보마다 (머리글, 양쪽 체력 곡선).</summary>
    private List<(string Caption, List<(string Label, Color Color, List<float> Values)> Curves)> _fightCurves = new();

    private float FightCurveHeight(float width) => Mathf.Max(70f, width * 0.24f);

    private float FightsHeight(float width)
    {
        var h = 0f;
        foreach (var (caption, _) in _fightCurves)
            h += _body!.CalcHeight(new GUIContent(caption), width) + FightCurveHeight(width) + 6;
        return h;
    }

    /// <summary>
    /// 선그래프. 누적 피해(배치 창): 10 · 20 · 30초 눈금, 범례에 10 · 30초 값.
    /// 체력(이번 상대 창, percent): 0~100%, 초 눈금은 길이에 맞춰, 범례에 쓰러지는 시각.
    /// </summary>
    private void DrawCurves(Rect area) => DrawCurves(area, _curves, false);

    /// <param name="hoverLegend">범례를 자리 없이 그래프 위에, 마우스를 올렸을 때만(사용자 "이거는 마우스 오버 해야 나오게").</param>
    private void DrawCurves(Rect area, List<(string Label, Color Color, List<float> Values)> curves, bool percent, bool hoverLegend = false)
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
                ? (dead >= 0 ? Lang.F($"{dead}초에 쓰러짐") : Lang.F($"{seconds}초에 {c.Values[c.Values.Count - 1]:0}%"))
                : Lang.F($"10초 {c.Values[Mathf.Min(10, c.Values.Count - 1)]:N0} · {c.Values.Count - 1}초 {c.Values[c.Values.Count - 1]:N0}");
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
        var plot = hoverLegend
            ? new Rect(area.x + 2, area.y + 2, area.width - 4, area.height - line - 4)
            : legendBelow
            ? new Rect(area.x + 2, area.y + 2, area.width - 4, area.height - legendHeight - line - 8)
            : new Rect(area.x + 2, area.y + legendHeight + 4, area.width - 4, area.height - legendHeight - line - 6);
        var legendTop = hoverLegend ? plot.y + 2 : legendBelow ? plot.yMax + line + 4 : area.y;
        var showLegend = !hoverLegend || area.Contains(Event.current.mousePosition);
        if (hoverLegend && showLegend)
            Fill(new Rect(plot.x, legendTop - 1, plot.width, legendHeight + 2), new Color(0f, 0f, 0f, 0.8f));
        Fill(plot, new Color(0f, 0f, 0f, 0.35f));
        var grid = new Color(1f, 1f, 1f, 0.15f);
        var tick = new GUIStyle(_body) { alignment = TextAnchor.UpperCenter, wordWrap = false, fontSize = Mathf.RoundToInt(_body!.fontSize * 0.75f) }; // x축 눈금 글자는 작게(사용자 "10초 20초 30초 폰트 줄여").
        var secStep = seconds <= 15 ? 5 : seconds <= 40 ? 10 : 20;
        for (var sec = secStep; sec <= seconds; sec += secStep)
        {
            var x = plot.x + plot.width * sec / seconds;
            Fill(new Rect(x - 0.5f, plot.y, 1f, plot.height), grid);
            GUI.Label(new Rect(x - (sec + secStep > seconds ? 60 : 30), plot.yMax + 1, 60, line), Lang.F($"{sec}초"), tick);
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
        for (var i = 0; i < items.Count && showLegend; i++)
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
        var rows = new List<string> { Lang.F($"<b>{sec}초</b>") };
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
                diff = b > 0f ? Lang.T("새로 생김") : "0%";
            var color = percent ? "#E3B341" : Mathf.Approximately(a, b) ? "#CCCCCC" : b > a ? "#7EE787" : "#FF7B72";
            rows.Add(Lang.F($"차이 <color={color}><b>{diff}</b></color> ({curves[1].Label} − {curves[0].Label} {(b - a >= 0 ? "+" : "")}{Value(b - a)})"));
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
    private readonly HashSet<string> _expanded = new() { "sell" };

    /// <summary>줄 앞의 스킬 그림 표시("\u0002경로\u0003이름\u0002")를 떼어 낸다.</summary>
    private static (string? Path, string Name, string Text) LineIcon(string line)
    {
        if (line.Length == 0 || line[0] != '\u0002')
            return (null, "", line);
        var end = line.IndexOf('\u0002', 1);
        if (end < 0)
            return (null, "", line);
        var head = line.Substring(1, end - 1).Split('\u0003');
        return (head[0], head.Length > 1 ? head[1] : "", line.Substring(end + 1));
    }

    private float LineIconSize => _body!.fontSize * 2.2f;

    /// <summary>본문 높이(스킬 그림이 있는 줄은 그림 높이만큼).</summary>
    private float BodyHeight(string body, float inner)
    {
        if (body.IndexOf('\u0002') < 0)
            return _body!.CalcHeight(new GUIContent(body), inner);
        var total = 0f;
        foreach (var line in body.Split('\n'))
        {
            var (path, _, rest) = LineIcon(line);
            total += path is null
                ? _body!.CalcHeight(new GUIContent(line), inner)
                : Mathf.Max(LineIconSize + 4, _body!.CalcHeight(new GUIContent(rest), inner - LineIconSize - 6));
        }
        return total;
    }

    /// <summary>본문 한 줄: 스킬이면 앞에 둥근 그림(마우스를 올리면 이름), 나머지 글자는 그 오른쪽.</summary>
    private void DrawBodyLine(string line, float inner)
    {
        var (path, name, rest) = LineIcon(line);
        if (path is null)
        {
            GUILayout.Label(line, _body);
            return;
        }
        var h = Mathf.Max(LineIconSize + 4, _body!.CalcHeight(new GUIContent(rest), inner - LineIconSize - 6));
        var row = GUILayoutUtility.GetRect(inner, h, GUILayout.ExpandWidth(true));
        var icon = new Rect(row.x, row.y + 2, LineIconSize, LineIconSize);
        DrawRoundIcon(icon, path, new Color(0.9f, 0.6f, 0.2f));
        GUI.Label(new Rect(icon.xMax + 6, row.y, row.width - LineIconSize - 6, h), rest, _body);
        if (name.Length > 0 && Event.current.type == EventType.Repaint && icon.Contains(Event.current.mousePosition))
        {
            _tipPending = name;
            _tipPendingAt = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
        }
    }

    /// <summary>선택지 창은 설명을 접어 두고 "1. 이름 [추천 0.2]"까지만 보인다(사용자 "아래 설명은 접어놨다가 누르면 나오게").
    /// 설명 아이콘을 누르면 이유까지 다 나온다.</summary>
    private static string OptionsSummary(string body)
    {
        var lines = new List<string>();
        foreach (var line in body.Split('\n'))
        {
            var cut = line.IndexOf("</b></color>", StringComparison.Ordinal);
            if (cut >= 0)
                lines.Add(line.Substring(0, cut + "</b></color>".Length));
            else if (line.Length > 0 && char.IsDigit(line[0]))
                lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    private string ShownBody(Panel panel) =>
        _expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0) ? panel.Body
        : panel.Key == "options" ? OptionsSummary(panel.Body) : "";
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
        _comboRequestPath = Path.Combine(folder, "combo-request.txt");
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
        var text = ReadShared(_busyPath);
        var tab = text.IndexOf('\t');
        _busyHead = tab < 0 ? text.Trim() : text.Substring(0, tab);
        _busyDetail = tab < 0 ? "" : text.Substring(tab + 1).Replace('\u001E', '\n');
    }

    /// <summary>앱이 읽는 중에도 파일을 바꿔 쓸 수 있게(삭제 · 쓰기 공유) 연다: 막으면 앱의 "계산 끝" 쓰기가 실패해 "계산 중"이 남았다.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r", "");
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
        var startMode = "";
        var busy = "";
        var arrange = new List<string>();
        var sellPlan = new List<string>();
        var sellPending = false;
        var roomCosts = new Dictionary<string, double>();
        var fundOrder = new List<string>();
        var fallbacks = new Dictionary<string, double>();
        var rerollBest = "";
        var rerollNo = "";
        string comboStatus = "", comboText = "";
        var comboPicked = 0;
        var comboPicks = new List<string>();
        var exitBest = false;
        Dictionary<string, string[]>? keys = null;
        string boardState = "", boardText = "", boardHead = "", copy = "";
        var sellOrder = new List<string>();
        var curves = new List<(string Label, Color Color, List<float> Values)>();
        var oppCurves = new List<(string Label, Color Color, List<float> Values)>();
        var fightCurves = new List<(string Caption, List<(string Label, Color Color, List<float> Values)> Curves)>();
        var boardStats = new List<(string, string, string)>();
        var boardStatsNow = new List<(string, string, string)>();
        var boardNow = new List<BoardSlot>();
        foreach (var line in ReadShared(_path).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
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
            if (parts[0] == "#fightcurve" && parts.Length >= 3)
            {
                var fc = new List<(string Label, Color Color, List<float> Values)>();
                for (var i = 2; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length < 3)
                        continue;
                    var values = new List<float>();
                    foreach (var v in f[2].Split(','))
                        values.Add(float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : 0f);
                    ColorUtility.TryParseHtmlString(f[1], out var col);
                    if (values.Count > 1)
                        fc.Add((f[0], col, values));
                }
                if (fc.Count > 0)
                    fightCurves.Add((parts[1], fc));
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
            if (parts[0] == "#roomorder")
            {
                // "budget=새로 받을 것의 점수" 다음에 "id=보관 가치".
                foreach (var x in parts.Skip(1))
                {
                    var eq = x.LastIndexOf('=');
                    if (eq > 0 && double.TryParse(x.Substring(eq + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        roomCosts[x.Substring(0, eq)] = v;
                }
                continue;
            }
            if (parts[0] == "#fallback")
            {
                foreach (var x in parts.Skip(1))
                {
                    var eq = x.LastIndexOf('=');
                    if (eq > 0 && double.TryParse(x.Substring(eq + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        fallbacks[x.Substring(0, eq)] = v;
                }
                continue;
            }
            if (parts[0] == "#fund")
            {
                fundOrder = parts.Skip(1).Where(x => x.Length > 0).ToList();
                continue;
            }
            if (parts[0] == "#sellorder")
            {
                sellOrder = parts.Skip(1).Where(x => x.Length > 0).ToList();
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
            if (parts[0] == "#rerollno")
            {
                rerollNo = parts.Length > 1 ? parts[1] : "";
                continue;
            }
            if (parts[0] == "#combo")
            {
                comboStatus = parts.Length > 1 ? parts[1] : "";
                comboText = parts.Length > 2 ? parts[2] : "";
                if (parts.Length > 3)
                    int.TryParse(parts[3], out comboPicked);
                for (var i = 4; i < parts.Length; i++)
                    comboPicks.Add(parts[i].Replace("|", "\n"));
                continue;
            }
            if (parts[0] == "#rerollbest")
            {
                rerollBest = parts.Length > 1 ? parts[1] : "+";
                continue;
            }
            if (parts[0] == "#sellpending")
            {
                sellPending = true;
                continue;
            }
            if (parts[0] == "#sellplan")
            {
                sellPlan = parts.Length >= 3 ? new List<string> { parts[1], parts[2] } : new List<string>();
                continue;
            }
            if (parts[0] == "#arrange")
            {
                arrange = parts.Skip(1).Where(x => x.Length > 0).ToList();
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
            if (parts[0] == "#autosteps")
            {
                if (parts.Length > 1 && int.TryParse(parts[1], out var steps))
                    AutoStepCount = Mathf.Clamp(steps, 1, 500);
                continue;
            }
            if (parts[0] == "#lang")
            {
                Lang.Use(parts.Length > 1 ? parts[1] : "");
                continue;
            }
            if (parts[0] == "#playmode")
            {
                startMode = parts.Length > 1 ? parts[1] : "";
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
                            Skill = f.Length > 4 && f[4] == "s",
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
                if (parts.Length > 5 && float.TryParse(parts[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bw))
                    _borderWidth = Mathf.Clamp(bw, 0f, 10f);
                if (parts.Length > 6 && ColorUtility.TryParseHtmlString(parts[6], out var cb))
                    _borderBest = cb;
                if (parts.Length > 7 && ColorUtility.TryParseHtmlString(parts[7], out var cc))
                    _borderChange = cc;
                _panelOpacity.Clear();
                if (parts.Length > 8)
                    foreach (var pair in parts[8].Split(';'))
                    {
                        var kv = pair.Split('=');
                        if (kv.Length == 2 && float.TryParse(kv[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var po))
                            _panelOpacity[kv[0]] = Mathf.Clamp01(po);
                    }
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
        StartMode = startMode;
        _busy = busy;
        _arrange = arrange;
        _sellPlan = sellPlan;
        SellPending = sellPending;
        SellOrder = sellOrder;
        RoomBudget = roomCosts.TryGetValue("budget", out var budget) ? budget : 0;
        roomCosts.Remove("budget");
        RoomCosts = roomCosts;
        FundOrder = fundOrder;
        Fallbacks = fallbacks;
        RerollBest = rerollBest;
        _rerollNo = rerollNo;
        _comboStatus = comboStatus;
        _comboText = comboText;
        _comboPicked = comboPicked;
        _comboPicks = comboPicks;
        if (comboStatus.Length > 0)
            _comboAskedAt = -1f; // 앱이 받았다.
        ExitBest = exitBest;
        KeyBindings = keys;
        _boardState = boardState;
        _boardText = boardText;
        _boardHead = boardHead;
        _copy = copy;
        _curves = curves;
        _oppCurves = oppCurves;
        _fightCurves = fightCurves;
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
        // 보드 옆 "추천대로 배치" 버튼: 누르면 MenuHotkey 가 한 칸씩 옮긴다(버튼이라 모든 이벤트에서).
        DrawArrangeButton();
        DrawAutoButton();
        DrawComboButton();
        DrawRunMenuButtons();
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

    /// <summary>앱이 보낸 추천 순서(보드 카드 InstanceId, 왼쪽부터). 순서만 바꾸면 될 때만 온다.</summary>
    private List<string> _arrange = new();
    private List<string>? _arrangeRequest;
    private const string ArrangeKey = "arrange-button";
    private bool _arrangeDrag, _arrangeMoved;
    private Vector2 _arrangeDragStart, _arrangeDragOrigin;

    /// <summary>MenuHotkey 가 옮기는 중이면 true(버튼에 "배치 중…").</summary>
    public bool Arranging { get; set; }

    /// <summary>"팔기 추천" 창의 실행 버튼: [팔 카드, 맨 왼쪽에 둘 카드] InstanceId. 비면 버튼 없음.</summary>
    private List<string> _sellPlan = new();
    private List<string>? _sellRequest;

    /// <summary>팔기 추천을 진행 중(보관함 열기 → 대상 맨 왼쪽 → 팔기).</summary>
    public bool Selling { get; set; }

    /// <summary>앱이 팔기 추천(촉매)을 아직 계산 중.</summary>
    public bool SellPending { get; private set; }

    /// <summary>자동 진행용: 지금 팔기 추천(없으면 빈 글).</summary>
    public string SellPlanKey => _sellPlan.Count == 2 ? string.Join("|", _sellPlan) : "";

    public void RequestSell() => _sellRequest = _sellPlan.ToList();

    public List<string>? TakeSellRequest()
    {
        var r = _sellRequest;
        _sellRequest = null;
        return r;
    }

    /// <summary>실행 버튼 글. 단축키가 있으면 같이 보인다(직관적으로).</summary>
    private string SellButtonText => HotkeysEnabled && KeyLabel("sell", "V") is { Length: > 0 } key ? Lang.F($"▶ 실행 [{key}]") : Lang.T("▶ 실행");

    /// <summary>오버레이 파일을 마지막으로 읽은 시각(앱이 추천을 새로 쓰면 바뀐다).</summary>
    public DateTime OverlayTime => _fileTime;

    /// <summary>앱이 계산 중(#busy)인지.</summary>
    public bool Busy => _busy.Length > 0;

    /// <summary>추천 배치가 있어 "추천대로 배치"를 누를 수 있는지.</summary>
    public bool CanArrange => _arrange.Count >= 2;

    /// <summary>추천 배치 순서(같은 추천을 자동 진행이 되풀이하지 않게 알아보는 값).</summary>
    public string ArrangeOrderKey => string.Join("|", _arrange);

    /// <summary>추천 진행 남은 횟수(0 = 안 함). MenuHotkey 가 줄인다.</summary>
#if AUTOPLAY
    public int AutoSteps { get; set; }
#else
    public int AutoSteps => 0;
#endif

    /// <summary>이번 추천 진행의 전체 횟수(버튼 · K 키는 AutoStepCount).</summary>
    public int AutoTotal { get; set; } = 3;

#if AUTOPLAY
    /// <summary>
    /// 파일로 받은 추천 진행 횟수(auto-request.txt 에 숫자, 0 = 멈춤, 없으면 null) — 마우스 없이 오래 이어서 진행해
    /// 데이터를 쌓을 때(사용자 "니가 추천한거 대로 눌러서 데이터 쌓아봐"). 10초 넘은 파일은 버린다.
    /// </summary>
    public int? TakeAutoFileRequest()
    {
        if (Time.unscaledTime < _autoFileAt)
            return null;
        _autoFileAt = Time.unscaledTime + 0.5f;
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(_comboRequestPath)!, "auto-request.txt");
            if (!File.Exists(path))
                return null;
            var fresh = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds < 10;
            var text = File.ReadAllText(path).Trim();
            File.Delete(path);
            return fresh && int.TryParse(text, out var n) ? Mathf.Clamp(n, 0, 500) : (int?)null;
        }
        catch (IOException)
        {
            return null; // 쓰는 중이면 다음에.
        }
    }

    private float _autoFileAt;
    private float _runsFileAt;

    /// <summary>판 이어 하기 중이면 "2/5판"(진행 단추에 보인다).</summary>
    public string RunsText { get; set; } = "";

    /// <summary>앱의 시작 버튼이 쓴 판 수(run-request.txt, 0 = 멈춤, 없으면 null). 게임이 켜지는 동안 기다릴 수 있게 5분까지 받는다.</summary>
    public int? TakeRunsRequest()
    {
        if (Time.unscaledTime < _runsFileAt)
            return null;
        _runsFileAt = Time.unscaledTime + 0.5f;
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(_comboRequestPath)!, "run-request.txt");
            if (!File.Exists(path))
                return null;
            var fresh = (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds < 300;
            var text = File.ReadAllText(path).Trim();
            File.Delete(path);
            return fresh && int.TryParse(text, out var n) ? Mathf.Clamp(n, 0, 99) : (int?)null;
        }
        catch (IOException)
        {
            return null; // 쓰는 중이면 다음에.
        }
    }

    public bool WriteRunsStatus(string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(_comboRequestPath)!, "run-status.txt"), text);
            return true;
        }
        catch (IOException)
        {
            return false; // 앱이 읽는 중이면 다음에.
        }
    }

    private bool _autoRequest;
#endif
    private bool _recommendRequest;

    /// <summary>"추천 1번" 버튼: N 키와 같게 추천 1순위 하나만 실행(사용자 "N 추천도 마우스로 클릭할 수 있게").</summary>
    public bool TakeRecommendRequest()
    {
        var r = _recommendRequest;
        _recommendRequest = false;
        return r;
    }

#if AUTOPLAY
    /// <summary>K 키 · 버튼: 추천 진행 시작(진행 중이면 멈춤).</summary>
    public void RequestAuto() => _autoRequest = true;

    /// <summary>S 키: 진행 중이면 멈춘다(시작은 하지 않음). 멈췄으면 true.</summary>
    public bool StopAuto()
    {
        _autoRequest = false;
        if (AutoSteps <= 0)
            return false;
        AutoSteps = 0;
        return true;
    }

    public bool TakeAutoRequest()
    {
        var r = _autoRequest;
        _autoRequest = false;
        return r;
    }
#endif

    private const string AutoKey = "auto-button";
    private const string RecommendKey = "recommend-button";
    private string? _dragKey;
    private bool _dragMoved;
    private Vector2 _dragStart, _dragOrigin;

    /// <summary>
    /// "추천 진행" 버튼(사용자 "추천진행 버튼 오버레이로"): 누르면 추천대로 설정한 횟수(기본 3)만큼 이어서, 진행 중에 누르면 멈춤.
    /// 그 왼쪽 "추천 1번" 버튼 = N 키. 둘 다 따로 끌어 옮기고(사용자 "오버레이 각각 움직일 수 있게"), 오른쪽 클릭이면 원래 자리.
    /// </summary>
    private void DrawAutoButton()
    {
        if (MenuHotkey.PlayButton != null || (_panels.Count == 0 && _badges.Count == 0 && AutoSteps == 0))
            return; // 메인 메뉴에서는 게임 단추를 가린다.
        EnsureStyles();
        var style = new GUIStyle(_title!) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
        var autoDefault = new Vector2(Screen.width * 0.5f, Screen.height * 0.07f);
#if AUTOPLAY
        var key = HotkeysEnabled ? KeyLabel("auto", "K") : "";
        if (HotkeysEnabled && AutoSteps > 0 && KeyLabel("autostop", "S") is { Length: > 0 } stopKey)
            key = stopKey + Lang.T(" 멈춤");
        var text = AutoSteps > 0
            ? (RunsText.Length > 0 ? Lang.F($"■ {RunsText} 진행 중") : Lang.F($"■ 진행 중 {AutoTotal + 1 - AutoSteps}/{AutoTotal}")) + (key.Length > 0 ? $" [{key}]" : "")
            : Lang.F($"▶ 추천 진행 ×{AutoStepCount}") + (key.Length > 0 ? $" [{key}]" : "");
        var size = style.CalcSize(new GUIContent(text));
        float w = size.x + 20, h = size.y + 12;
        autoDefault.x -= w / 2;
        DragButton(AutoKey, autoDefault, w, h, text, style,
            AutoSteps > 0 ? new Color(0.85f, 0.55f, 0.1f) : new Color(0.14f, 0.6f, 0.25f), () => _autoRequest = true);
        if (AutoSteps > 0)
            return;
#endif
        var nKey = HotkeysEnabled ? KeyLabel("recommend", "N") : "";
        var nText = Lang.T("▶ 추천 1번") + (nKey.Length > 0 ? $" [{nKey}]" : "");
        var nSize = style.CalcSize(new GUIContent(nText));
        var nw = nSize.x + 20;
        // 처음 자리: 진행 버튼 처음 자리의 왼쪽.
        DragButton(RecommendKey, new Vector2(Mathf.Max(0, autoDefault.x - nw - 6), autoDefault.y), nw, nSize.y + 12, nText, style,
            new Color(0.12f, 0.45f, 0.75f), () => _recommendRequest = true);
    }

    private const string ComboKey = "combo-button";
    private readonly string _comboRequestPath;
    private string _rerollNo = "", _comboStatus = "", _comboText = "";
    private float _comboAskedAt = -1f;
    private int _comboPicked; // 1 · 2, 안 고름 0
    private List<string> _comboPicks = new();

    /// <summary>조합 계산 버튼이 보이는 때(키도 이때만 듣는다).</summary>
    private bool ComboAvailable => (_panels.Count > 0 || _badges.Count > 0) && !TheBazaar.Data.IsInCombat;
    private bool ComboRunning => _comboStatus == "run" || (_comboAskedAt >= 0 && Time.unscaledTime - _comboAskedAt < 5f);

    private string PickKey(int number)
    {
        var key = HotkeysEnabled ? KeyLabel("combo" + number, number == 1 ? "Z" : "X") : "";
        return key.Length > 0 ? $" [{key}]" : "";
    }

    /// <summary>"조합 계산" 버튼 · 키: 앱에 계산을 부탁한다(계산 중이면 무시).</summary>
    public void RequestCombo()
    {
        if (!ComboAvailable || ComboRunning)
            return;
        try
        {
            File.WriteAllText(_comboRequestPath, "1");
            _comboStatus = _comboText = "";
            _comboAskedAt = Time.unscaledTime;
        }
        catch (IOException ex)
        {
            _warn(Lang.T("조합 계산 요청 실패: ") + ex.Message);
        }
    }

    /// <summary>추천 1 · 2 버튼 · 키: 그 조합을 고르거나, 이미 고른 것이면 푼다.</summary>
    public void PickCombo(int number)
    {
        if (!ComboAvailable || ComboRunning || number > _comboPicks.Count)
            return;
        try
        {
            File.WriteAllText(_comboRequestPath, "pick " + number);
            _comboPicked = _comboPicked == number ? 0 : number; // 앱이 곧 같은 값을 보낸다.
        }
        catch (IOException ex)
        {
            _warn(Lang.T("조합 고르기 실패: ") + ex.Message);
        }
    }

    /// <summary>런 도중 "게임 종료" · "항복" 단추(오른쪽 아래 — 위쪽은 선택지 추천 창이 덮는다, 끌어서 옮김). 두 번 눌러야 한다.</summary>
    private void DrawRunMenuButtons()
    {
        if (RunMenu is not { Available: true } menu)
            return;
        EnsureStyles();
        var style = new GUIStyle(_title!) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
        var at = new Vector2(Screen.width * 0.99f, Screen.height * 0.955f);
        foreach (var (command, key, name) in new[] { (RunMenu.Command.Quit, "quit", Lang.T("게임 종료")), (RunMenu.Command.Concede, "concede", Lang.T("항복")) })
        {
            var armed = menu.Armed == command;
            var blocked = command == RunMenu.Command.Concede && !menu.CanConcede;
            var hotkey = HotkeysEnabled ? KeyLabel(key, "") : "";
            var text = armed ? Lang.F($"한 번 더 누르면 {name}") : name + (hotkey.Length > 0 ? $" [{hotkey}]" : "");
            var size = style.CalcSize(new GUIContent(text));
            float w = size.x + 20, h = size.y + 12;
            DragButton(key + "-button", new Vector2(at.x - w, at.y), w, h, text, style,
                armed ? new Color(0.9f, 0.2f, 0.2f) : blocked ? new Color(0.35f, 0.35f, 0.35f) : new Color(0.5f, 0.25f, 0.25f), () => menu.Press(command));
            // 확인 글로 넓어져도 옆 단추가 밀리지 않게 평소 폭으로 자리를 잡는다.
            at.x -= style.CalcSize(new GUIContent(Lang.T("한 번 더 누르면 ") + name)).x + 26;
        }
    }

    /// <summary>
    /// "조합 계산" 버튼: 앱에 가진 아이템의 조합 전체를 훑어 달라고 한다(combo-request.txt). 결과는 버튼 아래 줄에,
    /// 찾은 조합은 추천 배치로 떠서 "추천대로 배치"로 옮긴다(사용자 "조합 계산 버튼 … 더 강한 딜이 나올 조합이 있는지 찾게").
    /// </summary>
    private void DrawComboButton()
    {
        if (MenuHotkey.PlayButton != null)
            return;
        if (!ComboAvailable)
            return;
        EnsureStyles();
        var asked = _comboAskedAt >= 0;
        var running = ComboRunning;
        var comboKey = HotkeysEnabled ? KeyLabel("combo", "C") : "";
        var text = running ? Lang.T("조합 계산 중…") : Lang.T("◆ 조합 계산") + (comboKey.Length > 0 ? $" [{comboKey}]" : "");
        if (!running && asked)
            text += Lang.T("\n앱이 응답하지 않음(도우미 앱을 켜 주세요)");
        else if (!running && _comboText.Length > 0)
        {
            var arrangeKey = HotkeysEnabled ? KeyLabel("arrange", "M") : "";
            text += "\n" + _comboText.Replace(" · ", "\n") +
                    (_comboPicks.Count == 0 ? "" : _comboPicked > 0
                        ? Lang.F($"\n추천 {_comboPicked} 고름 → 추천대로 배치") + (arrangeKey.Length > 0 ? $" [{arrangeKey}]" : "")
                        : Lang.T("\n아래에서 고르세요"));
        }
        var style = new GUIStyle(_title!) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
        var size = style.CalcSize(new GUIContent(text));
        float w = size.x + 20, h = size.y + 12;
        // 처음 자리: 추천 진행 버튼 처음 자리의 오른쪽.
        DragButton(ComboKey, new Vector2(Screen.width * 0.6f, Screen.height * 0.07f), w, h, text, style,
            running ? new Color(0.5f, 0.5f, 0.5f) : _comboStatus == "found" ? new Color(0.14f, 0.6f, 0.25f) : new Color(0.5f, 0.3f, 0.75f), RequestCombo);
        if (running || _comboPicks.Count == 0)
            return;
        // 추천 1 · 2: 누르면 그 조합이 추천 배치가 된다(고른 것을 다시 누르면 평소 추천으로). 버튼 바로 아래에 나란히 쌓는다.
        var at = _layout.TryGetValue(ComboKey, out var moved)
            ? new Vector2(Mathf.Clamp(moved.x, 0, Screen.width - w), Mathf.Clamp(moved.y, 0, Screen.height - h))
            : new Vector2(Screen.width * 0.6f, Screen.height * 0.07f);
        var pickStyle = new GUIStyle(style) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(8, 8, 4, 4) };
        var labels = _comboPicks.Select((p, i) => (_comboPicked == i + 1 ? "✔ " : "") + Lang.F($"추천 {i + 1}{PickKey(i + 1)}\n") + p).ToList();
        var sizes = labels.Select(l => pickStyle.CalcSize(new GUIContent(l))).ToList();
        var total = sizes.Sum(s => s.y + 10);
        var y = at.y + h + 4;
        if (y + total > Screen.height) // 아래가 모자라면 버튼 위로.
            y = Mathf.Max(0, at.y - total);
        for (var i = 0; i < labels.Count; i++)
        {
            var number = i + 1;
            var x = Mathf.Clamp(at.x, 0, Mathf.Max(0, Screen.width - sizes[i].x - 12));
            DragButton("combo-pick" + number, new Vector2(x, y), sizes[i].x + 12, sizes[i].y + 6, labels[i], pickStyle,
                _comboPicked == number ? new Color(0.14f, 0.6f, 0.25f) : new Color(0.3f, 0.35f, 0.45f), () => PickCombo(number));
            y += sizes[i].y + 10;
        }
    }

    /// <summary>끌어 옮길 수 있는 버튼: 왼쪽 클릭(끌지 않음) = 누름, 끌면 옮김(자리 저장), 오른쪽 클릭 = 처음 자리.</summary>
    private void DragButton(string key, Vector2 defaultPos, float w, float h, string text, GUIStyle style, Color edge, Action onClick)
    {
        var box = new Rect(defaultPos.x, defaultPos.y, w, h);
        if (_layout.TryGetValue(key, out var saved))
            box.position = new Vector2(Mathf.Clamp(saved.x, 0, Screen.width - w), Mathf.Clamp(saved.y, 0, Screen.height - h));
        var e = Event.current;
        if (e.type == EventType.MouseDown && box.Contains(e.mousePosition))
        {
            if (e.button == 1)
            {
                _layout.Remove(key);
                SaveLayout();
                e.Use();
                return;
            }
            if (e.button == 0)
            {
                _dragKey = key;
                _dragMoved = false;
                _dragStart = e.mousePosition;
                _dragOrigin = box.position;
                e.Use();
            }
        }
        else if (_dragKey == key && e.type == EventType.MouseDrag)
        {
            var delta = e.mousePosition - _dragStart;
            if (delta.magnitude > 4)
                _dragMoved = true;
            if (_dragMoved)
            {
                box.position = _dragOrigin + delta;
                _layout[key] = new Rect(box.x, box.y, w, 100);
            }
            e.Use();
        }
        else if (_dragKey == key && e.type == EventType.MouseUp)
        {
            _dragKey = null;
            if (_dragMoved)
                SaveLayout();
            else
                onClick();
            e.Use();
        }
        if (e.type == EventType.Repaint)
        {
            var k = box.Contains(e.mousePosition) ? 0.8f : 0.55f;
            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), edge);
            Fill(box, new Color(edge.r * k, edge.g * k, edge.b * k, Mathf.Max(0.85f, _opacity)));
        }
        GUI.Label(box, text, style);
    }

    /// <summary>단축키(M)로 "추천대로 배치"를 누른 것과 같게.</summary>
    public void RequestArrange()
    {
        if (!Arranging && _arrange.Count >= 2)
            _arrangeRequest = _arrange.ToList();
    }

    /// <summary>버튼을 눌러 생긴 배치 요청(한 번 꺼내면 비운다).</summary>
    public List<string>? TakeArrangeRequest()
    {
        var request = _arrangeRequest;
        _arrangeRequest = null;
        return request;
    }

    /// <summary>
    /// 보드 맨 왼쪽 카드 왼쪽에 "추천대로 배치" 버튼(사용자 "보드 한쪽에 오버레이로 버튼 있어서 추천대로 누르면 추천대로 배열되게").
    /// 왼쪽에 자리가 없으면 맨 오른쪽 카드 오른쪽에.
    /// </summary>
    private void DrawArrangeButton()
    {
        if ((_arrange.Count < 2 && !Arranging) || _cards.Count == 0)
            return;
        var camera = Camera.main;
        if (camera == null)
            return;
        Rect? left = null, right = null;
        foreach (var id in _arrange)
        {
            if (!_cards.TryGetValue(id, out var card) || card == null || !card.isActiveAndEnabled || ScreenRect(camera, card) is not Rect r)
                continue;
            if (left is null || r.xMin < left.Value.xMin)
                left = r;
            if (right is null || r.xMax > right.Value.xMax)
                right = r;
        }
        if (left is not Rect lr || right is not Rect rr)
            return;
        EnsureStyles();
        var key = HotkeysEnabled ? KeyLabel("arrange", "M") : "";
        var text = Arranging ? Lang.T("배치 중…") : Lang.T("⇄ 추천대로\n배치") + (key.Length > 0 ? $" [{key}]" : "");
        var style = new GUIStyle(_title!) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
        var size = style.CalcSize(new GUIContent(text));
        float w = size.x + 20, h = size.y + 14;
        var box = new Rect(lr.xMin - w - 12, lr.center.y - h / 2, w, h);
        if (box.x < 2)
            box.x = Mathf.Min(rr.xMax + 12, Screen.width - w - 2);
        // 끌어서 옮긴 자리가 있으면 거기(사용자 "추천대로 배치 버튼도 드래그 앤 드롭으로 옮길 수 있게"). 오른쪽 클릭 = 원래 자리로.
        if (_layout.TryGetValue(ArrangeKey, out var saved))
            box.position = new Vector2(Mathf.Clamp(saved.x, 0, Screen.width - w), Mathf.Clamp(saved.y, 0, Screen.height - h));
        var e = Event.current;
        if (e.type == EventType.MouseDown && box.Contains(e.mousePosition))
        {
            if (e.button == 1)
            {
                _layout.Remove(ArrangeKey);
                SaveLayout();
                e.Use();
                return;
            }
            if (e.button == 0)
            {
                _arrangeDrag = true;
                _arrangeMoved = false;
                _arrangeDragStart = e.mousePosition;
                _arrangeDragOrigin = box.position;
                e.Use();
            }
        }
        else if (_arrangeDrag && e.type == EventType.MouseDrag)
        {
            var delta = e.mousePosition - _arrangeDragStart;
            if (delta.magnitude > 4)
                _arrangeMoved = true;
            if (_arrangeMoved)
            {
                box.position = _arrangeDragOrigin + delta;
                _layout[ArrangeKey] = new Rect(box.x, box.y, w, 100);
            }
            e.Use();
        }
        else if (_arrangeDrag && e.type == EventType.MouseUp)
        {
            _arrangeDrag = false;
            if (_arrangeMoved)
                SaveLayout();
            else if (!Arranging)
                _arrangeRequest = _arrange.ToList(); // 끌지 않고 뗐으면 누른 것.
            e.Use();
        }
        var hover = box.Contains(e.mousePosition);
        if (Event.current.type == EventType.Repaint)
        {
            var edge = Arranging ? new Color(0.5f, 0.5f, 0.5f) : new Color(0.0f, 0.47f, 0.83f);
            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), edge);
            Fill(box, new Color(edge.r * (hover ? 0.8f : 0.55f), edge.g * (hover ? 0.8f : 0.55f), edge.b * (hover ? 0.8f : 0.55f), Mathf.Max(0.85f, _opacity)));
        }
        GUI.Label(box, text, style);
    }

    /// <summary>첫 화면의 "선택한 캐릭터" 두 줄: 영웅 변경 · 수집품 버튼 아래. 첫 화면에서는 창 제목 글자가 안 나와 직접 그린다.</summary>
    private void DrawHeroPick(Panel panel)
    {
        if (Event.current.type != EventType.Repaint)
            return;
        var head = new GUIContent(panel.Title);
        var body = new GUIContent(panel.Body);
        var headSize = _title!.CalcSize(head);
        var bodySize = panel.Body.Length > 0 ? _summary!.CalcSize(body) : Vector2.zero;
        var box = new Rect(Screen.width * 0.021f, Screen.height * 0.395f, Mathf.Max(headSize.x, bodySize.x) + 20, headSize.y + bodySize.y + 14);
        Fill(box, new Color(0.06f, 0.06f, 0.08f, 0.85f));
        GUI.Label(new Rect(box.x + 10, box.y + 6, headSize.x, headSize.y), head, _title);
        if (bodySize.y > 0)
            GUI.Label(new Rect(box.x + 10, box.y + 8 + headSize.y, bodySize.x, bodySize.y), body, _summary);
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
            if (panel.Key == "hero")
            {
                DrawHeroPick(panel);
                continue;
            }
            if (!_layout.TryGetValue(panel.Key, out var rect))
                rect = DefaultRect(panel.Key, i);
            // 배치 창은 그림 크기 설정만큼 넓힌다(화면 밖으로 나가면 안쪽으로 당긴다).
            if (panel.Key == "placement" && _board.Count > 0)
            {
                rect.width = Mathf.Min(Screen.width * 0.175f * _boardScale, Screen.width * 0.95f);
                _boardInner = rect.width - 16;
                // 그래프는 그림 오른쪽에(사용자 "그래프는 이미지 오른쪽에 … 아래로 너무 길어"): 창을 그만큼 넓힌다.
                if (WideCompare)
                    rect.width = Mathf.Min(rect.width + _boardInner + 10 + SideCurveWidth() + 10, Screen.width * 0.95f);
                else if (SideCurves)
                    rect.width = Mathf.Min(rect.width + SideCurveWidth() + 10 + SideStatsWidth() + 10, Screen.width * 0.95f);
                rect.x = Mathf.Min(rect.x, Screen.width - rect.width);
            }
            // 높이는 내용에 맞춘다(폭은 그대로): 그림 줄 + 설명 단추 + (펼쳤으면) 설명.
            var inner = rect.width - 16;
            // "설명 보기"는 제목줄(복사 버튼 왼쪽)에 있어 따로 줄을 차지하지 않는다.
            // 배치 창은 아래 여백 없이(사용자 "아래쪽 패딩 빼고"): 그림 · 그래프 줄이 창 끝까지.
            // 배치 창은 제목줄 없이(사용자 "이거 한줄도 접게"): 버튼은 오른쪽 아래에.
            var height = Bare(panel) ? BareTop + 2f : _window!.padding.top + 12f;
            if (panel.Key == "placement" && WideCompare)
                height += WideCompareHeight();
            else if (panel.Key == "placement" && _board.Count > 0)
                height += BoardRowHeight();
            if (panel.Key == "placement" && _busy == "sim" && _busyOpen && _busyDetail.Length > 0)
                height += _body!.CalcHeight(new GUIContent(_busyDetail), inner) + 6;
            // 지금 배치(그림 + 내역)와 "지금 / 추천" 머리글 두 줄.
            if (panel.Key == "placement" && Compare && !WideCompare)
                height += BoardHeight(_boardInner) + 4 + StatsHeight(inner, _boardStatsNow) + 4;
            if (panel.Key == "placement" && UseStats)
                height += SideCurves ? 0 : (_curves.Count > 0 ? CurveHeight(inner) : _body!.CalcHeight(new GUIContent(_boardHead), inner)) + StatsHeight(inner) + 4;
            else if (panel.Key == "placement" && _boardText.Length > 0)
                height += _body!.CalcHeight(new GUIContent(_boardText), inner) + 2;
            if (panel.Lead.Length > 0)
                height += _body!.CalcHeight(new GUIContent(panel.Lead), inner) + 2;
            if (panel.Key == "opponent" && _oppCurves.Count > 0)
                height += OppCurveHeight(inner) + 4;
            if (panel.Key == "fights")
                height += FightsHeight(inner);
            foreach (var iconRow in IconRows(panel.Key))
                height += _body!.CalcHeight(new GUIContent(iconRow.Caption), inner) + IconsHeight(iconRow.Cards, inner, iconRow.Scale) + 4;
            if (ShownBody(panel) is { Length: > 0 } shown)
                height += BodyHeight(shown, inner);
            // 배치 창 맨 아래 버튼 줄(계산 중 · 설명 · 복사 · 접기)은 내용 아래 따로 한 줄을 둔다: 배경 없이 그려도 내용과 겹치지 않게
            // (사용자 "계산 중 배경색 투명으로, 아래 한 줄 더 나오게 하면 되잖아").
            if (Bare(panel))
                height += _window!.padding.top;
            if (_collapsed.Contains(panel.Key))
                height = _window!.padding.top + 4;
            // 접은 배치 창(사용자 "접으면 자리 추천 있는 경우만 아이콘으로"): 다시 놓을 게 있으면 작은 아이콘,
            // 없으면 다른 창처럼 제목줄만 남긴다(사용자 "접으면 아무것도 안 나오는 것들은 제목이라도").
            if (panel.Key == "placement" && _collapsed.Contains(panel.Key) && _boardState == "change")
            {
                DrawPlacementIcon(panel.Key, rect);
                continue;
            }
            rect.height = Mathf.Min(height, Screen.height * 0.9f);
            var size = rect.size;
            var title = panel.Title;
            // 제목 글자가 없는 창(배치)도 접으면 무슨 창인지 보이게.
            if (title.Length == 0 && _collapsed.Contains(panel.Key))
                title = panel.Key == "placement" ? Lang.T("배치 추천") : panel.Key;
            var style = _window!;
            if (Bare(panel))
            {
                style = new GUIStyle(_window) { padding = new RectOffset(_window.padding.left, _window.padding.right, (int)BareTop, _window.padding.bottom) };
                title = "";
            }
            if (_panelOpacity.TryGetValue(panel.Key, out var alpha) && Mathf.Abs(alpha - _opacity) > 0.005f)
            {
                if (style == _window)
                    style = new GUIStyle(_window);
                style.normal.background = style.onNormal.background = BackTexture(alpha);
            }
            var moved = GUI.Window(0x5BA2A0 + i, rect, id => DrawPanel(panel, size), title, style);
            moved.x = Mathf.Clamp(moved.x, 0, Screen.width - 40);
            moved.y = Mathf.Clamp(moved.y, 0, Screen.height - 30);
            if (moved.x != rect.x || moved.y != rect.y)
                _layoutDirty = true;
            _layout[panel.Key] = moved;
        }
        if (_layoutDirty && Event.current.type == EventType.MouseUp)
            SaveLayout();
        DrawMenu();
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

    /// <summary>제목줄 오른쪽 아이콘들(복사 · 접기)이 차지하는 폭.</summary>
    private float TitleIconsWidth(Panel panel)
    {
        var h = _window!.padding.top;
        return h + 4;
    }

    /// <summary>제목줄의 "설명 보기" 자리: 복사 버튼(없으면 접기 버튼) 바로 왼쪽.</summary>
    private Rect ExplainRect(Panel panel, Vector2 size)
    {
        // 아이콘 하나(사용자 "설명 보기는 아이콘 하나로"): 복사 버튼과 같은 크기.
        var h = (float)_window!.padding.top;
        return new Rect(size.x - TitleIconsWidth(panel) - 4 - h, RowTop(panel, size), h, h);
    }

    private bool UseStats => _boardHead.Length > 0 && _boardStats.Count > 0;

    /// <summary>바꾸라고 할 때: 지금 배치를 추천과 나란히 그린다.</summary>
    private bool Compare => _boardNow.Count > 0 && _board.Count > 0;

    /// <summary>누적 피해 그래프를 배치 그림 오른쪽에 둘지(그래프 · 그림이 다 있을 때).</summary>
    private bool SideCurves => UseStats && _curves.Count > 0 && _board.Count > 0;

    /// <summary>배치 그림 칸 폭(창 안쪽 폭에서 옆 그래프를 뺀 것).</summary>
    private float _boardInner = 300f;

    private float SideCurveWidth() => Mathf.Max(240f, _boardInner * 0.7f);

    /// <summary>추천 배치 그림 줄 높이: 옆 그래프가 있으면 그래프가 읽힐 만큼(최소 130).</summary>
    private float SideStatsWidth()
    {
        var width = Mathf.Max(200f, _boardInner * 0.45f);
        // 내역이 많으면(피해 · 독 · 연소 · 회복 · 빙결 · 감속 · 가속 …) 한 줄에 하나씩 세로로 길게 늘어진다:
        // 세 칸씩 놓이게 넓혀 높이를 줄인다(사용자 "3열로 나오게, 그래서 높이를 줄여").
        if (_body is null || _boardStats.Count < 4)
            return width;
        var widest = 0f;
        foreach (var (_, label, value) in _boardStats)
            widest = Mathf.Max(widest, _body.fontSize * 1.15f + 3 + _body.CalcSize(new GUIContent($"{label} <b>{value}</b>")).x + 16);
        return Mathf.Max(width, widest * 3 + 2);
    }

    /// <summary>
    /// 바꾸라고 할 때 가로로: [지금 배치 그림 + 내역] [추천 배치 그림 + 내역] [누적 피해 그래프]
    /// (사용자 "추천 배치 오른쪽으로 나오게 해서 가로로 길게"). 그래프가 없으면 예전처럼 위아래로.
    /// </summary>
    private bool WideCompare => Compare && SideCurves;

    // "지금 배치 / 추천 배치" 머리글 줄은 없앴다(사용자 "배치 추천 타이틀 빼 — 두꺼워지기만 한다"): 그림 왼쪽 위에 작은 꼬리표로.
    private float WideLabelHeight() => 0;

    /// <summary>보드 그림 왼쪽 위 작은 꼬리표("지금" · "추천"). 높이를 더 쓰지 않는다.</summary>
    private void BoardTag(Rect board, string text, Color color)
    {
        var style = new GUIStyle(_body!) { wordWrap = false, fontStyle = FontStyle.Bold, fontSize = Mathf.RoundToInt(_body!.fontSize * 0.75f), alignment = TextAnchor.MiddleCenter };
        var size = style.CalcSize(new GUIContent(text));
        var r = new Rect(board.x + 2, board.y + 2, size.x + 8, size.y + 2);
        Fill(r, new Color(0f, 0f, 0f, 0.7f));
        style.normal.textColor = color;
        GUI.Label(r, text, style);
    }

    private float WideCompareHeight() => Mathf.Max(
        WideLabelHeight() + BoardHeight(_boardInner) + 4 +
        Mathf.Max(StatsHeight(_boardInner, _boardStatsNow), StatsHeight(_boardInner, _boardStats)),
        CurveHeight(SideCurveWidth()));

    private void DrawWideCompare()
    {
        var height = WideCompareHeight();
        var area = GUILayoutUtility.GetRect(10, height, GUILayout.ExpandWidth(true));
        var label = WideLabelHeight();
        void Column(float x, string title, List<BoardSlot> cards, List<(string, string, string)> stats)
        {
            var bh = BoardHeight(_boardInner);
            var boardRect = new Rect(x, area.y + label, _boardInner, bh);
            DrawBoard(boardRect, cards);
            BoardTag(boardRect, title, title == Lang.T("지금") ? new Color(0.62f, 0.65f, 0.68f) : new Color(1f, 0.71f, 0.33f));
            DrawStats(new Rect(x, area.y + label + bh + 4, _boardInner, StatsHeight(_boardInner, stats)), stats);
        }
        Column(area.x, Lang.T("지금"), _boardNow, _boardStatsNow);
        var x1 = area.x + _boardInner + 10;
        Column(x1, Lang.T("추천"), _board, _boardStats);
        var x2 = x1 + _boardInner + 10;
        DrawCurves(new Rect(x2, area.y, Mathf.Max(60f, area.xMax - x2), height));
    }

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

    /// <summary>접은 배치 창 자리에 그리는 "⇄" 아이콘: 누르면 창을 다시 편다.</summary>
    private void DrawPlacementIcon(string key, Rect rect)
    {
        var size = _window!.padding.top * 1.6f;
        var box = new Rect(rect.x, rect.y, size, size);
        var hover = box.Contains(Event.current.mousePosition);
        if (Event.current.type == EventType.Repaint)
        {
            var edge = new Color(1f, 0.6f, 0.15f);
            var k = hover ? 0.8f : 0.55f;
            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), edge);
            Fill(box, new Color(edge.r * k, edge.g * k, edge.b * k, Mathf.Max(0.85f, _opacity)));
        }
        var style = new GUIStyle(_title!) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
        if (GUI.Button(box, "⇄", style))
            _collapsed.Remove(key);
    }

    /// <summary>제목줄 없이 그리는 창(배치 창): 접기 · 설명 · 복사 · 계산 중 표시는 오른쪽 아래 한 줄에.</summary>
    private bool Bare(Panel panel) => panel.Key == "placement" && !_collapsed.Contains(panel.Key);

    private const float BareTop = 6f;

    /// <summary>제목줄 버튼들이 놓이는 줄의 위쪽 y: 보통 창은 0(제목줄), 배치 창은 창 맨 아래 줄.</summary>
    private float RowTop(Panel panel, Vector2 size) => Bare(panel) ? size.y - _window!.padding.top - 3 : 0;

    /// <summary>제목줄 오른쪽 위 메뉴 아이콘(⋮): 누르면 설명 보기 · 복사 · 접기 메뉴가 열린다
    /// (사용자 "이 세 개를 오른쪽 위에 작은 아이콘 누르면 컨텍스트 메뉴로").</summary>
    private void DrawCollapseToggle(Panel panel, Vector2 size)
    {
        var h = _window!.padding.top;
        var b = new Rect(size.x - h - 4, RowTop(panel, size) + 1, h, h - 2);
        var open = _menuKey == panel.Key;
        if (GUI.Button(b, GUIContent.none, GUIStyle.none))
        {
            _menuKey = open ? null : panel.Key;
            var corner = GUIUtility.GUIToScreenPoint(new Vector2(b.xMax, Bare(panel) ? b.y : b.yMax));
            _menuAt = corner;
            _menuUp = Bare(panel);
        }
        if (Event.current.type == EventType.Repaint)
        {
            _menuButtons[panel.Key] = new Rect(GUIUtility.GUIToScreenPoint(b.position), b.size);
            var c = open ? new Color(0.35f, 0.7f, 1f) : b.Contains(Event.current.mousePosition) ? Color.white : new Color(0.75f, 0.75f, 0.75f);
            var d = Mathf.Max(3f, h * 0.13f);
            for (var k = -1; k <= 1; k++)
                Fill(new Rect(b.center.x - d / 2, b.center.y + k * d * 1.8f - d / 2, d, d), c);
        }
    }

    private string? _menuKey;
    private Vector2 _menuAt;
    private bool _menuUp;
    private readonly Dictionary<string, Rect> _menuButtons = new();
    private GUIStyle? _menuWindow;

    /// <summary>메뉴 아이콘으로 연 창 메뉴: 모든 창 위에 따로 그린다(창 밖으로 나가도 잘리지 않게).</summary>
    private void DrawMenu()
    {
        if (_menuKey is null)
            return;
        var panel = _panels.FirstOrDefault(p => p.Key == _menuKey);
        if (panel is null)
        {
            _menuKey = null;
            return;
        }
        var collapsed = _collapsed.Contains(panel.Key);
        var items = new List<(string Label, Action Act)>();
        if (panel.Body.Length > 0 && !collapsed)
        {
            var shown = _expanded.Contains(panel.Key);
            items.Add((shown ? Lang.T("설명 접기") : Lang.T("설명 보기"), () =>
            {
                if (!_expanded.Remove(panel.Key))
                    _expanded.Add(panel.Key);
            }));
        }
        if (panel.Key is "placement" or "options" && _copy.Length > 0)
            items.Add((Lang.T("보고서 복사"), () =>
            {
                GUIUtility.systemCopyBuffer = _copy;
                _copiedAt = Time.realtimeSinceStartup;
            }));
        items.Add((collapsed ? Lang.T("창 펼치기") : Lang.T("창 접기"), () =>
        {
            if (!_collapsed.Remove(panel.Key))
                _collapsed.Add(panel.Key);
        }));
        if (_menuWindow == null)
        {
            var back = new Texture2D(1, 1);
            back.SetPixel(0, 0, new Color(0.08f, 0.08f, 0.11f, 0.98f));
            back.Apply();
            _menuWindow = new GUIStyle(GUI.skin.box) { padding = new RectOffset(0, 0, 0, 0), border = new RectOffset(0, 0, 0, 0) };
            _menuWindow.normal.background = back;
            _menuWindow.onNormal.background = back;
        }
        var style = new GUIStyle(_body!) { wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 10, 0, 0) };
        var rowH = _body!.fontSize + 14f;
        var w = items.Max(it => style.CalcSize(new GUIContent(it.Label)).x) + 20;
        var h = rowH * items.Count + 6;
        var x = Mathf.Clamp(_menuAt.x - w, 0, Screen.width - w);
        var y = Mathf.Clamp(_menuUp ? _menuAt.y - h - 2 : _menuAt.y + 2, 0, Screen.height - h);
        var rect = new Rect(x, y, w, h);
        // 메뉴 밖을 누르면 닫는다(메뉴 아이콘을 누른 것은 아이콘이 알아서 여닫는다).
        if (Event.current.type == EventType.MouseDown && !rect.Contains(Event.current.mousePosition) &&
            !(_menuButtons.TryGetValue(_menuKey, out var mb) && mb.Contains(Event.current.mousePosition)))
        {
            _menuKey = null;
            return;
        }
        const int id = 0x5BA2FE;
        GUI.Window(id, rect, _ =>
        {
            for (var k = 0; k < items.Count; k++)
            {
                var r = new Rect(0, 3 + k * rowH, w, rowH);
                var hover = r.Contains(Event.current.mousePosition);
                if (hover && Event.current.type == EventType.Repaint)
                    Fill(r, new Color(0.2f, 0.35f, 0.6f, 0.9f));
                var label = items[k].Label == Lang.T("보고서 복사") && Time.realtimeSinceStartup - _copiedAt < 1.5f ? Lang.T("복사됨 ✓") : items[k].Label;
                if (GUI.Button(r, $"<color={(hover ? "#FFFFFF" : "#C9D1D9")}>{label}</color>", style))
                {
                    items[k].Act();
                    if (items[k].Label != Lang.T("보고서 복사"))
                        _menuKey = null;
                }
            }
        }, GUIContent.none, _menuWindow);
        GUI.BringWindowToFront(id);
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
        var top = RowTop(panel, size);
        var cy = top + rowHeight * 0.5f;
        var gray = new Color(0.75f, 0.75f, 0.78f);
        var style = new GUIStyle(_body!) { wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, fontSize = Mathf.RoundToInt(_body!.fontSize * 0.85f) };
        // 오른쪽 위 복사 · 접기 아이콘 앞까지.
        var right = size.x - TitleIconsWidth(panel) - 6;
        var labelRect = new Rect(cx + r + 6, top, Mathf.Max(40f, right - (cx + r + 6)), rowHeight);
        string label;
        if (_busy == "sim")
        {
            // "계산 중 · 과거 상대와 붙여 보기 ▾": 누르면 상세(보는 항목 · 경과 · 끝난 단계)가 창 맨 위에 펼쳐진다
            // (사용자 "뭐 계산중인지 나오게, 누르면 어떤 항목인지도").
            var more = _busyDetail.Length > 0 ? (_busyOpen ? " ▴" : " ▾") : "";
            var hover = _busyDetail.Length > 0 && labelRect.Contains(Event.current.mousePosition);
            label = Lang.F($"<color=#E3B341>계산 중</color>{(_busyHead.Length > 0 ? $" <color={(hover ? "#FFFFFF" : "#C9D1D9")}>· {_busyHead}{more}</color>" : "")}");
            if (_busyDetail.Length > 0 && GUI.Button(labelRect, GUIContent.none, GUIStyle.none))
                _busyOpen = !_busyOpen;
        }
        else
            label = Lang.T("<color=#AAAAAA>2초 뒤 계산</color>");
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
        if (!Bare(panel))
        {
            DrawCollapseToggle(panel, size);
            DrawBusyIcon(panel, size);
        }
        if (_collapsed.Contains(panel.Key))
        {
            GUI.DragWindow(new Rect(0, 0, 10000, _window!.padding.top));
            return;
        }
        DrawBusyDetail(panel);
        // 배치 창 테두리: 지금이 가장 좋으면 초록, 다시 놓아야 하면 주황.
        if (panel.Key == "placement" && _boardState.Length > 0 && _borderWidth > 0 && Event.current.type == EventType.Repaint)
        {
            var edge = _boardState == "best" ? _borderBest : _borderChange;
            var t = _borderWidth;
            Fill(new Rect(0, 0, size.x, t), edge);
            Fill(new Rect(0, size.y - t, size.x, t), edge);
            Fill(new Rect(0, 0, t, size.y), edge);
            Fill(new Rect(size.x - t, 0, t, size.y), edge);
        }
        if (panel.Key == "placement" && WideCompare)
            DrawWideCompare();
        else if (panel.Key == "placement" && Compare)
        {
            // 지금 배치: 그림 + 30초 내역. 그 아래 추천 배치(그림 + 내역, 값 옆에 지금 대비 차이).
            var w = size.x - 16;
            var nowRow = GUILayoutUtility.GetRect(10, BoardHeight(_boardInner), GUILayout.ExpandWidth(true));
            var nowRect = new Rect(nowRow.x, nowRow.y, _boardInner, nowRow.height);
            DrawBoard(nowRect, _boardNow);
            BoardTag(nowRect, Lang.T("지금"), new Color(0.62f, 0.65f, 0.68f));
            DrawStats(GUILayoutUtility.GetRect(w, StatsHeight(w, _boardStatsNow), GUILayout.ExpandWidth(true)), _boardStatsNow);
            GUILayout.Space(4);
        }
        if (panel.Key == "placement" && _board.Count > 0 && !WideCompare)
        {
            var row = GUILayoutUtility.GetRect(10, BoardRowHeight(), GUILayout.ExpandWidth(true));
            var boardRect = new Rect(row.x, row.y, _boardInner, BoardHeight(_boardInner));
            DrawBoard(boardRect);
            if (Compare)
                BoardTag(boardRect, Lang.T("추천"), new Color(1f, 0.71f, 0.33f));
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
            DrawIcons(GUILayoutUtility.GetRect(w, IconsHeight(row.Cards, w, row.Scale), GUILayout.ExpandWidth(true)), row.Cards, row.Scale);
        }
        if (panel.Lead.Length > 0)
            GUILayout.Label(panel.Lead, _body);
        if (panel.Key == "opponent" && _oppCurves.Count > 0)
        {
            var w = size.x - 16;
            DrawCurves(GUILayoutUtility.GetRect(w, OppCurveHeight(w), GUILayout.ExpandWidth(true)), _oppCurves, true);
        }
        if (panel.Key == "fights")
        {
            var w = size.x - 16;
            foreach (var (caption, curves) in _fightCurves)
            {
                GUILayout.Label(caption, _body);
                DrawCurves(GUILayoutUtility.GetRect(w, FightCurveHeight(w), GUILayout.ExpandWidth(true)), curves, true, hoverLegend: true);
                GUILayout.Space(6);
            }
        }
        var open = _expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0);
        if (panel.Key == "sell" && (_sellPlan.Count == 2 || Selling))
        {
            var label = Selling ? Lang.T("진행 중…") : SellButtonText;
            var bw = _window!.CalcSize(new GUIContent(SellButtonText)).x + 8;
            // 제목 오른쪽(사용자 "실행버튼이 타이틀 오른쪽에 나오게"). 왼쪽에 두고 빈칸으로 밀었더니 제목을 덮었다.
            var bx = Mathf.Min(_window.CalcSize(new GUIContent(panel.Title)).x + 10, size.x - TitleIconsWidth(panel) - bw - 4);
            var b = new Rect(Mathf.Max(6, bx), 3, bw, _window.padding.top - 6);
            var hover = b.Contains(Event.current.mousePosition);
            Fill(b, Selling ? new Color(0.3f, 0.3f, 0.3f, 0.9f) : hover ? new Color(0.25f, 0.6f, 0.3f, 1f) : new Color(0.18f, 0.45f, 0.24f, 1f));
            var bs = new GUIStyle(_body!) { alignment = TextAnchor.MiddleCenter, wordWrap = false, fontStyle = FontStyle.Bold };
            if (GUI.Button(b, $"<color=#FFFFFF>{label}</color>", bs) && !Selling && _sellPlan.Count == 2)
                _sellRequest = _sellPlan.ToList();
        }
        // 제목줄 없는 창: 맨 아래 따로 둔 한 줄에 버튼들(배경 없이).
        if (Bare(panel))
        {
            DrawCollapseToggle(panel, size);
            DrawBusyIcon(panel, size);
        }
        if (!open && panel.Key == "options" && OptionsSummary(panel.Body) is { Length: > 0 } summary)
        {
            if (summary.IndexOf('\u0002') >= 0)
                foreach (var line in summary.Split('\n'))
                    DrawBodyLine(line, size.x - 16);
            else
                GUILayout.Label(summary, _body);
        }
        else if (open && panel.Tips.Count == 0 && panel.Body.IndexOf('\u0002') < 0)
            GUILayout.Label(panel.Body, _body);
        else if (open)
        {
            // 설명이 붙은 줄은 따로 그려 마우스가 그 위에 있는지 본다(설명 창은 모든 창 위에 DrawTip 이 그린다).
            var lines = panel.Body.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                DrawBodyLine(lines[i], size.x - 16);
                if (panel.Tips.TryGetValue(i, out var tip) && Event.current.type == EventType.Repaint &&
                    GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
                {
                    _tipPending = tip;
                    _tipPendingAt = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
                }
            }
        }
        // 제목줄 없는 창은 아무 데나 잡고 끈다(버튼은 위에서 먼저 눌림).
        GUI.DragWindow(Bare(panel) ? new Rect(0, 0, 10000, 10000) : new Rect(0, 0, 10000, _window!.padding.top));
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

    private List<Rect> LayoutIcons(List<BoardSlot> cards, float width, float scale = 1f)
    {
        var slot = IconSlot(width) * scale;
        // 작은 그림은 이름 줄 없이(마우스를 올리면 이름).
        var height = slot * 1.5f + (scale < 1f ? 3 : CaptionHeight() + 4);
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

    private float IconsHeight(List<BoardSlot> cards, float width, float scale = 1f)
    {
        var rects = LayoutIcons(cards, width, scale);
        return rects.Count == 0 ? 0 : rects[rects.Count - 1].yMax;
    }

    /// <summary>카드 그림 + 아래 이름(배치 그림과 같은 모양, 회색 테두리).</summary>
    private void DrawIcons(Rect area, List<BoardSlot> cards, float scale = 1f)
    {
        var slot = IconSlot(area.width) * scale;
        var rects = LayoutIcons(cards, area.width, scale);
        string? hoverName = null;
        var hoverBox = default(Rect);
        for (var i = 0; i < cards.Count; i++)
        {
            var r = rects[i];
            var box = new Rect(area.x + r.x + 1, area.y + r.y, r.width - 2, slot * 1.5f);
            if (cards[i].Skill)
                DrawRoundIcon(box, cards[i].Path, new Color(0.9f, 0.6f, 0.2f));
            else
            {
                Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), new Color(0.9f, 0.6f, 0.2f));
                if (Texture(cards[i].Path) is { } tex)
                    GUI.DrawTexture(box, tex, ScaleMode.ScaleAndCrop);
                else
                    Fill(box, new Color(0.15f, 0.15f, 0.18f, 1f));
            }
            if (scale >= 1f)
                DrawCaption(new Rect(box.x - 1, box.yMax + 2, box.width + 2, CaptionHeight()), cards[i].Name);
            else if (box.Contains(Event.current.mousePosition))
            {
                hoverName = cards[i].Name;
                hoverBox = box;
            }
            // 표시 "+1,617 · 1.6%": 이득은 그림 아래 띠, 확률은 그림 위 띠. 줄바꿈 없이 칸에 맞게 글자를 줄인다(이름과 겹치던 것).
            if (cards[i].Mark.Length > 0)
            {
                var parts = cards[i].Mark.Split(new[] { " · " }, StringSplitOptions.None);
                DrawBand(new Rect(box.x, box.yMax, box.width, 0), parts[0], "#7EE787", bottom: true);
                if (parts.Length > 1)
                    DrawBand(new Rect(box.x, box.y, box.width, 0), parts[1], "#FFD866", bottom: false);
            }
        }
        // 작은 그림: 마우스를 올린 카드 이름을 그림 위에.
        if (hoverName is not null && Event.current.type == EventType.Repaint)
        {
            var content = new GUIContent(hoverName);
            var size = _caption!.CalcSize(content);
            var tag = new Rect(hoverBox.center.x - size.x / 2 - 4, hoverBox.y - size.y - 4, size.x + 8, size.y + 2);
            Fill(tag, new Color(0f, 0f, 0f, 0.85f));
            GUI.Label(tag, hoverName, _caption);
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

    private readonly Dictionary<string, Texture2D?> _roundTextures = new();
    private Texture2D? _ring, _disc;

    /// <summary>스킬 그림을 게임처럼 동그라미로(가운데 정사각형을 잘라 원 밖은 투명) + 테두리 고리.
    /// 사용자 "스킬 이름 대신 아이콘으로 나오고 동그라미로 감싼".</summary>
    private void DrawRoundIcon(Rect box, string path, Color ring)
    {
        var d = Mathf.Min(box.width, box.height);
        var circle = new Rect(box.center.x - d / 2, box.center.y - d / 2, d, d);
        if (Event.current.type != EventType.Repaint)
            return;
        if (RoundTexture(path) is { } tex)
            GUI.DrawTexture(circle, tex, ScaleMode.StretchToFill);
        else
            GUI.DrawTexture(circle, RingTexture(true), ScaleMode.StretchToFill, true, 0, new Color(0.15f, 0.15f, 0.18f, 1f), 0, 0);
        GUI.DrawTexture(circle, RingTexture(false), ScaleMode.StretchToFill, true, 0, ring, 0, 0);
    }

    /// <summary>흰 원(채움) 또는 고리 텍스처 — 색은 그릴 때 입힌다.</summary>
    private Texture2D RingTexture(bool filled)
    {
        const int n = 128;
        if (!filled && _ring != null)
            return _ring;
        if (filled && _disc != null)
            return _disc;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        var px = new Color32[n * n];
        var c = (n - 1) / 2f;
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var dist = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                var outer = Mathf.Clamp01(c + 0.5f - dist);
                var a = filled ? outer : outer * Mathf.Clamp01(dist - (c - n * 0.06f) + 0.5f);
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
        tex.SetPixels32(px);
        tex.Apply();
        if (filled)
            _disc = tex;
        else
            _ring = tex;
        return tex;
    }

    private Texture2D? RoundTexture(string path)
    {
        if (_roundTextures.TryGetValue(path, out var cached))
            return cached;
        Texture2D? round = null;
        try
        {
            if (Texture(path) is { } src)
            {
                var side = Mathf.Min(src.width, src.height);
                var ox = (src.width - side) / 2;
                var oy = (src.height - side) / 2;
                var pixels = src.GetPixels(ox, oy, side, side);
                var c = (side - 1) / 2f;
                for (var y = 0; y < side; y++)
                    for (var x = 0; x < side; x++)
                    {
                        var dist = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                        var i = y * side + x;
                        pixels[i].a *= Mathf.Clamp01(c + 0.5f - dist);
                    }
                round = new Texture2D(side, side, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
                round.SetPixels(pixels);
                round.Apply();
            }
        }
        catch
        {
            round = null; // 읽을 수 없는 그림이면 네모 대신 빈 원.
        }
        _roundTextures[path] = round;
        return round;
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
            "fights" => new Rect(Screen.width * 0.815f, Screen.height * 0.45f, width, 100),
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
    /// <summary>추천 배치에 "↓ 보관함으로" 내릴 카드가 있는지(N 으로 보관함을 열지 정할 때).</summary>
    public bool WantsStorage => _badges.Any(b => b.Rank.Contains(Lang.T("보관함")));

    /// <summary>자리가 없을 때 먼저 팔 내 아이템(InstanceId, 앱이 정한 순서: 보관함 · 값 낮은 것부터).</summary>
    public List<string> SellOrder { get; private set; } = new();

    /// <summary>자동 진행 때만: 자리가 없으면 비울 수 있는 보관함 아이템과 그 보관 가치.</summary>
    public Dictionary<string, double> RoomCosts { get; private set; } = new();

    /// <summary>자리를 내려고 파는 것들의 보관 가치 합이 넘으면 안 되는 값(새로 받을 것의 점수).</summary>
    public double RoomBudget { get; private set; }

    /// <summary>1순위를 놓을 자리가 없을 때 대신 고를 것과 그 점수(지금 골드로 되는 것만).</summary>
    public Dictionary<string, double> Fallbacks { get; private set; } = new();

    /// <summary>골드가 모자란 1순위의 id, 그다음 사기 전에 팔 보관함 물건들(없으면 빈 목록).</summary>
    public List<string> FundOrder { get; private set; } = new();

    /// <summary>번호 rank 의 선택지가 지금 받을 수 있는 아이템이면 (InstanceId, 칸 수). 아니면 null.</summary>
    public (string Id, int Size, bool Fuses)? OfferedItem(int rank)
    {
        var badge = _badges.FirstOrDefault(b => b.Rank == rank.ToString());
        if (badge is null || _mine.Contains(badge.Id) || !_cards.TryGetValue(badge.Id, out var controller) ||
            controller is not ItemController item || item.CardData is not BazaarGameClient.Domain.Models.Cards.ItemCard card)
            return null;
        var set = TheBazaar.Data.CurrentState?.SelectionSet;
        if (set == null || !set.Contains(badge.Id))
            return null;
        // 같은 카드 · 같은 등급을 가졌으면 합쳐져 자리가 필요 없다(게임 BuyItemCommand 도 이때는 자리를 보지 않는다).
        return (badge.Id, (int)card.Size, controller.CanFuse());
    }

    /// <summary>지금 고를 수 있는 스킬인지(팔아서 사기: 스킬은 자리가 필요 없다).</summary>
    public bool OffersSkill(string id) =>
        _cards.TryGetValue(id, out var controller) && controller != null && controller.CardData is BazaarGameClient.Domain.Models.Cards.SkillCard &&
        TheBazaar.Data.CurrentState?.SelectionSet is { } set && set.Contains(id);

    /// <summary>선택지 카드 하나를 id 로 고른다(지금 고를 수 있을 때만).</summary>
    public bool SelectCard(string id)
    {
        if (!_cards.TryGetValue(id, out var controller) || controller == null || !controller.isActiveAndEnabled)
            return false;
        var set = TheBazaar.Data.CurrentState?.SelectionSet;
        if (set == null || !set.Contains(id))
            return false;
        controller.ProxyClick();
        return true;
    }

    private string _pedestalTurn = "";
    private float _pedestalSentAt = -100f;

    /// <summary>받침대에 올린 직후(많아야 12초): 게임 화면은 아직 받침대지만 서버는 이미 다음 화면일 수 있다.</summary>
    public bool PedestalSettling => TheBazaar.AppState.CurrentState is TheBazaar.PedestalState && _pedestalTurn.Length > 0 && Time.unscaledTime - _pedestalSentAt < 12f;

    /// <summary>추천 순위 rank 인 카드의 InstanceId(없으면 null).</summary>
    public string? BadgeId(int rank) => _badges.FirstOrDefault(b => b.Rank == rank.ToString())?.Id;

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
            // 받침대 명령은 게임 화면을 거치지 않고 바로 서버로 간다: 응답 대기 · 연출 중이면 보내지 않고, 같은 받침대에는 한 번만.
            // (두 번째가 레벨업 화면에서 들어가 "Invalid action 'CommitToPedestal' attempted in state 'LevelUp'" 이 났다.)
            var run = TheBazaar.Data.Run;
            // 레벨업 보상으로 같은 시각에 받침대가 이어 나오기도 한다: 조우까지 보고 가린다(12-26 14:16 둘째 받침대를 같은 것으로 보고 멈췄다).
            var turn = $"{run?.Day}|{run?.Hour}|{TheBazaar.Data.CurrentState?.CurrentEncounterId}";
            if (TheBazaar.AppState.IsWaitingForServerResponse || global::BoardManager.Instance is not { AllowInteraction: true } ||
                Time.unscaledTime - _pedestalSentAt < (turn == _pedestalTurn ? 30f : 12f))
                return false;
            _pedestalTurn = turn;
            _pedestalSentAt = Time.unscaledTime;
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
                KeyChip(RendererRect(camera, _exitButton), Lang.F($"{JoinKeys(KeyLabel("recommend", "N"), KeyLabel("exit", "D"))} 나가기 추천"), recommended: true);
            else
                KeyChip(RendererRect(camera, _exitButton), KeyLabel("exit", "D"));
        }
        if (_rerollButton != null && _rerollButton.isActiveAndEnabled)
        {
            if (RerollBest.Length > 0)
                KeyChip(RendererRect(camera, _rerollButton), Lang.F($"{JoinKeys(KeyLabel("recommend", "N"), KeyLabel("reroll", "F"))} 리롤 추천 {RerollBest}"), recommended: true);
            else
                KeyChip(RendererRect(camera, _rerollButton), _rerollNo.Length > 0 ? Lang.T("리롤 불가: ") + _rerollNo : KeyLabel("reroll", "F"));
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
