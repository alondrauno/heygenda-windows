using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace HeyGenda.App.Controls;

/// <summary>
/// The Hey Genda wordmark (D-029, AL1-SPEC-0026): live text, never an image. "Hey" in the primary text brush,
/// "Genda" in the accent-text brush (<c>BlueBrush</c>, design token <c>link</c>: #55569E light, #BEBFF2 dark) of the
/// current theme, semibold, non-italic. One label with the accessible name "Hey Genda". Compact chrome shows only this
/// wordmark; the bird stays for the app icon and the welcome and About pages.
/// </summary>
public sealed class Wordmark : TextBlock
{
    public const string AccessibleName = "Hey Genda";

    public Wordmark()
    {
        FontWeight = FontWeights.SemiBold;
        FontStyle = FontStyles.Normal;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        IsHitTestVisible = false;
        var hey = new Run("Hey");
        hey.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        var genda = new Run("Genda");
        genda.SetResourceReference(TextElement.ForegroundProperty, "BlueBrush");
        Inlines.Add(hey);
        Inlines.Add(new Run(" "));
        Inlines.Add(genda);
        AutomationProperties.SetName(this, AccessibleName);
    }
}
