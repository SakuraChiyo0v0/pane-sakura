using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Pane.Contracts;
using Pane.Localization;
using Pane.Services;

namespace Pane.Views;

public sealed partial class SuperView
{
    const string MoreId = "smart:more";
    SuperLayout? pendingLayout, smartLayout;
    int smartSplit, smartPage;

    SuperLayout? PrepareSmart(SelectionResult selection)
    {
        var settings = Host.Store.Current;
        if (!settings.SuperPanel.SmartEnabled || selection.Files is { Count: > 0 } || selection.Dialog != null ||
            string.IsNullOrWhiteSpace(selection.Text)) return null;
        return SuperSmartActions.Plan(settings, selection.Text, selection.Program ?? DesignProgram, Available);
    }

    List<SuperAction> SmartPage()
    {
        var settings = Host.Store.Current;
        var layout = smartLayout!;
        var output = new List<SuperAction>();
        foreach (var binding in layout.Fixed.Concat(layout.Page(smartPage)))
        {
            if (SuperSmartActions.Resolve(binding.Id, settings) is not { } a) continue;
            output.Add(new SuperAction(a.IsAi ? a.Ai!.Id : a.Id, a.Name, a.Glyph, a.IsAi)
                { Info = a, Captures = binding.Captures, Caption = SuperSmartActions.Caption(a) });
        }
        if (layout.PageCount > 1) output.Add(new(MoreId, Strings.Smart_More, "chev-r", false));
        return output;
    }

    void NextSmartPage()
    {
        if (smartLayout == null) return;
        smartPage = (smartPage + 1) % smartLayout.PageCount;
        normal = SmartPage();
        SetItems(normal);
        UpdateLayout();
        Select(smartSplit);
        RequestHeight();
    }

    async Task CopySmartResult(SuperAction a, string text)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            var value = SuperRuleEngine.Transform(a.Id[SuperRuleEngine.Prefix.Length..], text);
            if (string.IsNullOrEmpty(value) || value.Contains('\0')) throw new InvalidOperationException(Strings.Smart_Failed);
            await actions.CopyAsync(value, CancellationToken.None);
        }
        catch (Exception error) { Host.ReportFailure(a.Name, error); }
    }
}
