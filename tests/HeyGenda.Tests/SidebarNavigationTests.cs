using System.Text.Json;
using HeyGenda.Core.Tasks;

namespace HeyGenda.Tests;

/// <summary>AL1-SPEC-0024 §4: the To-do sidebar's view preferences and list/group ordering, the same rules as the web app.</summary>
public class SidebarNavigationTests
{
    [Fact]
    public void Defaults_put_three_views_on_top_and_the_rest_under_More_views()
    {
        var prefs = new TaskPreferences();
        Assert.Equal([SmartView.MyDay, SmartView.Important, SmartView.Planned], prefs.PinnedViews);
        Assert.Equal([SmartView.Upcoming, SmartView.Overdue, SmartView.All, SmartView.Completed, SmartView.Unscheduled], SidebarNavigation.MoreViews(prefs));
        Assert.False(prefs.MoreViewsOpen);
        Assert.False(prefs.ListsFirst);
    }

    [Fact]
    public void Pin_move_hide_restore_and_reset()
    {
        var prefs = new TaskPreferences();
        SidebarNavigation.Place(prefs, SmartView.Overdue, ViewPlacement.Top);
        Assert.Equal(SmartView.Overdue, prefs.PinnedViews[^1]);
        Assert.True(SidebarNavigation.MovePinned(prefs, SmartView.Overdue, -1));
        Assert.Equal([SmartView.MyDay, SmartView.Important, SmartView.Overdue, SmartView.Planned], prefs.PinnedViews);
        Assert.False(SidebarNavigation.MovePinned(prefs, SmartView.MyDay, -1));

        SidebarNavigation.Place(prefs, SmartView.Important, ViewPlacement.Hidden);
        Assert.Equal(ViewPlacement.Hidden, SidebarNavigation.PlacementOf(prefs, SmartView.Important));
        Assert.DoesNotContain(SmartView.Important, SidebarNavigation.MoreViews(prefs));
        SidebarNavigation.Place(prefs, SmartView.Important, ViewPlacement.More);
        Assert.Contains(SmartView.Important, SidebarNavigation.MoreViews(prefs));

        SidebarNavigation.Reset(prefs);
        Assert.Equal(SidebarNavigation.DefaultPinned, prefs.PinnedViews);
        Assert.Empty(prefs.HiddenViews);
    }

    [Fact]
    public void Normalize_repairs_duplicates_and_conflicts_and_old_preferences_get_the_defaults()
    {
        var prefs = new TaskPreferences { PinnedViews = [SmartView.MyDay, SmartView.MyDay, (SmartView)99], HiddenViews = [SmartView.MyDay, SmartView.All] };
        SidebarNavigation.Normalize(prefs);
        Assert.Equal([SmartView.MyDay], prefs.PinnedViews);
        Assert.Equal([SmartView.All], prefs.HiddenViews);

        // Preferences saved before AL1-SPEC-0024 have no navigation fields: they read back with the new defaults.
        var old = JsonSerializer.Deserialize<TaskPreferences>("""{"SelectedView":"smart:All","ShowCounts":false}""")!;
        SidebarNavigation.Normalize(old);
        Assert.Equal(SidebarNavigation.DefaultPinned, old.PinnedViews);
        Assert.False(old.ShowCounts);
    }

    [Fact]
    public void Clone_copies_the_view_lists()
    {
        var prefs = new TaskPreferences();
        var copy = prefs.Clone();
        copy.PinnedViews.Add(SmartView.All);
        Assert.Equal(3, prefs.PinnedViews.Count);
    }

    [Fact]
    public void Step_stays_inside_the_siblings()
    {
        Assert.Equal(1, SidebarNavigation.Step(0, 3, 1));
        Assert.Null(SidebarNavigation.Step(0, 3, -1));
        Assert.Null(SidebarNavigation.Step(2, 3, 1));
        Assert.Null(SidebarNavigation.Step(-1, 3, 1));
    }

    [Fact]
    public async Task Groups_are_reordered_and_the_order_is_stored()
    {
        var store = new MemoryTaskStore();
        var board = new TaskBoard(store, new FixedClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero)), TimeZoneInfo.Utc);
        await board.LoadAsync();
        var home = await board.AddGroupAsync("Home");
        var work = await board.AddGroupAsync("Work");
        var trips = await board.AddGroupAsync("Trips");
        await board.MoveGroupAsync(trips.Id, 0);
        Assert.Equal(["Trips", "Home", "Work"], board.Groups.Select(item => item.Name));
        await board.MoveGroupAsync(trips.Id, 99);
        Assert.Equal(["Home", "Work", "Trips"], board.Groups.Select(item => item.Name));
        var reloaded = new TaskBoard(store, new FixedClock(DateTimeOffset.UtcNow), TimeZoneInfo.Utc);
        await reloaded.LoadAsync();
        Assert.Equal(["Home", "Work", "Trips"], reloaded.Groups.Select(item => item.Name));
        _ = home;
        _ = work;
    }
}
