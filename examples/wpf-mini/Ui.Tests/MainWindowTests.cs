using System.IO;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Xunit;

/// <summary>Startet die echte App, bedient sie wie ein Nutzer und speichert Screenshots.</summary>
public class MainWindowTests
{
    [Fact]
    public void Klick_auf_Hochzaehlen_erhoeht_den_Zaehler()
    {
        using var app = Application.Launch(Path.Combine(AppContext.BaseDirectory, "WpfMini.exe"));
        try
        {
            using var automation = new UIA3Automation();
            var window = app.GetMainWindow(automation, TimeSpan.FromSeconds(30));
            Assert.NotNull(window);
            window.SetForeground();

            Assert.True(WaitForText(window, "Zähler: 0"));
            Screenshot(window, "1-start");

            var button = Retry.WhileNull(() => window.FindFirstDescendant(cf => cf.ByAutomationId("IncrementButton")),
                TimeSpan.FromSeconds(10)).Result;
            Assert.NotNull(button);
            button.AsButton().Click(); // echter Mausklick, nicht nur ein Aufruf über die Automation

            Assert.True(WaitForText(window, "Zähler: 1"));
            Screenshot(window, "2-nach-klick");
        }
        finally
        {
            app.Kill();
        }
    }

    private static bool WaitForText(Window window, string expected) =>
        Retry.WhileFalse(() => window.FindFirstDescendant(cf => cf.ByAutomationId("CounterText"))?.Name == expected,
            TimeSpan.FromSeconds(10)).Result;

    private static void Screenshot(Window window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("SCREENSHOT_DIR") ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(dir);
        using var image = Capture.Element(window);
        image.ToFile(Path.Combine(dir, $"{name}.png"));
    }
}
