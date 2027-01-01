using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using BazaarAdvisor.Main.Models;
using BazaarAdvisor.Main.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BazaarAdvisor.Forms.ViewModels;

/// <summary>"빌드 가이드" 화면. 추천의 근거가 되는 가이드 내용을 카드 그림·화면 언어 이름으로 보여 준다.</summary>
public partial class GuideViewModel : ObservableObject
{
    private readonly IBuildCatalogService _catalogs;
    private readonly CardPresenter _presenter;
    private string? _hero = "Mak";

    public GuideViewModel(IBuildCatalogService catalogs, CardPresenter presenter, IImageStore images)
    {
        _catalogs = catalogs;
        _presenter = presenter;
        images.ImagesChanged += () => Application.Current?.Dispatcher.InvokeAsync(Rebuild);
        Refresh("Mak");
    }

    public ObservableCollection<BuildGuide> Builds { get; } = new();

    /// <summary>선택한 빌드의 항목들(카드 목록 또는 글).</summary>
    public ObservableCollection<GuideSection> Sections { get; } = new();

    [ObservableProperty]
    private BuildGuide? _selectedBuild;

    [ObservableProperty]
    private string _sourceText = "";

    /// <summary>현재 런의 영웅(없으면 Mak) 가이드로 목록을 바꾼다.</summary>
    public void Refresh(string? hero)
    {
        if (hero == _hero && Builds.Count > 0)
            return;
        _hero = hero;

        var catalog = _catalogs.Get(hero) ?? _catalogs.Get("Mak");
        var selectedId = SelectedBuild?.Id;
        Builds.Clear();
        if (catalog is null)
        {
            SourceText = Lang.T("빌드 가이드 파일이 없습니다.");
            return;
        }

        foreach (var build in catalog.Builds)
        {
            Builds.Add(build);
            RequestImages(build);
        }
        SourceText = catalog.Source ?? "";
        SelectedBuild = Builds.FirstOrDefault(b => b.Id == selectedId) ?? Builds.FirstOrDefault();
    }

    /// <summary>언어를 바꿨거나 새 그림이 생겼을 때 지금 화면을 다시 만든다.</summary>
    public void Rebuild()
    {
        var current = SelectedBuild;
        // ListBox 표시 이름(DisplayName)은 그대로라 목록은 두고 내용만 다시 만든다.
        OnSelectedBuildChanged(current);
    }

    /// <summary>
    /// 가이드에 나오는 모든 카드의 그림을 미리 요청해 둔다.
    /// 게임을 켜 두면 플러그인이 한 장씩 저장하고, 생기는 대로 화면에 나타난다.
    /// </summary>
    private void RequestImages(BuildGuide build)
    {
        foreach (var name in build.Core.Concat(build.Early).Concat(build.Mid).Concat(build.Late)
                     .Concat(build.Support).Concat(build.Filler).Concat(build.SkillsKey).Concat(build.SkillsOk))
            _presenter.Image(null, name);
    }

    partial void OnSelectedBuildChanged(BuildGuide? value)
    {
        Sections.Clear();
        if (value is null)
            return;

        void Cards(string title, IEnumerable<string> names, bool isSkill = false)
        {
            var items = names.Select(n => new GuideItem(n, _presenter, isSkill)).ToList();
            if (items.Count > 0)
                Sections.Add(new GuideSection(title, items, ""));
        }

        void Text(string title, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            if (list.Count > 0)
                Sections.Add(new GuideSection(title, Array.Empty<GuideItem>(), string.Join("\n", list)));
        }

        string N(string english) => _presenter.Name(english);

        Cards(Lang.T("핵심 아이템"), value.Core);
        Cards(Lang.T("핵심 스킬"), value.SkillsKey, isSkill: true);
        Cards(Lang.T("초반"), value.Early);
        Cards(Lang.T("중반"), value.Mid);
        Cards(Lang.T("후반"), value.Late);
        Cards(Lang.T("보조"), value.Support);
        Cards(Lang.T("쓸만한 스킬"), value.SkillsOk, isSkill: true);
        Cards(Lang.T("필러"), value.Filler);
        Text(Lang.T("시너지"), value.Synergies.Where(p => p.Count == 2).Select(p => $"{N(p[0])} + {N(p[1])}"));
        Text(Lang.T("붙여 둘 것"), value.Adjacent.Where(p => p.Count == 2).Select(p => $"{N(p[0])} ↔ {N(p[1])}"));
        Text(Lang.T("추천 인챈트"), value.Enchants.Select(e =>
            $"{(e.Key == "*" ? Lang.T("아무 아이템") : N(e.Key))}: {string.Join("/", e.Value.Select(_presenter.Term))}"));
        Text(Lang.T("업그레이드 우선"), value.UpgradePriority.Select(N));
        Text(Lang.T("결정 시점"), new[] { Lang.F($"{value.CommitByDay}일차까지") });
        var names = value.Core.Concat(value.Early).Concat(value.Mid).Concat(value.Late).Concat(value.Support)
            .Concat(value.Filler).Concat(value.SkillsKey).Concat(value.SkillsOk).ToList();
        Text(Lang.T("팁"), value.ShownTips.Select(t => "• " + _presenter.Localize(t, names)));
    }

    [RelayCommand]
    private void OpenUrl(string? url)
    {
        var target = string.IsNullOrEmpty(url) ? SelectedBuild?.Url : url;
        if (!string.IsNullOrEmpty(target))
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }
}
