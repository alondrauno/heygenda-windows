using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using HeyGenda.Core.Config;
using HeyGenda.Core.Features;
using HeyGenda.Core.Security;
using HeyGenda.Persistence;
using Microsoft.Data.Sqlite;

namespace HeyGenda.Tests;

/// <summary>Runs only with HEYGENDA_PROCESS_TESTS=1 (CI sets it): these tests start the real app with its window.</summary>
public sealed class ProcessFactAttribute : FactAttribute
{
    public ProcessFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HEYGENDA_PROCESS_TESTS") != "1")
            Skip = "Starts the app with its window; set HEYGENDA_PROCESS_TESTS=1 to run (CI does).";
    }
}

/// <summary>
/// Todo-first desktop spec §11 on the real app (HeyGenda.exe in a throwaway --home folder, synthetic data only):
/// T10 the open note is saved before Notes is turned off; T12 restart and simulated sleep/wake and lock/unlock keep the
/// choice and start nothing of a module that is off; T20 a module that is off does no work: the app's own counters
/// (--report-activity) stay at zero and a local mail server sees no connection, while the same run with the module on
/// does (positive control); T21 a module that cannot start leaves To-do working and tells the user.
/// </summary>
[Collection("app process")]
public sealed class ModuleLifecycleProcessTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "heygenda-process-tests", Guid.NewGuid().ToString("N"));

    public ModuleLifecycleProcessTests() => Directory.CreateDirectory(_home);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string AppPath => Path.Combine(AppContext.BaseDirectory, "HeyGenda.exe");

    // ------------------------------------------------------------------ T20 / T12: Mail

    [ProcessFact]
    public async Task T20_T12_with_Mail_off_no_mail_work_starts_across_restarts_sleep_wake_and_lock()
    {
        using var server = new CountingServer();
        await AddImapAccountAsync(server.Port);
        // The saved choice of this Windows user (Settings), not a session override: a restart reads it again.
        Assert.True(new FeatureStore(_home).Save(FeatureState.TodoOnly(FeatureOrigin.Settings), DateTimeOffset.UtcNow));

        for (var start = 1; start <= 2; start++)
        {
            // --sync asks for a mail sync as F5 would; the app stays open for an observation window with simulated
            // suspend/resume and session lock/unlock broadcasts, then closes normally.
            var log = await RunAsync(["--sync", "--check-modules", "--report-activity"], observe: TimeSpan.FromSeconds(6));
            Assert.Contains("modules: todo=ready mail=off notes=off workspaces=To-do current=To-do", log);
            Assert.Contains("activity: mail-sync=0 mail-connection=0 mail-organizer-request=0 mail-attachment-text=0 notes-editor-start=0 notes-trash-purge=0 note-picture-download=0 (features todo)", log);
        }

        Assert.Equal(0, server.Connections);
        Assert.Equal(FeatureState.TodoOnly(FeatureOrigin.Settings), new FeatureStore(_home).Load().State);
    }

    [ProcessFact]
    public async Task T20_positive_control_with_Mail_on_the_same_sync_reaches_the_mail_server()
    {
        using var server = new CountingServer();
        await AddImapAccountAsync(server.Port);

        var log = await RunAsync(["--features=mail", "--sync", "--report-activity", "--exit"]);

        Assert.Matches(@"activity: mail-sync=[1-9]\d* mail-connection=[1-9]", log);
        Assert.True(server.Connections > 0, "the mail server saw no connection");
    }

    // ------------------------------------------------------------------ T20: Notes

    [ProcessFact]
    public async Task T20_with_Notes_off_no_editor_and_no_trash_purge_and_with_Notes_on_the_purge_runs()
    {
        var off = await RunAsync(["--features=todo", "--check-modules", "--report-activity", "--exit"]);
        Assert.Contains("notes-editor-start=0 notes-trash-purge=0 note-picture-download=0 (features todo)", off);

        File.Delete(Path.Combine(_home, "logs", "check.log"));
        var on = await RunAsync(["--features=notes", "--check-modules", "--report-activity", "--exit"]);
        Assert.Contains("notes=on workspaces=To-do,Notes", on);
        Assert.Contains("notes-trash-purge=1", on);
    }

    // ------------------------------------------------------------------ T10

    [ProcessFact]
    public async Task T10_an_edited_note_is_saved_before_Notes_is_turned_off()
    {
        var log = await RunAsync(["--features=notes", "--check-notes-off", "--exit"], timeout: TimeSpan.FromMinutes(3));
        Assert.Contains("notes-off: saved (typing typed, switch done, notes off, workspace To-do)", log);
    }

    // ------------------------------------------------------------------ T21

    [ProcessFact]
    public async Task T21_a_damaged_mail_database_leaves_todo_working_and_says_so()
    {
        await File.WriteAllTextAsync(Path.Combine(_home, "personal.db"), new string('x', 4096));

        var log = await RunAsync(["--features=mail,notes", "--check-modules", "--report-activity", "--exit"]);

        Assert.Contains("modules: todo=ready mail=failed notes=on workspaces=To-do,Notes current=To-do", log);
        Assert.Contains("told: Mail could not start:", log);
        Assert.Contains("Open Settings → Features to try again or to turn Mail off.", log);
        Assert.Contains("mail-sync=0 mail-connection=0", log);
    }

    [ProcessFact]
    public async Task T21_notes_that_cannot_be_read_leave_todo_working_and_say_so()
    {
        await using (var store = new SqliteTaskStore(Path.Combine(_home, "todo.db")))
            await store.InitializeAsync(CancellationToken.None);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_home, "todo.db")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // A damaged note record (for example from an interrupted write): its date cannot be read.
            command.CommandText = "INSERT INTO notes (id, title, preview, created_utc, modified_utc, json) VALUES ('damaged', 'Damaged', '', 'not a date', 'not a date', '{}')";
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();

        var log = await RunAsync(["--features=notes", "--check-modules", "--exit"]);

        Assert.Contains("modules: todo=ready mail=off notes=failed", log);
        Assert.Contains("told: Notes could not be opened:", log);
    }

    // ------------------------------------------------------------------ helpers

    private async Task AddImapAccountAsync(int port)
    {
        var config = new AppConfig();
        var account = new AccountConfig
        {
            Id = "synthetic-imap",
            DisplayName = "Synthetic test account",
            Address = "someone@example.invalid",
            Incoming = new IncomingSettings { Protocol = MailProtocol.Imap, Host = "127.0.0.1", Port = port, Security = TransportSecurity.None, Username = "someone@example.invalid" },
            Outgoing = new OutgoingSettings { Host = "127.0.0.1", Port = port, Security = TransportSecurity.None, Username = "someone@example.invalid" },
            PlaintextConfirmed = true,
        };
        config.Accounts.Add(account);
        new ConfigFileStore(_home).Save(config);
        await new DpapiSecretStore(Path.Combine(_home, "secrets")).SaveAsync(account.Id, new SecretBundle { Password = "synthetic" }, CancellationToken.None);
    }

    /// <summary>Runs the app in the test's --home folder and returns logs\check.log.</summary>
    private async Task<string> RunAsync(string[] arguments, TimeSpan? observe = null, TimeSpan? timeout = null)
    {
        var info = new ProcessStartInfo(AppPath) { UseShellExecute = false };
        info.ArgumentList.Add("--home=" + _home);
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        if (observe is { } window)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            var shown = IntPtr.Zero;
            while ((shown = PowerEvents.VisibleWindow(process.Id)) == IntPtr.Zero && !process.HasExited && DateTime.UtcNow < until)
                await Task.Delay(200);
            Assert.NotEqual(IntPtr.Zero, shown);
            await Task.Delay(window / 2);
            PowerEvents.SimulateSleepWakeAndLock(process.Id);
            await Task.Delay(window / 2);
            PowerEvents.Close(shown);
        }

        using var limit = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("the app did not finish: " + string.Join(" ", arguments));
        }

        var log = Path.Combine(_home, "logs", "check.log");
        return File.Exists(log) ? await File.ReadAllTextAsync(log) : $"(no check.log; exit code {process.ExitCode})";
    }

    /// <summary>A local "mail server" that counts connections and closes each at once (the app's sync then fails fast).</summary>
    private sealed class CountingServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private int _connections;

        public CountingServer()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref _connections);

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>
    /// Sends the broadcasts Windows sends on sleep and wake (WM_POWERBROADCAST) and on session lock and unlock
    /// (WM_WTSSESSION_CHANGE) to every top-level window of the app, including the hidden ones that .NET uses for
    /// SystemEvents. The machine itself does not sleep.
    /// </summary>
    private static class PowerEvents
    {
        private const uint WmPowerBroadcast = 0x0218, WmWtsSessionChange = 0x02B1;
        private const int PbtApmSuspend = 0x4, PbtApmResumeSuspend = 0x7, PbtApmResumeAutomatic = 0x12, WtsSessionLock = 0x7, WtsSessionUnlock = 0x8;

        public static void SimulateSleepWakeAndLock(int processId)
        {
            var windows = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var owner);
                if (owner == processId)
                    windows.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            foreach (var (message, value) in new[] { (WmPowerBroadcast, PbtApmSuspend), (WmWtsSessionChange, WtsSessionLock), (WmPowerBroadcast, PbtApmResumeAutomatic), (WmPowerBroadcast, PbtApmResumeSuspend), (WmWtsSessionChange, WtsSessionUnlock) })
            {
                foreach (var hwnd in windows)
                    SendMessageTimeout(hwnd, message, (IntPtr)value, IntPtr.Zero, 0x2 /* SMTO_ABORTIFHUNG */, 2000, out _);
            }
        }

        /// <summary>The app's shown top-level window, or zero.</summary>
        public static IntPtr VisibleWindow(int processId)
        {
            var found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var owner);
                if (owner != processId || !IsWindowVisible(hwnd))
                    return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>Closes the window as its close button does (WM_CLOSE).</summary>
        public static void Close(IntPtr hwnd) => PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    }
}

/// <summary>The app-process tests run one at a time (one window, one --home folder each).</summary>
[CollectionDefinition("app process", DisableParallelization = true)]
public sealed class AppProcessCollection;
