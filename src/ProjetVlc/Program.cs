using Avalonia;

namespace ProjetVlc;

// Point d'entrée : démarre l'application graphique.
internal static class Program
{
    [STAThread] // Obligatoire pour une interface graphique sous Windows.
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Configuration d'Avalonia (aussi utilisée par l'aperçu XAML).
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
