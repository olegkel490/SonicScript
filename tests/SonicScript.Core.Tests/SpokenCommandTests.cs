using SonicScript.Core.Text;

namespace SonicScript.Core.Tests;

public class SpokenCommandTests
{
    private static string Run(string s) => SpokenCommands.ResolveBreaks(SpokenCommands.MarkBreaks(s));

    [Theory]
    [InlineData("Hallo Anna, neue Zeile. Wie geht's?", "Hallo Anna,\nWie geht's?")]
    [InlineData("Erster Punkt neue Zeile zweiter Punkt", "Erster Punkt\nZweiter Punkt")]
    [InlineData("Danke. Neuer Absatz. Viele Grüße", "Danke.\n\nViele Grüße")]
    [InlineData("Hi Tom, new line thanks for the update.", "Hi Tom,\nThanks for the update.")]
    [InlineData("Eine Zeile ohne Befehl.", "Eine Zeile ohne Befehl.")]
    [InlineData("Die neue Zeilenlänge passt.", "Die neue Zeilenlänge passt.")]
    public void LineBreaks(string input, string expected) => Assert.Equal(expected, Run(input));

    [Theory]
    [InlineData("Passt, bis morgen. Enter drücken.", "Passt, bis morgen.", true)]
    [InlineData("Klingt gut, drück Enter", "Klingt gut", true)]
    [InlineData("Sounds good, press enter.", "Sounds good", true)]
    [InlineData("Enter drücken", "", true)]
    [InlineData("Du musst Enter drücken, dann geht es.", "Du musst Enter drücken, dann geht es.", false)]
    public void TrailingEnter(string input, string text, bool enter)
    {
        var (rest, press) = SpokenCommands.StripEnter(input);
        Assert.Equal(enter, press);
        Assert.Equal(text, rest);
    }
}
