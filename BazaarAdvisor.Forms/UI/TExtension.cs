using System.Windows.Markup;

namespace BazaarAdvisor.Forms.UI;

/// <summary>XAML 의 고정된 글: Text="{l:T '설정'}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => Lang.T(Text);
}
