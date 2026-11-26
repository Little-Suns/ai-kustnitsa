using QuestPDF.Drawing;
using QuestPDF.Infrastructure;

namespace Catalog.Quotes;

// QuestPDF setup: Community license and PT Sans (SIL OFL, Quotes/Fonts/OFL.txt) embedded in the assembly,
// so Cyrillic renders the same in the slim docker image (no system fonts there) and on dev machines.
public static class QuoteFonts
{
    public const string Family = "PT Sans";

    private static readonly Lock Gate = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.UseSystemFonts = false;
            var assembly = typeof(QuoteFonts).Assembly;
            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                FontManager.RegisterFontFromStream(stream);
            }

            _initialized = true;
        }
    }
}
