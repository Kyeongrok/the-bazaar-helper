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

    private const float RefreshSeconds = 0.5f;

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
        _warn = warn;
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
        _stash = stash;
        _mine = mine;
        _bottom = summary;
        _bottom2 = summary2;
    }

    /// <summary>OnGUI 에서 부른다.</summary>
    public void Draw()
    {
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

            // 카드 윗변 가운데에 걸쳐 놓는다.
            var box = new Rect(rect.center.x - width / 2, rect.yMin - height * 0.6f, width, height);
            box.x = Mathf.Clamp(box.x, 2, Screen.width - width - 2);
            box.y = Mathf.Clamp(box.y, 2, Screen.height - height - 2);

            Fill(new Rect(box.x - 1, box.y - 1, box.width + 2, box.height + 2), badge.Color);
            Fill(box, new Color(badge.Color.r * 0.55f, badge.Color.g * 0.55f, badge.Color.b * 0.55f, 0.92f));
            var x = box.x + 7;
            GUI.Label(new Rect(x, box.y, titleSize.x + 2, box.height), title, _title);
            if (extraSize.x > 0)
                GUI.Label(new Rect(x + titleSize.x + gap, box.y, extraSize.x + 2, box.height), badge.Summary, _summary);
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
        Fill(box, new Color(0.05f, 0.05f, 0.07f, 0.85f));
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
        var scale = Mathf.Max(1f, Screen.height / 1080f);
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
        if (font != null)
        {
            _title.font = font;
            _summary.font = font;
            _line.font = font;
            _line2.font = font;
        }
    }
}
