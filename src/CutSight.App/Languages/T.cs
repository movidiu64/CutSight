using System.ComponentModel;
using System.Windows.Data;

namespace CutSight.App.Languages;

/// <summary>
/// A text of the XAML in the language chosen: <c>Text="{l:T 'Stock'}"</c>. It is a binding, so it follows the language
/// when that is changed. Texts set in code use <see cref="Language.T"/> and are written again by the viewer.
/// </summary>
public sealed class T : Binding
{
    public T(string text) : base(nameof(Shown.Text))
    {
        Source = Shown.Of(text);
        Mode = BindingMode.OneWay;
    }

    private sealed class Shown : INotifyPropertyChanged
    {
        private static readonly Dictionary<string, Shown> All = new(StringComparer.Ordinal);
        private readonly LocalText _text;

        private Shown(string text)
        {
            _text = text;
            Language.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Text => _text.Local;

        /// <summary>One for each text, however many places show it: they live as long as the viewer.</summary>
        public static Shown Of(string text) => All.TryGetValue(text, out var shown) ? shown : All[text] = new Shown(text);
    }
}
