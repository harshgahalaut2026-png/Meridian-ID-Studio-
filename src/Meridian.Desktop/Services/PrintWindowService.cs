using Meridian.Core.Design;
using Meridian.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Desktop.Services;

/// <summary>Opens the print setup window (one at a time).</summary>
public interface IPrintWindowService
{
    void Show();
    /// <summary>Opens print setup for one finished card (a cardholder) instead of the spreadsheet records.</summary>
    void ShowCard(CardDesign card, string label);
}

/// <summary>The single card the next print window should print; empty for the normal spreadsheet/design printing.</summary>
public sealed class PrintSelection
{
    public (CardDesign Design, string Label)? Card { get; set; }
}

public sealed class PrintWindowService : IPrintWindowService
{
    private readonly IServiceProvider _services;
    private readonly PrintSelection _selection;
    private PrintWindow? _open;
    private bool _openIsSingleCard;

    public PrintWindowService(IServiceProvider services, PrintSelection selection)
    {
        _services = services;
        _selection = selection;
    }

    public void Show()
    {
        if (_open is not null && !_openIsSingleCard) { _open.Activate(); return; }
        _open?.Close();
        Open(singleCard: false);
    }

    public void ShowCard(CardDesign card, string label)
    {
        _open?.Close();   // an open window shows other cards
        _selection.Card = (card, label);
        try { Open(singleCard: true); }
        finally { _selection.Card = null; }
    }

    private void Open(bool singleCard)
    {
        var window = _services.GetRequiredService<PrintWindow>();
        window.Owner = System.Windows.Application.Current.MainWindow;
        window.Closed += (_, _) => { if (ReferenceEquals(_open, window)) _open = null; };
        _open = window;
        _openIsSingleCard = singleCard;
        window.Show();
    }
}
