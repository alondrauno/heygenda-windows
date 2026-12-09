using HeyGenda.Core.Features;

namespace HeyGenda.Tests;

// Todo-first desktop spec SET-03 / T10: turning a module off with unsaved work saves it first; when it cannot be saved
// the module stays on and the user chooses (try again, keep it on, or turn it off without saving). Never a silent loss.
public sealed class ModuleSwitchTests
{
    [Fact]
    public async Task T10_off_saves_the_open_work_before_the_choice_is_applied()
    {
        var steps = new List<string>();
        var (result, problem) = await ModuleSwitch.ApplyAsync(false, () => { steps.Add("save"); return Task.CompletedTask; }, () => { steps.Add("apply"); return true; });
        Assert.Equal(ModuleSwitchResult.Done, result);
        Assert.Null(problem);
        Assert.Equal(["save", "apply"], steps);
    }

    [Fact]
    public async Task T10_work_that_cannot_be_saved_keeps_the_module_on_and_says_why()
    {
        var applied = false;
        var (result, problem) = await ModuleSwitch.ApplyAsync(false, () => throw new InvalidOperationException("The disk is full."), () => applied = true);
        Assert.Equal(ModuleSwitchResult.WorkNotSaved, result);
        Assert.Equal("The disk is full.", problem);
        Assert.False(applied);
    }

    [Fact]
    public async Task T10_a_failing_async_save_keeps_the_module_on()
    {
        var applied = false;
        var (result, _) = await ModuleSwitch.ApplyAsync(false, async () => { await Task.Yield(); throw new IOException("locked"); }, () => applied = true);
        Assert.Equal(ModuleSwitchResult.WorkNotSaved, result);
        Assert.False(applied);
    }

    [Fact]
    public async Task T10_a_save_that_does_not_finish_in_time_keeps_the_module_on()
    {
        var never = new TaskCompletionSource();
        var applied = false;
        var (result, problem) = await ModuleSwitch.ApplyAsync(false, () => never.Task, () => applied = true, limit: TimeSpan.FromMilliseconds(50));
        Assert.Equal(ModuleSwitchResult.WorkNotSaved, result);
        Assert.Equal("Saving took too long.", problem);
        Assert.False(applied);
    }

    [Fact]
    public async Task T10_only_the_users_explicit_choice_turns_it_off_without_saving()
    {
        var saved = false;
        var (result, _) = await ModuleSwitch.ApplyAsync(false, () => { saved = true; throw new IOException("locked"); }, () => true, discardUnsavedWork: true);
        Assert.Equal(ModuleSwitchResult.Done, result);
        Assert.False(saved);
    }

    [Fact]
    public async Task Turning_on_never_waits_for_a_save_and_a_choice_that_cannot_be_stored_changes_nothing()
    {
        var saved = false;
        Assert.Equal(ModuleSwitchResult.Done, (await ModuleSwitch.ApplyAsync(true, () => { saved = true; return Task.CompletedTask; }, () => true)).Result);
        Assert.False(saved);
        Assert.Equal(ModuleSwitchResult.ChoiceNotSaved, (await ModuleSwitch.ApplyAsync(false, null, () => false)).Result);
    }

    [Fact]
    public void The_question_names_the_problem_and_says_nothing_is_lost_yet()
    {
        var text = HeyGenda.App.Dialogs.UnsavedNoteMessage("The note no longer exists.");
        Assert.StartsWith("Your open note could not be saved: The note no longer exists. ", text, StringComparison.Ordinal);
        Assert.Contains("nothing is lost yet", text, StringComparison.Ordinal);
        Assert.StartsWith("Your open note could not be saved. ", HeyGenda.App.Dialogs.UnsavedNoteMessage(null), StringComparison.Ordinal);
    }
}
