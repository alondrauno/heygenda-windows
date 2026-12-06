using System.Net;
using System.Net.Http;
using HeyGenda.Core.Cloud;
using HeyGenda.Core.Tasks;
using HeyGenda.Persistence;

namespace HeyGenda.Tests;

/// <summary>
/// Data made without an account, then an account (analytics spec §9.3, MIG-01…14) on Windows. Windows keeps one local
/// profile: signing in changes nothing on this PC, and only "Turn on Cloud Sync" merges it, into the account's own
/// personal space, after a backup. The scenarios covered elsewhere are listed in docs/FEATURE-MAP.md.
/// </summary>
public sealed class GuestMigrationTests : IAsyncDisposable
{
    private const string Tenant = "01a209c9-4fe9-7666-a5f5-145014a54198";
    private const string UserA = "01a209c9-4fe9-7666-a5f5-0000000000aa";
    private const string UserB = "01a209c9-4fe9-7666-a5f5-0000000000bb";
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private readonly ScriptedCloud _cloud = new() { BootstrapItems = "[]" };
    private readonly MemoryTokens _tokens = new() { Access = "token", Refresh = "refresh" };
    private SqliteTaskStore _store = null!;
    private TaskBoard _board = null!;
    private CloudSyncEngine _engine = null!;
    private string _path = null!;

    private async Task Open(string? path = null)
    {
        _path = path ?? Path.Combine(Directory.CreateTempSubdirectory("heygenda-mig-").FullName, "todo.db");
        _store = new SqliteTaskStore(_path);
        await _store.InitializeAsync();
        _board = new TaskBoard(_store, new FixedClock(Start), TimeZoneInfo.Utc);
        await _board.LoadAsync();
        _engine = new CloudSyncEngine(_board, _store, new CloudApi(new Uri("http://127.0.0.1:9/"), _tokens, _cloud), new FixedClock(Start), () => Task.CompletedTask);
    }

    private async Task Restart()
    {
        await _store.DisposeAsync();
        await Open(_path);
    }

    public async ValueTask DisposeAsync()
    {
        if (_store is not null)
            await _store.DisposeAsync();
    }

    private IEnumerable<string> Created => _cloud.Pushes.SelectMany(p => p["mutations"]!.AsArray())
        .Where(m => m!["action"]!.GetValue<string>() == "create").Select(m => m!["resource_id"]!.GetValue<string>());

    private async Task<List<string>> GuestData(int tasks)
    {
        var list = await _board.AddListAsync("Weekend");
        var ids = new List<string>();
        for (var i = 0; i < tasks; i++)
            ids.Add((await _board.AddTaskAsync(i % 2 == 0 ? list.Id : _board.DefaultList.Id, $"Guest task {i}")).Id);
        return ids;
    }

    /// <summary>MIG-06, MIG-07, MIG-08: an interrupted first sync keeps everything on this PC and resumes; a repeat creates nothing twice.</summary>
    [Fact]
    public async Task An_interrupted_first_sync_keeps_local_data_and_resumes_without_duplicates()
    {
        await Open();
        var ids = await GuestData(6);
        await _store.SetMetaAsync("user_id", UserA, CancellationToken.None);

        // MIG-06: the server fails while the merge is being sent.
        _cloud.PushResponder = _ => ScriptedCloud.Json("""{"error":{"code":"INTERNAL","message":"down"}}""", HttpStatusCode.InternalServerError);
        Assert.Equal(SyncState.ErrorRetryable, (await _engine.EnableAsync(Tenant)).State);
        Assert.All(ids, id => Assert.NotNull(_board.FindTask(id)));
        var waiting = await _store.PendingCountAsync(CancellationToken.None);
        Assert.True(waiting >= ids.Count, $"{waiting} queued");

        // MIG-08: the plan ends mid-merge: nothing deleted, everything still queued, a clear state.
        _cloud.PushResponder = _ => ScriptedCloud.Json("""{"error":{"code":"ENTITLEMENT_REQUIRED","message":"paid","entitlement_state":"inactive"}}""", HttpStatusCode.Forbidden);
        Assert.Equal(SyncState.PlanRequired, (await _engine.SyncNowAsync()).State);
        Assert.Equal(waiting, await _store.PendingCountAsync(CancellationToken.None));

        // The app is closed mid-way and opened again: the queue survives, then the merge completes once.
        await Restart();
        Assert.All(ids, id => Assert.NotNull(_board.FindTask(id)));
        Assert.Equal(waiting, await _store.PendingCountAsync(CancellationToken.None));
        _cloud.PushResponder = null;
        _cloud.Pushes.Clear(); // count only what the server accepted
        Assert.Equal(SyncState.Synced, (await _engine.SyncNowAsync()).State);
        Assert.Equal(0, await _store.PendingCountAsync(CancellationToken.None));
        Assert.All(ids, id => Assert.Single(Created, c => c == id));

        // MIG-07: turning sync on again and restarting after success sends no new creates.
        var before = Created.Count();
        await _engine.EnableAsync(Tenant);
        await Restart();
        await _engine.SyncNowAsync();
        Assert.Equal(before, Created.Count());
        Assert.Equal(ids.Count, _board.Tasks.Count(t => t.Title.StartsWith("Guest task", StringComparison.Ordinal)));
        // MIG-11: the merge itself sends no usage statistics (they are a separate opt-in).
        Assert.DoesNotContain(_cloud.Paths, p => p.StartsWith("/v1/telemetry", StringComparison.Ordinal));
    }

