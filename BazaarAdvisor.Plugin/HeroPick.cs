using System;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.UI.Menu;
using UnityEngine;

namespace BazaarAdvisor.Plugin;

/// <summary>첫 화면에서 고른 캐릭터(사용자 "내가 선택한 캐릭터 인식 … 막인지 카르녹인지"). 게임 업데이트로 못 읽으면 빈 값.</summary>
internal static class HeroPick
{
    private static float _checkedAt = -10f;
    private static bool _atMenu;

    /// <summary>런이 없고 첫 화면(메인 메뉴 · 영웅 고르기)인지. FindObjectOfType 은 무거워 런 중에는 부르지 않고 1초에 한 번만.</summary>
    public static bool AtMenu()
    {
        try
        {
            if (Data.HasActiveRun)
                return _atMenu = false;
            if (Time.unscaledTime - _checkedAt < 1f)
                return _atMenu;
            _checkedAt = Time.unscaledTime;
            var menu = UnityEngine.Object.FindObjectOfType<MainMenuController>();
            return _atMenu = menu != null && menu.gameObject.activeInHierarchy;
        }
        catch
        {
            return _atMenu = false;
        }
    }

    /// <summary>고른 캐릭터(EHero 이름, 예: "Mak"). 아직 모르면 null.</summary>
    public static string? Selected()
    {
        try
        {
            var hero = Data.SelectedHero;
            return hero == EHero.Common ? null : hero.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>게임 화면에 나오는 이름(한국어면 "마크"). 못 읽으면 빈 문자열.</summary>
    public static string Name(string? hero)
    {
        try
        {
            return Enum.TryParse<EHero>(hero ?? Selected(), out var id) && id != EHero.Common
                ? Services.Get<HeroManager>().GetHeroName(id) ?? ""
                : "";
        }
        catch
        {
            return "";
        }
    }
}
