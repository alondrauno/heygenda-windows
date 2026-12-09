using System.Windows;
using System.Windows.Controls;
using HeyGenda.Core.Tasks;

namespace HeyGenda.App.Tasks;

/// <summary>
/// Settings → Appearance → Navigation (AL1-SPEC-0024 §4.2): where each To-do view appears (top of the sidebar, More
/// views or hidden), the order of the pinned views, lists above views, and a reset. The sidebar's right-click menu does
/// the same; hidden views are restored here.
/// </summary>
internal static class NavigationSettingsUi
{
    private static readonly string[] Placements = ["Top of the sidebar", "More views", "Hidden"];

    public static UIElement Build(TodoViewModel model)
    {
        var panel = new StackPanel();
        panel.Children.Add(Dialogs.Subtitle("Navigation"));
        panel.Children.Add(Dialogs.Note("Choose which To-do views sit at the top of the sidebar, which wait under More views, and which are hidden. "
            + "Lists and groups are moved from their right-click menu, with Alt+Shift+Up/Down, or by dragging. Kept on this PC."));
        var rows = new StackPanel();
        panel.Children.Add(rows);
        var listsFirst = Dialogs.Check("Show my lists above the views", model.Preferences.ListsFirst);
        listsFirst.Click += (_, _) => model.SetListsFirst(listsFirst.IsChecked == true);
        panel.Children.Add(listsFirst);
        panel.Children.Add(Dialogs.ButtonRow(Dialogs.Button("Reset navigation", () =>
        {
            model.ResetNavigation();
            listsFirst.IsChecked = false;
            Fill();
        })));
        Fill();
        return panel;

        void Fill()
        {
            rows.Children.Clear();
            var prefs = model.Preferences;
            var ordered = prefs.PinnedViews.Concat(SmartViews.All.Where(view => !prefs.PinnedViews.Contains(view)));
            foreach (var view in ordered)
            {
                var title = SmartViews.Title(view);
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
                var where = new ComboBox { ItemsSource = Placements, SelectedIndex = (int)model.PlacementOf(view), Width = 180, Margin = new Thickness(0, 0, 8, 0) };
                System.Windows.Automation.AutomationProperties.SetName(where, $"Where {title} appears");
                where.SelectionChanged += (_, _) =>
                {
                    model.PlaceView(view, (ViewPlacement)where.SelectedIndex);
                    rows.Dispatcher.BeginInvoke(Fill);
                };
                Grid.SetColumn(where, 1);
                grid.Children.Add(where);
                var pinned = model.PlacementOf(view) == ViewPlacement.Top;
                var up = Dialogs.Button("Up", () => { model.MovePinnedView(view, -1); Fill(); });
                up.IsEnabled = pinned && model.CanMovePinned(view, -1);
                System.Windows.Automation.AutomationProperties.SetName(up, $"Move {title} up");
                var down = Dialogs.Button("Down", () => { model.MovePinnedView(view, 1); Fill(); });
                down.IsEnabled = pinned && model.CanMovePinned(view, 1);
                System.Windows.Automation.AutomationProperties.SetName(down, $"Move {title} down");
                Grid.SetColumn(up, 2);
                Grid.SetColumn(down, 3);
                grid.Children.Add(up);
                grid.Children.Add(down);
                rows.Children.Add(grid);
            }
        }
    }
}
