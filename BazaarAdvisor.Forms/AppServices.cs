using Microsoft.Extensions.DependencyInjection;

namespace BazaarAdvisor.Forms;

public static class AppServices
{
    public static IServiceProvider? Current { get; set; }

    public static T GetRequired<T>() where T : notnull
        => Current!.GetRequiredService<T>();
}
