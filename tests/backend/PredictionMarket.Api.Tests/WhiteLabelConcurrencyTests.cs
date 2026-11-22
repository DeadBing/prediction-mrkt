using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using PredictionMarket.Api;
using PredictionMarket.Application.Abstractions;
using PredictionMarket.Domain.Branding;
using PredictionMarket.Domain.Common;
using PredictionMarket.Domain.Identity;
using PredictionMarket.Infrastructure.Persistence;

namespace PredictionMarket.Api.Tests;

// These scenarios require a real PostgreSQL connection. Like the other PostgreSQL suites, an absent connection
// returns without exercising the test and must not be reported as lock/race coverage.
public sealed class WhiteLabelConcurrencyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly byte[] OriginalImage = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1];
    private static readonly byte[] ReplacementImage = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 2];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publication_and_author_save_serialize_in_either_order(bool publicationFirst)
    {
        await using var database = await Database.CreateAsync();
        if (database is null) return;
        var (owner, id) = await database.SeedAsync();
        var pause = new PauseSave();
        await using var first = database.Context(pause);
        await using var second = database.Context();
        await second.Database.OpenConnectionAsync();

        Task<IResult> Publish(PredictionMarketDbContext db) => WhiteLabelEndpoints.UpdateWhiteLabelAsync(id,
            PublishRequest(), db, TimeProvider.System, default, mayPublish: true);
        Task<IResult> Edit(PredictionMarketDbContext db) => WhiteLabelEndpoints.UpdateDraftAsync(id,
            Draft("Author edit"), Principal(owner), db, TimeProvider.System, default);

        var firstWrite = publicationFirst ? Publish(first) : Edit(first);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondWrite = publicationFirst ? Edit(second) : Publish(second);
        try { await database.WaitUntilBlockedAsync(second); }
        finally { pause.Release.TrySetResult(); }
        var results = await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(publicationFirst ? 204 : 200, Status(results[0]));
        Assert.Equal(publicationFirst ? 404 : 204, Status(results[1]));
        await using var read = database.Context();
        var saved = await read.WhiteLabels.Include(x => x.ColorSchemes).SingleAsync(x => x.Id != WhiteLabel.PlatformId);
        Assert.Equal(WhiteLabelStatus.Active, saved.Status);
        Assert.Equal("Reviewed brand", saved.Name);
        // Refusing the parent write must refuse the palette write in the same operation too.
        Assert.Equal(publicationFirst ? "Original" : "Author edit", Assert.Single(saved.ColorSchemes).Name);
    }

    [Fact]
    public async Task Concurrent_creation_cannot_exceed_the_per_owner_bound_and_does_not_block_a_neighbour()
    {
        await using var database = await Database.CreateAsync();
        if (database is null) return;
        var (owner, _) = await database.SeedAsync(draftCount: 19);
        var (neighbour, _) = await database.SeedAsync();
        var pause = new PauseSave();
        await using var first = database.Context(pause);
        await using var second = database.Context();
        await second.Database.OpenConnectionAsync();
        var firstWrite = WhiteLabelEndpoints.CreateDraftAsync(Draft("Twentieth"), Principal(owner), first, TimeProvider.System, default);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondWrite = WhiteLabelEndpoints.CreateDraftAsync(Draft("Twenty first"), Principal(owner), second, TimeProvider.System, default);
        try
        {
            await database.WaitUntilBlockedAsync(second);
            await using var other = database.Context();
            var independent = await WhiteLabelEndpoints.CreateDraftAsync(Draft("Neighbour"), Principal(neighbour), other, TimeProvider.System, default)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(201, Status(independent));
        }
        finally { pause.Release.TrySetResult(); }
        var results = await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(201, Status(results[0]));
        Assert.Equal(409, Status(results[1]));
        var conflict = System.Text.Json.JsonSerializer.SerializeToElement(((IValueHttpResult)results[1]).Value);
        Assert.Equal("whitelabel_draft_limit_reached", conflict.GetProperty("error").GetString());
        await using var read = database.Context();
        Assert.Equal(20, await read.WhiteLabels.CountAsync(x => x.OwnerUserId == owner && x.Status == WhiteLabelStatus.Draft));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publication_during_upload_preserves_the_published_asset_and_refuses_the_late_upload(bool legacyAsset)
    {
        await using var database = await Database.CreateAsync();
        if (database is null) return;
        var (owner, id) = await database.SeedAsync();
        var originalKey = legacyAsset ? $"white-labels/{id:D}/logo.png"
            : MediaEndpoints.WhiteLabelMediaObjectName(id, "logo", OriginalImage, "png");
        var originalUrl = $"/api/media/{originalKey}";
        await using (var setup = database.Context())
        {
            var draft = await setup.WhiteLabels.SingleAsync(x => x.Id != WhiteLabel.PlatformId);
            draft.SetBranding(originalUrl, null, null, null, Now);
            await setup.SaveChangesAsync();
        }
        var storage = new PauseStorage(originalKey, OriginalImage);
        await using var uploader = database.Context();
        await using var stream = new MemoryStream(ReplacementImage);
        var file = new FormFile(stream, 0, stream.Length, "file", "logo.png");
        var uploading = MediaEndpoints.UploadWhiteLabelDraftMediaAsync(id, "logo", file, Principal(owner), uploader, storage, default);
        await storage.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            // This must complete while storage I/O is paused: uploads must not hold a database lock over I/O.
            await using var publisher = database.Context();
            var result = await WhiteLabelEndpoints.UpdateWhiteLabelAsync(id, PublishRequest() with { LogoUrl = originalUrl },
                publisher, TimeProvider.System, default, mayPublish: true).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(204, Status(result));
        }
        finally { storage.Release.TrySetResult(); }
        Assert.Equal(404, Status(await uploading.WaitAsync(TimeSpan.FromSeconds(10))));
        Assert.Equal(OriginalImage, storage.Objects[originalKey]);
        await using var read = database.Context();
        var published = await read.WhiteLabels.SingleAsync(x => x.Id != WhiteLabel.PlatformId);
        Assert.Equal(WhiteLabelStatus.Active, published.Status);
        Assert.Equal(originalUrl, published.LogoUrl);

        // A URL learned before publication cannot be attached by a late second step of the constructor save.
        await using var lateEditor = database.Context();
        var edit = await WhiteLabelEndpoints.UpdateDraftAsync(id, Draft("Late") with
        {
            LogoUrl = $"/api/media/{MediaEndpoints.WhiteLabelMediaObjectName(id, "logo", ReplacementImage, "png")}",
        }, Principal(owner), lateEditor, TimeProvider.System, default);
        Assert.Equal(404, Status(edit));
    }

    [Fact]
    public async Task Concurrent_first_palette_saves_are_serialized_as_insert_then_replace()
    {
        await using var database = await Database.CreateAsync();
        if (database is null) return;
        var (_, id) = await database.SeedAsync();
        var pause = new PauseSave();
        await using var first = database.Context(pause);
        await using var second = database.Context();
        await second.Database.OpenConnectionAsync();
        var request = Draft("Light").ColorSchemes[0] with { Mode = ColorSchemeMode.Light };
        var firstWrite = WhiteLabelEndpoints.SaveColorSchemeAsync(id, request, first, TimeProvider.System, default);
        await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var secondWrite = WhiteLabelEndpoints.SaveColorSchemeAsync(id, request with { Name = "Replacement" }, second, TimeProvider.System, default);
        try { await database.WaitUntilBlockedAsync(second); }
        finally { pause.Release.TrySetResult(); }
        var results = await Task.WhenAll(firstWrite, secondWrite).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(results, result => Assert.Equal(200, Status(result)));
        await using var read = database.Context();
        Assert.Equal("Replacement", (await read.ColorSchemes.SingleAsync(x => x.Mode == ColorSchemeMode.Light)).Name);
    }

    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;
    private static ClaimsPrincipal Principal(Guid id) => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString())], "test"));
    private static WhiteLabelUpdateRequest PublishRequest() => new("Reviewed brand", "reviewed.example", WhiteLabelStatus.Active, "ru", null, null, null, null);
    private static WhiteLabelDraftRequest Draft(string name) => new(name, null, "ru", null, null, null, null,
        [new(ColorSchemeMode.Dark, name, new("#080b0d", "#0d1114", "#111619", "#151b1f", "#263036", "#f1f4ed", "#8d9a9f",
            "#c9ff65", "#d7ff8b", "#0a1005", "#bbd78e", "#ff7474", "#ffb86b", "#6ee7ff"), null)]);

    private sealed class PauseSave : SaveChangesInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return result;
        }
    }

    private sealed class PauseStorage(string originalKey, byte[] original) : IMediaStorage
    {
        public Dictionary<string, byte[]> Objects { get; } = new() { [originalKey] = original };
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task PutAsync(string objectName, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            Objects[objectName] = content.ToArray();
        }
        public Task<MediaBlob?> GetAsync(string objectName, CancellationToken cancellationToken = default) => Task.FromResult<MediaBlob?>(null);
    }

    private sealed class Database(string adminConnection, string connection, string name) : IAsyncDisposable
    {
        public PredictionMarketDbContext Context(IInterceptor? interceptor = null)
        {
            var options = new DbContextOptionsBuilder<PredictionMarketDbContext>().UseNpgsql(connection);
            if (interceptor is not null) options.AddInterceptors(interceptor);
            return new(options.Options);
        }

        public static async Task<Database?> CreateAsync()
        {
            var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
            if (string.IsNullOrWhiteSpace(configured)) return null;
            var name = $"prediction_whitelabel_race_{Guid.NewGuid():N}";
            var admin = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString;
            var connection = new NpgsqlConnectionStringBuilder(configured) { Database = name, Pooling = false }.ConnectionString;
            await using var db = new NpgsqlConnection(admin);
            await db.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", db);
            await create.ExecuteNonQueryAsync();
            var result = new Database(admin, connection, name);
            try
            {
                await using var context = result.Context();
                await context.Database.MigrateAsync();
                return result;
            }
            catch { await result.DisposeAsync(); throw; }
        }

        public async Task<(Guid Owner, Guid Brand)> SeedAsync(int draftCount = 1)
        {
            await using var db = Context();
            var owner = User.Register($"{Guid.NewGuid():N}@example.test", "Review user", Now);
            owner.SetPasswordHash("white-label-test-credential", Now);
            db.Users.Add(owner);
            var id = Guid.Empty;
            for (var i = 0; i < draftCount; i++)
            {
                var draft = WhiteLabel.CreateDraft($"review-{Guid.NewGuid():N}", "Original", "ru", owner.Id, Now);
                draft.SetColorScheme(ColorSchemeMode.Dark, "Original", Draft("Original").ColorSchemes[0].Palette!.ToPalette(), null, Now);
                db.WhiteLabels.Add(draft);
                id = draft.Id;
            }
            await db.SaveChangesAsync();
            return (owner.Id, id);
        }

        public async Task WaitUntilBlockedAsync(PredictionMarketDbContext context)
        {
            var pid = ((NpgsqlConnection)context.Database.GetDbConnection()).ProcessID;
            await using var monitor = new NpgsqlConnection(adminConnection);
            await monitor.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (true)
            {
                await using var query = new NpgsqlCommand("SELECT cardinality(pg_blocking_pids(@pid)) > 0", monitor);
                query.Parameters.AddWithValue("pid", pid);
                if (await query.ExecuteScalarAsync(timeout.Token) is true) return;
                await Task.Delay(20, timeout.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await using var admin = new NpgsqlConnection(adminConnection);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
