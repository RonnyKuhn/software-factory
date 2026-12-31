using WpfMini.Core;
using Xunit;

public class CounterViewModelTests
{
    [Fact]
    public void Increment_erhoeht_den_Zaehler_und_meldet_die_Aenderung()
    {
        var viewModel = new CounterViewModel();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.Increment();

        Assert.Equal("Zähler: 1", viewModel.Text);
        Assert.Equal(["Text"], changed);
    }
}
