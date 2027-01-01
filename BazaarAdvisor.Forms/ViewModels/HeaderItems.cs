using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BazaarAdvisor.Forms.ViewModels;

/// <summary>상단 줄(영웅 · 날짜 · 전적 …)에서 보일 항목: 설정에서 끈 것만 숨긴다. XAML 은 Header[키] 로 묶는다.</summary>
public sealed class HeaderItems : ObservableObject
{
    /// <summary>키와 설정 창에 보일 이름(상단 줄 순서).</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> All = new[]
    {
        ("hero", Lang.T("영웅")), ("day", Lang.T("날짜 · 시간")), ("record", Lang.T("전적")), ("gold", Lang.T("골드")), ("level", Lang.T("레벨")),
        ("health", Lang.T("체력")), ("state", Lang.T("현재 단계")), ("build", Lang.T("목표 빌드")), ("owned", Lang.T("내 카드")),
        ("copy", Lang.T("복사")), ("choices", Lang.T("내 선택 비교")), ("tree", Lang.T("선택 트리")),
    };

    private HashSet<string> _hidden = new();

    public bool this[string key] => !_hidden.Contains(key);

    public void SetHidden(IEnumerable<string>? hidden)
    {
        _hidden = new HashSet<string>(hidden ?? System.Array.Empty<string>());
        OnPropertyChanged("Item[]");
    }
}
