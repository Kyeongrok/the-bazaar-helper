using System.Globalization;
using System.Windows.Data;

namespace BazaarAdvisor.Forms.UI;

/// <summary>true ↔ false. 팝업이 열려 있는 동안 여는 버튼을 눌리지 않게 할 때 쓴다(바깥 클릭으로 닫히자마자 다시 열리는 것 방지).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
