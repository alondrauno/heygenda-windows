namespace HeyGenda.Core.Tasks;

/// <summary>Where a smart view appears in the To-do sidebar (AL1-SPEC-0024 §4).</summary>
public enum ViewPlacement { Top, More, Hidden }

/// <summary>
/// The sidebar's smart-view preferences, the same rules as the web app (heygenda-web src/domain/navigation.ts): three
/// views on top by default (My Day, Important, Planned), the rest under a collapsed "More views" after the lists; any
/// view can be pinned, moved, hidden and restored. Pure functions over <see cref="TaskPreferences"/>; kept per device.
/// </summary>
public static class SidebarNavigation
{
    public static readonly IReadOnlyList<SmartView> DefaultPinned = [SmartView.MyDay, SmartView.Important, SmartView.Planned];

    /// <summary>Drops unknown and duplicate entries; a view is either pinned, hidden or in More views.</summary>
    public static void Normalize(TaskPreferences prefs)
    {
        prefs.PinnedViews = (prefs.PinnedViews ?? [.. DefaultPinned]).Where(SmartViews.All.Contains).Distinct().ToList();
        prefs.HiddenViews = (prefs.HiddenViews ?? []).Where(view => SmartViews.All.Contains(view) && !prefs.PinnedViews.Contains(view)).Distinct().ToList();
    }

    public static ViewPlacement PlacementOf(TaskPreferences prefs, SmartView view) =>
        prefs.PinnedViews.Contains(view) ? ViewPlacement.Top : prefs.HiddenViews.Contains(view) ? ViewPlacement.Hidden : ViewPlacement.More;

    /// <summary>Views under "More views", in their usual order.</summary>
    public static IReadOnlyList<SmartView> MoreViews(TaskPreferences prefs) =>
        SmartViews.All.Where(view => PlacementOf(prefs, view) == ViewPlacement.More).ToList();

    public static void Place(TaskPreferences prefs, SmartView view, ViewPlacement placement)
    {
        prefs.PinnedViews.Remove(view);
        prefs.HiddenViews.Remove(view);
        if (placement == ViewPlacement.Top)
            prefs.PinnedViews.Add(view);
        else if (placement == ViewPlacement.Hidden)
            prefs.HiddenViews.Add(view);
    }

    /// <summary>Moves a pinned view one step up (-1) or down (+1); false when it cannot move.</summary>
    public static bool MovePinned(TaskPreferences prefs, SmartView view, int delta)
    {
        var index = prefs.PinnedViews.IndexOf(view);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= prefs.PinnedViews.Count)
            return false;
        prefs.PinnedViews.RemoveAt(index);
        prefs.PinnedViews.Insert(target, view);
        return true;
    }

    public static void Reset(TaskPreferences prefs)
    {
        prefs.PinnedViews = [.. DefaultPinned];
        prefs.HiddenViews = [];
        prefs.MoreViewsOpen = false;
        prefs.ListsFirst = false;
    }

    /// <summary>The index one step up or down among siblings, or null at either end (keyboard and menu moves).</summary>
    public static int? Step(int index, int count, int delta)
    {
        var target = index + delta;
        return index < 0 || target < 0 || target >= count ? null : target;
    }
}
