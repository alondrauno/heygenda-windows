namespace HeyGenda.Core.Features;

/// <summary>What happened when a module was turned on or off.</summary>
public enum ModuleSwitchResult
{
    /// <summary>The choice is saved and in effect.</summary>
    Done,
    /// <summary>The choice could not be saved; nothing changed.</summary>
    ChoiceNotSaved,
    /// <summary>Open work (the open note) could not be saved, so the module stays on; the user decides what happens next.</summary>
    WorkNotSaved,
}

/// <summary>
/// Turning a module off with unsaved work (Todo-first desktop spec SET-03, T10): the open work is saved first. When it
/// cannot be saved (a storage error, or the editor does not answer in time) the module stays on and the caller asks the
/// user: try again, keep the module on, or turn it off anyway and give up the unsaved edits. Unsaved work is never
/// dropped without that explicit choice.
/// </summary>
public static class ModuleSwitch
{
    /// <summary>How long saving the open work may take before the user is asked.</summary>
    public static readonly TimeSpan SaveLimit = TimeSpan.FromSeconds(10);

    /// <param name="on">Turn the module on (true) or off.</param>
    /// <param name="saveOpenWork">Saves the module's open work; null when there is none. Throws when it cannot.</param>
    /// <param name="apply">Saves and applies the choice; false when it could not be saved.</param>
    /// <param name="discardUnsavedWork">The user chose to turn the module off without saving.</param>
    /// <param name="limit">Overrides <see cref="SaveLimit"/> (tests).</param>
    public static async Task<(ModuleSwitchResult Result, string? Problem)> ApplyAsync(
        bool on, Func<Task>? saveOpenWork, Func<bool> apply, bool discardUnsavedWork = false, TimeSpan? limit = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        if (!on && saveOpenWork is not null && !discardUnsavedWork)
        {
            try
            {
                await saveOpenWork().WaitAsync(limit ?? SaveLimit).ConfigureAwait(true);
            }
            catch (TimeoutException)
            {
                return (ModuleSwitchResult.WorkNotSaved, "Saving took too long.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return (ModuleSwitchResult.WorkNotSaved, ex.Message);
            }
        }

        return apply() ? (ModuleSwitchResult.Done, null) : (ModuleSwitchResult.ChoiceNotSaved, null);
    }
}
