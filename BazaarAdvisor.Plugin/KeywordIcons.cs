using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 게임 툴팁의 키워드 아이콘 · 색(연소 🔥 주황, 독 해골 초록, 빙결 파랑 …)을 게임 자산에서 읽는다.
/// TooltipTypographyDataModel 의 KeywordIconColorConfiguration(속성 → 색 · 아이콘 이름)과
/// TMP 스프라이트 자산(아이콘 이름 → 그림 조각)을 반사로 찾는다. 못 찾으면 기본 색만 쓴다(아이콘 없음).
/// </summary>
internal static class KeywordIcons
{
    public readonly struct Icon
    {
        public Icon(Texture texture, Rect uv) { Texture = texture; Uv = uv; }
        public Texture Texture { get; }
        public Rect Uv { get; }
    }

    /// <summary>찾은 것 · 실패를 BepInEx 로그에 남긴다.</summary>
    public static Action<string>? Log;

    private static readonly Dictionary<string, Color> s_colors = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> s_iconNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Icon> s_sprites = new(StringComparer.OrdinalIgnoreCase);
    private static float s_nextTry;
    private static bool s_typography, s_spritesLoaded;

    // 게임 자산을 못 읽었을 때의 색(게임 툴팁과 비슷하게).
    private static readonly Dictionary<string, Color> s_fallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DamageAmount"] = new Color(1f, 0.33f, 0.28f),
        ["PoisonApplyAmount"] = new Color(0.25f, 0.85f, 0.45f),
        ["BurnApplyAmount"] = new Color(1f, 0.55f, 0.2f),
        ["ShieldApplyAmount"] = new Color(1f, 0.85f, 0.25f),
        ["HealAmount"] = new Color(0.45f, 0.9f, 0.35f),
        ["RegenApplyAmount"] = new Color(0.6f, 0.9f, 0.3f),
        ["FreezeAmount"] = new Color(0.35f, 0.8f, 1f),
        ["SlowAmount"] = new Color(0.85f, 0.65f, 0.3f),
        ["HasteAmount"] = new Color(0.4f, 0.95f, 0.85f),
    };

    public static Color ColorOf(string attribute)
    {
        Load();
        return s_colors.TryGetValue(attribute, out var c) ? c
            : s_fallback.TryGetValue(attribute, out var f) ? f : Color.white;
    }

    public static Icon? IconOf(string attribute)
    {
        Load();
        if (!s_iconNames.TryGetValue(attribute, out var name) || name.Length == 0)
            name = attribute.Replace("ApplyAmount", "").Replace("Amount", "");
        return s_sprites.TryGetValue(name, out var icon) ? icon : null;
    }

    private static void Load()
    {
        if ((s_typography && s_spritesLoaded) || Time.realtimeSinceStartup < s_nextTry)
            return;
        s_nextTry = Time.realtimeSinceStartup + 5f;
        try
        {
            if (!s_typography)
                LoadTypography();
            if (!s_spritesLoaded)
                LoadSprites();
        }
        catch (Exception e)
        {
            Log?.Invoke($"키워드 아이콘 읽기 실패: {e.Message}");
        }
    }

    private static Type? FindType(string fullName) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t is not null);

    private static object? Member(object target, string name)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = target.GetType();
        while (type is not null)
        {
            if (type.GetProperty(name, flags) is { } p)
                return p.GetValue(target);
            if (type.GetField(name, flags) is { } f)
                return f.GetValue(target);
            type = type.BaseType;
        }
        return null;
    }

    private static void LoadTypography()
    {
        var type = FindType("TheBazaar.UI.Tooltips.TooltipTypographyDataModel");
        if (type is null)
            return;
        foreach (var model in Resources.FindObjectsOfTypeAll(type))
        {
            if (Member(model, "_configurations") is not IEnumerable configs)
                continue;
            foreach (var config in configs)
            {
                if (config is null)
                    continue;
                var color = Member(config, "Color") is Color c ? c : Color.white;
                var icon = Member(config, "IconName") as string ?? "";
                var keys = (Member(config, "AttributeKeys") as IEnumerable)?.Cast<object>().Select(k => k.ToString()).ToList() ?? new List<string>();
                foreach (var key in keys)
                {
                    s_colors[key!] = color;
                    s_iconNames[key!] = icon;
                }
            }
            s_typography = s_colors.Count > 0;
            if (s_typography)
                Log?.Invoke($"키워드 색 {s_colors.Count}개, 아이콘 이름: {string.Join(", ", s_iconNames.Values.Where(v => v.Length > 0).Distinct())}");
        }
    }

    private static void LoadSprites()
    {
        var type = FindType("TMPro.TMP_SpriteAsset");
        if (type is null)
            return;
        foreach (var asset in Resources.FindObjectsOfTypeAll(type))
        {
            if (Member(asset, "spriteSheet") is not Texture sheet || sheet.width == 0)
                continue;
            if (Member(asset, "spriteCharacterTable") is not IEnumerable table)
                continue;
            foreach (var ch in table)
            {
                if (ch is null || Member(ch, "name") is not string name || name.Length == 0 || s_sprites.ContainsKey(name))
                    continue;
                if (Member(ch, "glyph") is not { } glyph || Member(glyph, "glyphRect") is not { } r)
                    continue;
                var x = Convert.ToSingle(Member(r, "x")); var y = Convert.ToSingle(Member(r, "y"));
                var w = Convert.ToSingle(Member(r, "width")); var h = Convert.ToSingle(Member(r, "height"));
                if (w <= 0 || h <= 0)
                    continue;
                s_sprites[name] = new Icon(sheet, new Rect(x / sheet.width, y / sheet.height, w / sheet.width, h / sheet.height));
            }
        }
        s_spritesLoaded = s_sprites.Count > 0;
        if (s_spritesLoaded)
            Log?.Invoke($"TMP 스프라이트 {s_sprites.Count}개");
    }
}
