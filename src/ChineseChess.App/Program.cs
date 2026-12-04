using Avalonia;
using TKCode.Arc;

namespace ChineseChess.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
        => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseArc(arc => arc.UseArcControls())
        .LogToTrace();
}
