using System;
using System.Collections.Generic;
using System.IO;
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
    }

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

    /// <summary>배치 창 상태("best" 지금이 가장 좋음 / "change" 바꾸면 좋아짐)와 30초 총 피해 줄.</summary>
    private string _boardState = "";
    private string _boardText = "";
    /// <summary>앱이 따로 보낸 머리줄("30초 총 피해 A → B")과 내역(속성 | 이름 | 값) — 아이콘 · 색으로 그린다.</summary>
    private string _boardHead = "";
    private List<(string Attr, string Label, string Value)> _boardStats = new();
    private readonly Dictionary<string, Texture2D?> _textures = new();

    /// <summary>설명을 펼친 창(제목 아래 "설명" 단추로 연다). 배치 창은 처음엔 그림만.</summary>
    private readonly HashSet<string> _expanded = new() { "options", "opponent" };
    private readonly Dictionary<string, Rect> _layout = new();
    private readonly string _layoutPath;
    private bool _layoutDirty;
    private GUIStyle? _window;
    private GUIStyle? _body;
    private GUIStyle? _caption;

    private readonly string _path;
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
        string boardState = "", boardText = "", boardHead = "";
        var boardStats = new List<(string, string, string)>();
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
            if (parts[0] == "#boardhead")
            {
                boardHead = parts.Length > 1 ? parts[1] : "";
                continue;
            }
            if (parts[0] == "#boardstats")
            {
                for (var i = 1; i < parts.Length; i++)
                {
                    var f = parts[i].Split('|');
                    if (f.Length >= 3)
                        boardStats.Add((f[0], f[1], f[2]));
                }
                continue;
            }
            if (parts[0] == "#boardinfo")
            {
                boardState = parts.Length > 1 ? parts[1] : "";
                boardText = parts.Length > 2 ? parts[2] : "";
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
                if (parts.Length >= 3 && parts[1].Length > 0)
                    panels.Add(new Panel
                    {
                        Key = parts[1],
                        Title = parts[2],
                        Body = string.Join("\n", parts, 3, parts.Length - 3),
                    });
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
        _boardState = boardState;
        _boardText = boardText;
        _boardHead = boardHead;
        _boardStats = boardStats;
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
        if (Event.current.type != EventType.Repaint)
            return;
        if (_bottom.Length > 0)
        {
            EnsureStyles();
            DrawSummary();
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
            var title = $"{badge.Rank} {badge.Verdict} {badge.Score}";
            var titleSize = _title!.CalcSize(new GUIContent(title));
            var extraSize = badge.Summary.Length > 0 ? _summary!.CalcSize(new GUIContent(badge.Summary)) : Vector2.zero;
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
                rect.x = Mathf.Min(rect.x, Screen.width - rect.width);
            }
            // 높이는 내용에 맞춘다(폭은 그대로): 그림 줄 + 설명 단추 + (펼쳤으면) 설명.
            var inner = rect.width - 16;
            var height = _window!.padding.top + 12 + ButtonHeight();
            if (panel.Key == "placement" && _board.Count > 0)
                height += BoardHeight(inner) + 4;
            if (panel.Key == "placement" && UseStats)
                height += _body!.CalcHeight(new GUIContent(_boardHead), inner) + StatsHeight(inner) + 4;
            else if (panel.Key == "placement" && _boardText.Length > 0)
                height += _body!.CalcHeight(new GUIContent(_boardText), inner) + 2;
            if (_expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0))
                height += _body!.CalcHeight(new GUIContent(panel.Body), inner);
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
    }

    private float ButtonHeight() => _body!.fontSize + 10;

    private bool UseStats => _boardHead.Length > 0 && _boardStats.Count > 0;

    private float StatLine => _body!.fontSize * 1.45f;

    /// <summary>내역 칩(아이콘 + 이름 + 값)을 폭에 맞춰 줄바꿈한 자리.</summary>
    private List<(Rect Rect, int Index)> LayoutStats(float width)
    {
        var result = new List<(Rect, int)>();
        var icon = _body!.fontSize * 1.15f;
        float x = 0, y = 0;
        for (var i = 0; i < _boardStats.Count; i++)
        {
            var (_, label, value) = _boardStats[i];
            var w = icon + 3 + _body.CalcSize(new GUIContent($"{label} {value}")).x + 12;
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

    private float StatsHeight(float width)
    {
        var chips = LayoutStats(width);
        return chips.Count == 0 ? 0 : chips[chips.Count - 1].Rect.y + StatLine;
    }

    /// <summary>게임 툴팁처럼: 키워드 아이콘 + 그 색의 이름 · 값(연소 주황, 독 초록, 빙결 파랑 …).</summary>
    private void DrawStats(Rect area)
    {
        var icon = _body!.fontSize * 1.15f;
        foreach (var (rect, i) in LayoutStats(area.width))
        {
            var (attr, label, value) = _boardStats[i];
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

    private void DrawPanel(Panel panel, Vector2 size)
    {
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
        if (panel.Key == "placement" && _board.Count > 0)
            DrawBoard(GUILayoutUtility.GetRect(10, BoardHeight(size.x - 16), GUILayout.ExpandWidth(true)));
        if (panel.Key == "placement" && UseStats)
        {
            var color = _boardState == "best" ? "#7EE787" : "#FFB454";
            GUILayout.Label($"<color={color}>{_boardHead}</color>", _body);
            var w = size.x - 16;
            DrawStats(GUILayoutUtility.GetRect(w, StatsHeight(w), GUILayout.ExpandWidth(true)));
        }
        else if (panel.Key == "placement" && _boardText.Length > 0)
        {
            var color = _boardState == "best" ? "#7EE787" : "#FFB454";
            GUILayout.Label($"<color={color}>{_boardText}</color>", _body);
        }
        var open = _expanded.Contains(panel.Key) || (panel.Key == "placement" && _board.Count == 0);
        if (GUILayout.Button(open ? "설명 접기 ▴" : "설명 보기 ▾", _body, GUILayout.Height(ButtonHeight())))
        {
            if (!_expanded.Remove(panel.Key))
                _expanded.Add(panel.Key);
        }
        if (open)
            GUILayout.Label(panel.Body, _body);
        // 제목줄을 잡고 끌면 옮겨진다.
        GUI.DragWindow(new Rect(0, 0, 10000, _window!.padding.top));
    }

    /// <summary>추천 보드를 칸 크기대로 그린다: 카드 그림 + 아래 이름. 보관함에서 올라오면 초록, 자리 바뀌면 파랑 테두리.</summary>
    private void DrawBoard(Rect area)
    {
        var slot = area.width / 10f;
        var cardHeight = slot * 1.5f;
        var x = area.x;
        foreach (var card in _board)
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
        _caption = new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.RoundToInt(10 * scale),
            alignment = TextAnchor.UpperCenter,
            wordWrap = true,
            clipping = TextClipping.Overflow,
            padding = new RectOffset(0, 0, 0, 0),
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
