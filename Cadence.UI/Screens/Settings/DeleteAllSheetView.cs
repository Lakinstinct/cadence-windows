using Cadence.Contracts;
using Cadence.DesignSystem.Colour;
using Cadence.DesignSystem.Geometry;
using Cadence.DesignSystem.Settings;
using Cadence.DesignSystem.Sheets;
using Cadence.DesignSystem.Type;
using Cadence.UI.Components;
using Cadence.UI.DesignSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Cadence.UI.Screens.Settings;

/// <summary>
/// F-064's second half: the question before everything goes. Deleting a log is the one thing this app does that cannot be
/// undone, so it is asked in a sheet that names the folder and what is in it, and the safe answer is the emphasised one:
/// Cancel is the primary button and "Delete everything" is secondary, so Return on an unread sheet keeps the log.
/// </summary>
public sealed class DeleteAllSheetView : UserControl
{
    public DeleteAllSheetView(string folder, StoreFactsDto? store)
    {
        var frame = new StackPanel { Spacing = 0 };

        var title = Block(CadenceType.Section, "Delete all data?");
        title.Margin = new Thickness(0, 0, 0, CadenceSpace.S8);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        frame.Children.Add(title);

        var backups = store?.Backups.Count ?? 0;
        var sentence = Block(
            CadenceType.Body,
            backups > 0
                ? $"Your log, its {backups} backup{(backups == 1 ? "" : "s")} and its settings will be deleted. This cannot be undone."
                : "Your log and its settings will be deleted. This cannot be undone.");
        sentence.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        sentence.Margin = new Thickness(0, 0, 0, CadenceSpace.S12);
        frame.Children.Add(sentence);

        var where = Block(CadenceType.SettingsState, folder);
        where.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink3);
        where.IsTextSelectionEnabled = true;
        frame.Children.Add(where);

        // What happens next, said before it happens: the app closes the log and goes back to first run, which is the state a
        // person recognises. A sheet that only said "deleted" would leave them wondering where the window went.
        var after = Block(CadenceType.Body, "Cadence goes back to first run, as it was the first time you opened it.");
        after.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink2);
        after.Margin = new Thickness(0, CadenceSpace.S12, 0, 0);
        frame.Children.Add(after);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = CadenceSpace.S8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, CadenceSpace.S16, 0, 0),
        };
        var cancel = new CadenceButton { Kind = ButtonKind.Primary, Label = "Cancel", Height = CadenceSize.ControlSecondary };
        cancel.Click += (_, _) => Closed?.Invoke();
        footer.Children.Add(cancel);
        var delete = new CadenceButton { Kind = ButtonKind.Secondary, Label = "Delete everything", Height = CadenceSize.ControlSecondary };
        delete.Click += (_, _) => Confirmed?.Invoke();
        footer.Children.Add(delete);
        frame.Children.Add(footer);

        Content = new Border
        {
            Width = SheetLayout.Width,
            CornerRadius = new CornerRadius(SheetLayout.Radius),
            Background = CadenceTheme.Current.ReduceTransparency
                ? CadenceTheme.Current.ReducedGlass
                : CadenceTheme.Current.Brush(CadenceColor.Card),
            Padding = new Thickness(SheetLayout.Padding),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = frame,
        };
    }

    /// <summary>The sheet is finished without deleting anything.</summary>
    public event Action? Closed;

    /// <summary>The person asked for everything to be deleted.</summary>
    public event Action? Confirmed;

    private static TextBlock Block(TypeToken token, string text)
    {
        var block = CadenceTypeface.Current.Block(token, text);
        block.Foreground = CadenceTheme.Current.Brush(CadenceColor.Ink);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
