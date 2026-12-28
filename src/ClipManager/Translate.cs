using System.Windows.Markup;
using ClipManager.Core;

namespace ClipManager;

/// <summary>Text in beiden Sprachen in XAML: <c>Text="{l:Tr 'Speichern', 'Save'}"</c>, siehe <see cref="Translation"/>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string german, string english)
    {
        German = german;
        English = english;
    }

    [ConstructorArgument("german")]
    public string German { get; }

    [ConstructorArgument("english")]
    public string English { get; }

    public override object ProvideValue(IServiceProvider serviceProvider) => Translation.Tr(German, English);
}
