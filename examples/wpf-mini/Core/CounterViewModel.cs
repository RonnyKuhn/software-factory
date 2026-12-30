using System.ComponentModel;

namespace WpfMini.Core;

/// <summary>ViewModel ohne WPF-Abhängigkeit, deshalb auch unter Linux testbar.</summary>
public sealed class CounterViewModel : INotifyPropertyChanged
{
    private int _count;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text => $"Zähler: {_count}";

    public void Increment()
    {
        _count++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }
}
