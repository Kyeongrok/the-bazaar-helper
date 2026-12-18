using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 서버가 계산해 보낸 실제 전투 결과(CombatSim)를 %LocalAppData%\BazaarAdvisor\combats.jsonl 에 한 줄씩 남긴다.
/// 카드별 통계(준 피해 · 사용 횟수 · 가속/감속/빙결한 카드 수 …), 프레임 수, 누가 언제 쓰러졌는지,
/// 카드별 재사용 대기시간이 전투 중 어떻게 바뀌었는지(처음 · 최소). 앱이 시뮬레이터와 비교하는 데 쓴다.
/// 게임은 BoardManager._lastCombatSim 에 마지막 결과를 들고 있다(읽기만 한다).
/// </summary>
internal sealed class CombatExporter
{
    private const float IntervalSeconds = 1f;

    private readonly string _path;
    private readonly Action<string> _warn;
    private float _next;
    private object? _last;
    private FieldInfo? _field;
    private string? _lastError;

    public CombatExporter(string folder, Action<string> warn)
    {
        _path = Path.Combine(folder, "combats.jsonl");
        _warn = warn;
    }

    public void Tick()
    {
        if (Time.unscaledTime < _next)
            return;
        _next = Time.unscaledTime + IntervalSeconds;
        try
        {
            var board = UnityEngine.Object.FindObjectOfType<BoardManager>();
            if (board == null)
                return;
            _field ??= typeof(BoardManager).GetField("_lastCombatSim", BindingFlags.Instance | BindingFlags.NonPublic);
            if (_field?.GetValue(board) is not CombatSim sim || ReferenceEquals(sim, _last))
                return;
            _last = sim;
            File.AppendAllText(_path, Serialize(sim) + "\n", new UTF8Encoding(false));
            _lastError = null;
        }
        catch (Exception ex)
        {
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                _warn($"combat export failed: {ex}");
            }
        }
    }

    private static string Serialize(CombatSim sim)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append("\"time\":").Append(Str(DateTime.Now.ToString("o", CultureInfo.InvariantCulture)));
        sb.Append(",\"winner\":").Append(Str(sim.Winner.ToString()));
        sb.Append(",\"frames\":").Append(sim.Frames.Count);

        // 누가 몇 번째 프레임에 쓰러졌나, 카드별 재사용 대기시간(처음 · 최소 · 마지막).
        var deaths = new List<string>();
        var cooldowns = new Dictionary<string, (int First, int Min, int Last)>();
        for (var i = 0; i < sim.Frames.Count; i++)
        {
            var frame = sim.Frames[i];
            foreach (var e in frame.Events)
                if (e is CombatSimEventCombatantDied died)
                    deaths.Add($"{{\"who\":{Str(died.CombatantId.ToString())},\"frame\":{i}}}");
            foreach (var pair in frame.CardUpdates)
            {
                foreach (var attr in pair.Value.Attributes)
                {
                    if (attr.Key.ToString() != "CooldownMax")
                        continue;
                    var id = pair.Key.Value ?? "";
                    var value = attr.Value.CurrentValue;
                    cooldowns[id] = cooldowns.TryGetValue(id, out var c)
                        ? (c.First, Math.Min(c.Min, value), value)
                        : (attr.Value.PreviousValue, Math.Min(attr.Value.PreviousValue, value), value);
                }
            }
        }
        sb.Append(",\"deaths\":[").Append(string.Join(",", deaths)).Append(']');

        sb.Append(",\"cards\":{");
        var first = true;
        foreach (var card in sim.CardStats)
        {
            if (!first)
                sb.Append(',');
            first = false;
            sb.Append(Str(card.Key)).Append(":{");
            var inner = new List<string>();
            foreach (var stat in card.Value)
                inner.Add($"{Str(stat.Key.ToString())}:{stat.Value}");
            sb.Append(string.Join(",", inner)).Append('}');
        }
        sb.Append('}');

        sb.Append(",\"cooldowns\":{");
        first = true;
        foreach (var c in cooldowns)
        {
            if (!first)
                sb.Append(',');
            first = false;
            sb.Append(Str(c.Key)).Append($":{{\"first\":{c.Value.First},\"min\":{c.Value.Min},\"last\":{c.Value.Last}}}");
        }
        sb.Append("}}");
        return sb.ToString();
    }

    private static string Str(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                default:
                    if (ch < 0x20)
                        sb.Append("\\u").Append(((int)ch).ToString("x4"));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