    /// <summary>MIG-09: this PC's data synced with one account is never synced into, or mixed with, another account's.</summary>
    [Fact]
    public async Task Another_account_cannot_sync_the_data_this_PC_synced_with_the_first()
    {
        await Open();
        var ids = await GuestData(2);
        await _store.SetMetaAsync("user_id", UserA, CancellationToken.None);
        Assert.Equal(SyncState.Synced, (await _engine.EnableAsync(Tenant)).State);

        // Log out of A (the app clears the session and stops sync) and sign in as B.
        await _store.SetMetaAsync("sync_enabled", null, CancellationToken.None);
        await _store.SetMetaAsync("user_id", UserB, CancellationToken.None);
        var requests = _cloud.Paths.Count;

        var refused = await _engine.EnableAsync("01a209c9-4fe9-7666-a5f5-0000000000b0");
        Assert.Equal(SyncState.ErrorPermanent, refused.State);
        Assert.Equal(CloudSyncEngine.OtherAccountMessage, refused.Message);
        Assert.Equal(SyncState.ErrorPermanent, (await _engine.SyncNowAsync()).State);
        Assert.Equal(requests, _cloud.Paths.Count); // nothing asked of B's cloud, nothing of B's downloaded
        Assert.Equal(Tenant, await _store.GetMetaAsync("tenant", CancellationToken.None));
        Assert.All(ids, id => Assert.NotNull(_board.FindTask(id)));

        // A signs in again: sync resumes with A's space.
        await _store.SetMetaAsync("user_id", UserA, CancellationToken.None);
        Assert.Equal(SyncState.Synced, (await _engine.EnableAsync(Tenant)).State);
    }

    /// <summary>MIG-12: a wrong or expired code changes nothing on this PC.</summary>
    [Fact]
    public async Task A_failed_sign_in_keeps_the_local_data_and_state()
    {
        await Open();
        var ids = await GuestData(3);
        var account = new CloudAccount(new CloudApi(new Uri("http://127.0.0.1:9/"), _tokens, new Refusing()), _store);
        _tokens.Access = null;
        _tokens.Refresh = null;

        await Assert.ThrowsAsync<CloudApiException>(() => account.VerifyAsync("guest@example.com", "challenge", "000000", CancellationToken.None));

        Assert.Null(await _store.GetMetaAsync("user_id", CancellationToken.None));
        Assert.Null(_tokens.Refresh);
        Assert.Equal(0, await _store.PendingCountAsync(CancellationToken.None));
        Assert.All(ids, id => Assert.NotNull(_board.FindTask(id)));
        Assert.Equal(SyncState.SignInRequired, (await _engine.SyncNowAsync()).State);
    }

    /// <summary>MIG-10: the merge goes to the account's own personal space, never into a family or organization space it belongs to.</summary>
    [Fact]
    public async Task The_merge_destination_is_the_personal_space_even_when_a_family_space_is_listed_first()
    {
        var account = new CloudAccount(new CloudApi(new Uri("http://127.0.0.1:9/"), _tokens, new Spaces()), null!);
        var space = await account.PersonalSpaceAsync(CancellationToken.None);
        Assert.Equal("personal-1", space.Id);
    }

    /// <summary>MIG-13: a large guest dataset with an offline edit made after the merge started: every task sent once, the edit kept.</summary>
    [Fact]
    public async Task A_large_guest_dataset_merges_once_and_keeps_offline_edits()
    {
        await Open();
        var ids = await GuestData(1500);
        await _store.SetMetaAsync("user_id", UserA, CancellationToken.None);
        Assert.Equal(SyncState.Synced, (await _engine.EnableAsync(Tenant)).State);
        Assert.Equal(ids.Count, Created.Count(c => ids.Contains(c)));
        Assert.True(_cloud.Pushes.Count > 1, "sent in batches");

        _cloud.Offline = true;
        await _board.UpdateTaskAsync(ids[42], t => t.Title = "Edited offline");
        Assert.Equal(SyncState.Offline, (await _engine.SyncNowAsync()).State);
        _cloud.Offline = false;
        Assert.Equal(SyncState.Synced, (await _engine.SyncNowAsync()).State);
        Assert.Equal("Edited offline", _board.FindTask(ids[42])!.Title);
        Assert.Equal(ids.Count, Created.Count(c => ids.Contains(c)));
    }

    /// <summary>MIG-14: mail and other provider connections never travel with the merge: they are not a sync kind.</summary>
    [Fact]
    public void Connected_mail_and_calendar_accounts_are_not_part_of_the_merge()
    {
        Assert.DoesNotContain(CloudKinds.Order, k => k.Contains("mail", StringComparison.Ordinal) || k.Contains("account", StringComparison.Ordinal)
            || k.Contains("event", StringComparison.Ordinal) || k.Contains("contact", StringComparison.Ordinal));
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(ScriptedCloud.Json("""{"error":{"code":"INVALID_CODE","message":"That code is wrong or has expired."}}""", HttpStatusCode.BadRequest));
    }

    private sealed class Spaces : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(ScriptedCloud.Json("""
                {"tenants":[{"id":"family-1","type":"family","name":"Family","role":"member"},
                            {"id":"org-1","type":"organization","name":"Work","role":"owner"},
                            {"id":"personal-1","type":"personal","name":"Personal","role":"owner"}]}
                """));
    }
}
