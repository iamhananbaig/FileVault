using System.Globalization;
using System.Xml.Linq;

namespace FileVault.Tests;

/// <summary>Text must be easy to read in both themes: at least 4.5 to 1, the WCAG AA level.</summary>
public class ThemeTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static TheoryData<string, string> Pairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var back in new[] { "PageBrush", "CardBrush", "SideBrush" })
            foreach (var text in new[] { "TextBrush", "QuietBrush", "DangerBrush" }) data.Add(text, back);
        foreach (var kind in new[] { "Danger", "Warn", "Good" }) data.Add($"{kind}Brush", $"{kind}BackBrush");
        data.Add("ActiveTextBrush", "ActiveBrush");
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Text_is_readable_in_light_and_dark(string text, string back)
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            var colours = XDocument.Load(Look()).Descendants().Single(e => e.Name.LocalName == "ResourceDictionary" && (string?)e.Attribute(X + "Key") == theme)
                .Elements().ToDictionary(e => (string)e.Attribute(X + "Key")!, e => (string)e.Attribute("Color")!);
            var (a, b) = (Luminance(colours[text]), Luminance(colours[back]));
            var contrast = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.True(contrast >= 4.5, $"{theme}: {text} on {back} is {contrast:0.0} to 1");
        }
    }

    private static string Look()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, "src", "FileVault", "Styles", "Look.axaml") is var path && File.Exists(path)) return path;
        throw new FileNotFoundException("Look.axaml");
    }

    private static double Luminance(string colour)
    {
        double Part(int at)
        {
            var value = int.Parse(colour.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
    }
}
