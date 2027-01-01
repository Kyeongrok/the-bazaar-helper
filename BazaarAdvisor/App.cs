using System.Windows;
using BazaarAdvisor.Forms;
using BazaarAdvisor.Forms.UI.Views;
using BazaarAdvisor.Forms.ViewModels;
using BazaarAdvisor.Main.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BazaarAdvisor;

public class App : Application
{
    private IHost? _host;

    public static IServiceProvider? ServiceProvider { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                ConfigureServices(services);
            })
            .Build();

        ServiceProvider = _host.Services;
        AppServices.Current = _host.Services;

        var mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        // 게임 아이콘에 HELPER 를 얹은 아이콘. 작업 표시줄 · 창 · Alt+Tab 에 쓰인다.
        mainWindow.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
            new Uri("pack://application:,,,/BazaarAdvisor;component/app.ico"));
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // 설정은 시작할 때 한 번 읽어 앱 전체가 같은 인스턴스를 본다(설정 창에서 바꾸면 즉시 반영).
        var settings = AppSettings.Load();
        services.AddSingleton(settings);
        // 헬퍼 글의 언어. 고정 표(static)가 만들어지기 전에 정해야 해서 여기서 한 번만 맞춘다(바꾸면 다시 켜야 적용).
        Lang.Use(settings.Language);

        // 화면 언어: 게임이 받아 둔 번역 DB(LocalLow\Tempo Storm\The Bazaar\prod\cache\translations)를 읽는다.
        services.AddSingleton<ITranslator>(_ =>
        {
            var translator = new Translator(SqliteTranslationSource.Open);
            translator.SetLocale(settings.Language);
            return translator;
        });

        // 카드 그림: 게임 카드 DB(cards.json)로 이름 → ArtKey를 찾고, 플러그인이 저장한 PNG를 읽는다.
        services.AddSingleton<ICardDatabase, CardDatabase>();
        services.AddSingleton<BattleSimulator>();
        services.AddSingleton<BattleLog>();
        services.AddSingleton<ChoiceLog>();
        services.AddSingleton<IImageStore>(_ =>
        {
            var store = new ImageStore();
            store.Start();
            return store;
        });
        services.AddSingleton<CardPresenter>();

        // 게임 → 앱: 플러그인이 쓰는 state.json 감시, 빌드 가이드, 가이드 기반 점수 룰.
        services.AddSingleton<IGameStateWatcher, GameStateWatcher>();
        services.AddSingleton<IBuildCatalogService, BuildCatalogService>();
        services.AddSingleton<IPluginInstaller, PluginInstaller>();
        services.AddSingleton<RecommendationEngine>();

        services.AddSingleton<AdvisorViewModel>();
        services.AddSingleton<GuideViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
    }
}
