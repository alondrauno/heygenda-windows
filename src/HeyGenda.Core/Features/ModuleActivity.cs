namespace HeyGenda.Core.Features;

/// <summary>Work that belongs to an optional module (Todo-first desktop spec LIFE-01, test T20).</summary>
public enum ModuleWork
{
    /// <summary>A mail account sync started (F5, the sync button, an account's menu, a diagnostics run).</summary>
    MailSync,
    /// <summary>A connection to a mail server was opened (IMAP, POP3 or SMTP).</summary>
    MailConnection,
    /// <summary>A request to a mail account's calendar, contacts or tasks (Microsoft Graph or Google).</summary>
    MailOrganizerRequest,
    /// <summary>Attachment text was read for mail search.</summary>
    MailAttachmentText,
    /// <summary>The notes editor (a web view) was started.</summary>
    NotesEditorStart,
    /// <summary>Old notes in Trash were removed.</summary>
    NotesTrashPurge,
    /// <summary>A picture of a note was downloaded from the cloud.</summary>
    NotePictureDownload,
}

/// <summary>
/// Counts module work in this process, so tests and the --report-activity diagnostics can show that a module that is
/// off does nothing (spec §11: "deterministic worker registration checks", not the absence of UI alone). Counts only:
/// no account, address, content or timing is recorded, and nothing is sent anywhere.
/// </summary>
public static class ModuleActivity
{
    private static readonly long[] Counts = new long[Enum.GetValues<ModuleWork>().Length];

    public static void Count(ModuleWork work) => Interlocked.Increment(ref Counts[(int)work]);

    public static long Get(ModuleWork work) => Interlocked.Read(ref Counts[(int)work]);

    /// <summary>"mail-sync=0 mail-connection=0 …" in a fixed order (diagnostics log).</summary>
    public static string Report() =>
        string.Join(" ", Enum.GetValues<ModuleWork>().Select(work => $"{Name(work)}={Get(work)}"));

    /// <summary>Kebab-case name of a counter ("mail-sync").</summary>
    public static string Name(ModuleWork work) =>
        string.Concat(work.ToString().Select((c, i) => char.IsUpper(c) && i > 0 ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    /// <summary>For tests in one process: back to zero.</summary>
    public static void Reset()
    {
        for (var i = 0; i < Counts.Length; i++)
            Interlocked.Exchange(ref Counts[i], 0);
    }
}
