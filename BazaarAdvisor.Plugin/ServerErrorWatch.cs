using System;
using System.Reflection;
using HarmonyLib;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 게임 서버가 명령을 거절하면("작업 실패" 창: Invalid action … attempted in state …) 알아차린다.
/// 자동 진행은 이때 바로 멈춘다: 잘못된 명령을 되풀이하면 서버가 이상 접속으로 볼 수 있다(사용자).
/// </summary>
internal static class ServerErrorWatch
{
    /// <summary>지금까지 받은 거절 수.</summary>
    public static int Count { get; private set; }

    /// <summary>게임의 오류 처리는 그대로 두고, 불린 것만 센다. 게임이 바뀌어 함수가 없으면 false.</summary>
    public static bool Install(Action<string> warn)
    {
        try
        {
            var target = typeof(TheBazaar.AppState).GetMethod("OnErrorMessageReceived", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (target is null)
            {
                warn("서버 거절 감지: 게임 함수를 찾지 못함");
                return false;
            }
            new Harmony("bazaaradvisor.servererror").Patch(target,
                postfix: new HarmonyMethod(typeof(ServerErrorWatch).GetMethod(nameof(After), BindingFlags.Static | BindingFlags.NonPublic)));
            return true;
        }
        catch (Exception e)
        {
            warn("서버 거절 감지를 걸지 못함: " + e.Message);
            return false;
        }
    }

    private static void After() => Count++;
}
