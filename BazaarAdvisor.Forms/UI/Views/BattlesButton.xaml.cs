using System.Windows.Controls;

namespace BazaarAdvisor.Forms.UI.Views;

public partial class BattlesButton : UserControl
{
    public BattlesButton()
    {
        InitializeComponent();
    }

    /// <summary>쪽을 넘기면 맨 위부터 보인다.</summary>
    private void OnPageClick(object sender, System.Windows.RoutedEventArgs e) => RunScroller.ScrollToTop();
}
