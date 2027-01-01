using Velopack;

namespace BazaarAdvisor;

public class Starter
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 설치 · 업데이트 · 제거 때 Velopack 이 이 exe 를 특별한 인자로 띄운다. 창을 만들기 전에 맨 먼저 불러야 한다.
        VelopackApp.Build().Run();

        _ = new App().Run();
    }
}
