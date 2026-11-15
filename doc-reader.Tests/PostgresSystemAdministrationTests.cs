using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using doc_reader.Application.Contracts;
using doc_reader.Application.DTO.Administration;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Hosting;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;
using Database = doc_reader.Tests.PostgresIdentityMigrationTests.IsolatedDatabase;
using Host = doc_reader.Tests.ApiErrorHttpTests.TestHost;
namespace doc_reader.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class PostgresSystemAdministrationTests
{
    [PostgreSqlFact]
    public async Task OrdinaryUserCannotReadOrChangePersistedLimits()
    {
        await using var f = await Fixture.Start();
        using (var saved = await f.Save(4, 10, 2)) Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        long revision;
        await using (var db = f.Database.CreateContext())
        {
            revision = (await db.Set<SystemSettings>().SingleAsync()).Revision;
            var user = new AppUser { Username = "limits-user", NormalizedUsername = "LIMITS-USER", Role = "user" };
            user.PasswordHash = new UserPasswordHasher().Hash(user, "limits-test-password");
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }
        using (var login = await f.Host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"limits-user","password":"limits-test-password"}"""))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        foreach (var path in new[] { "/api/admin/settings", "/api/admin/status" })
        {
            using var denied = await f.Host.SendAsync(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            var body = await denied.Content.ReadAsStringAsync();
            Assert.DoesNotContain("limits-test-password", body);
            Assert.DoesNotContain("127.0.0.1", body);
        }
        using (var denied = await f.Save(5, 20, 3)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await using var check = f.Database.CreateContext();
        var current = await check.Set<SystemSettings>().SingleAsync();
        Assert.Equal(revision, current.Revision);
        Assert.Equal(4, current.MaxFileSizeBytes);
        Assert.Equal(10, current.ModelTimeoutSeconds);
        Assert.Equal(2, current.MaxConcurrentJobs);
        Assert.Single(await check.AuditEvents.Where(item => item.Action == "system_settings.updated").ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task QueueReadinessChecksThePersistentQueueTable()
    {
        await using var f = await Fixture.Start();
        await using var db = f.Database.CreateContext();
        var state = new doc_reader.Infrastructure.Health.QueueWorkerState();
        var probes = new doc_reader.Infrastructure.Health.HealthProbeOptions(new Uri("http://localhost"), new Uri("http://localhost"), TimeSpan.FromSeconds(2));
        var check = new doc_reader.Infrastructure.Health.QueueHealthCheck(db, state, f.Options, probes);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
            (await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext())).Status);
        state.Started(); state.PollSucceeded();
        var result = await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext());
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, result.Status);
        state.Stopped();
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
            (await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext())).Status);
    }

    [PostgreSqlFact]
    public async Task QueueWorkerHeartbeatTracksActualWorkerLifecycle()
    {
        await using var f = await Fixture.Start();
        var state = new doc_reader.Infrastructure.Health.QueueWorkerState();
        using var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options,
            NullLogger<DocumentProcessingWorker>.Instance, state);
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!state.IsResponsive(TimeSpan.FromSeconds(10))) await Task.Delay(25, timeout.Token);
            await using var db = f.Database.CreateContext();
            var probes = new doc_reader.Infrastructure.Health.HealthProbeOptions(new Uri("http://localhost"), new Uri("http://localhost"), TimeSpan.FromSeconds(2));
            var check = new doc_reader.Infrastructure.Health.QueueHealthCheck(db, state, f.Options, probes);
            Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy,
                (await check.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext()).WaitAsync(timeout.Token)).Status);
            Guid jobId;
            await using (var scope = f.Host.Services.CreateAsyncScope())
                jobId = (await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>()
                    .EnqueueAsync(f.Admin.Id, f.Docs[0].Id, f.Source.Id, null, "heartbeat-job", timeout.Token)).Id;
            ((IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>()).Release.TrySetResult();
            while (!await db.ProcessingJobs.AsNoTracking().AnyAsync(job => job.Id == jobId && job.Status == ProcessingJobState.Succeeded, timeout.Token))
                await Task.Delay(25, timeout.Token);
            Assert.True(state.IsResponsive(TimeSpan.FromSeconds(10)));
        }
        finally { await worker.StopAsync(default); }
        Assert.False(state.IsResponsive(TimeSpan.FromSeconds(10)));
    }

    [PostgreSqlFact]
    public async Task SettingsPersistApplyToDownloadsAndProtectRollback()
    {
        await using var f = await Fixture.Start();
        using var saved = await f.Save(4, 10, 2); Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await using (var scope = f.Host.Services.CreateAsyncScope()) Assert.Equal(new SystemSettingsResponse(4, 10, 2), await scope.ServiceProvider.GetRequiredService<IRuntimeSettings>().ReadAsync(default));
        using var tooLarge = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Docs[0].Id + "/download");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        var archivedRoute = $"/api/documents/{f.Docs[0].Id}/versions/{f.Docs[0].ContentHash}/download";
        using (var tooLargeArchive = await f.Host.SendAsync(HttpMethod.Get, archivedRoute))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLargeArchive.StatusCode);
        foreach (var invalid in new[] { (Size: (long?)0, Timeout: (int?)10, Jobs: (int?)2), (Size: (long?)4, Timeout: (int?)0, Jobs: (int?)2),
            (Size: (long?)4, Timeout: (int?)int.MaxValue, Jobs: (int?)2), (Size: (long?)4, Timeout: (int?)10, Jobs: (int?)0) })
        {
            using var rejected = await f.Save(invalid.Size, invalid.Timeout, invalid.Jobs);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var settings = await f.Host.SendAsync(HttpMethod.Get, "/api/admin/settings");
            Assert.Equal(new SystemSettingsResponse(4, 10, 2), await settings.Content.ReadFromJsonAsync<SystemSettingsResponse>());
        }
        using var noOp = await f.Save(4, 10, 2); Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);
        await using (var db = f.Database.CreateContext())
        {
            Assert.Single(await db.AuditEvents.Where(item => item.Action == "system_settings.updated").ToArrayAsync());
            var failure = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync("20261102122212_ChatMessageIdempotency"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
            Assert.Equal(4, (await db.Set<SystemSettings>().SingleAsync()).MaxFileSizeBytes);
            await db.Database.MigrateAsync();
        }
        using var clear = await f.Save(null, null, null); Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        using var download = await f.Host.SendAsync(HttpMethod.Get, "/api/documents/" + f.Docs[0].Id + "/download"); Assert.Equal(HttpStatusCode.ServiceUnavailable, download.StatusCode);
        Assert.Contains("feature_not_configured", await download.Content.ReadAsStringAsync());
        using (var archive = await f.Host.SendAsync(HttpMethod.Get, archivedRoute))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, archive.StatusCode);
            Assert.Contains("feature_not_configured", await archive.Content.ReadAsStringAsync());
        }
        await using var second = await Fixture.StartHost(f.Database);
        using var login = await second.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"settings-test-password"}"""); Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var get = await second.SendAsync(HttpMethod.Get, "/api/admin/settings");
        Assert.Equal(new SystemSettingsResponse(null, null, null), await get.Content.ReadFromJsonAsync<SystemSettingsResponse>());
    }

    [PostgreSqlFact]
    public async Task AuditFailureRollsBackSettingsAndRoleIsRechecked()
    {
        await using var f = await Fixture.Start();
        await using (var db = f.Database.CreateContext()) await db.Database.ExecuteSqlRawAsync("ALTER TABLE audit_events ADD CONSTRAINT deny_settings CHECK (\"Action\" <> 'system_settings.updated') NOT VALID");
        using var failed = await f.Save(4, null, null); Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("deny_settings", await failed.Content.ReadAsStringAsync());
        await using (var db = f.Database.CreateContext())
        { Assert.Equal(100_000_000, (await db.Set<SystemSettings>().SingleAsync()).MaxFileSizeBytes); await db.Users.Where(user => user.Id == f.Admin.Id).ExecuteUpdateAsync(update => update.SetProperty(user => user.Role, "user")); }
        await using var scope = f.Host.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<ResourceAccessDeniedException>(() => scope.ServiceProvider.GetRequiredService<ISystemAdministrationStore>().GetAsync(f.Admin.Id, default));
    }

    [PostgreSqlFact]
    public async Task ConcurrentWorkersShareDatabaseParallelismLimit()
    {
        await using var f = await Fixture.Start();
        await using (var scope = f.Host.Services.CreateAsyncScope())
            foreach (var doc in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, doc.Id, f.Source.Id, null, "global-limit-test", default);
        var probe = (IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>();
        using var first = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        using var second = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await first.StartAsync(default);
        await second.StartAsync(default);
        try
        {
            await probe.First.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await using var db = f.Database.CreateContext();
            Assert.Equal(1, await db.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Processing));
            Assert.Equal(1, await db.ProcessingJobs.CountAsync(job => job.Status == ProcessingJobState.Queued));
            Assert.Equal(1, probe.Active);
        }
        finally
        {
            probe.Release.TrySetResult();
            await first.StopAsync(default);
            await second.StopAsync(default);
        }
    }

    [PostgreSqlFact]
    public async Task WorkerConcurrencyChangesLiveWithoutInterruptingRunningJobs()
    {
        await using var f = await Fixture.Start();
        await using (var scope = f.Host.Services.CreateAsyncScope()) foreach (var doc in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, doc.Id, f.Source.Id, null, "settings-jobs", default);
        var probe = (IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>();
        using var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            await probe.First.Task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(1, probe.Active);
            await using (var db = f.Database.CreateContext())
                Assert.Equal(ProcessingJobStage.Indexing, (await db.ProcessingJobs.SingleAsync(job => job.Status == ProcessingJobState.Processing)).Stage);
            using var increase = await f.Save(100_000_000, null, 2); Assert.Equal(HttpStatusCode.OK, increase.StatusCode);
            await probe.Second.Task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(2, probe.Active);
            using var status = await f.Host.SendAsync(HttpMethod.Get, "/api/admin/status");
            var counts = (await status.Content.ReadFromJsonAsync<SystemStatusResponse>())!; Assert.Equal(2, counts.ProcessingJobs); Assert.Equal(0, counts.QueuedJobs);
            using var decrease = await f.Save(100_000_000, null, 1); Assert.Equal(HttpStatusCode.OK, decrease.StatusCode); Assert.Equal(2, probe.Active);
            probe.Release.TrySetResult();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true) { await using var db = f.Database.CreateContext(); if (await db.ProcessingJobs.AllAsync(job => job.Status == ProcessingJobState.Succeeded, timeout.Token)) break; await Task.Delay(25, timeout.Token); }
            await using (var db = f.Database.CreateContext()) Assert.All(await db.ProcessingJobs.ToArrayAsync(), job => Assert.Null(job.Stage));
        }
        finally { probe.Release.TrySetResult(); await worker.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task WorkerRecoversAbandonedClaimAndProcessesRemainingQueue()
    {
        await using var f = await Fixture.Start();
        await using (var scope = f.Host.Services.CreateAsyncScope())
            foreach (var doc in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, doc.Id, f.Source.Id, null, "abandoned-claim-test", default);
        var shortDeadline = f.Options with { InferenceRequests = f.Options.InferenceRequests with { RequestTimeout = TimeSpan.FromMilliseconds(100) } };
        Guid abandonedId;
        await using (var db = f.Database.CreateContext())
            abandonedId = (await new EfProcessingJobStore(db, options: shortDeadline).ClaimNextAsync(default))!.JobId;
        await Task.Delay(250);
        ((IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>()).Release.TrySetResult();
        using var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await using var db = f.Database.CreateContext();
                if (await db.ProcessingJobs.AnyAsync(job => job.Status == ProcessingJobState.Succeeded, timeout.Token) &&
                    await db.ProcessingJobs.AnyAsync(job => job.Id == abandonedId && job.Status == ProcessingJobState.Failed, timeout.Token)) break;
                await Task.Delay(25, timeout.Token);
            }
            await using var check = f.Database.CreateContext();
            var jobs = await check.ProcessingJobs.ToArrayAsync();
            Assert.Equal(2, jobs.Length);
            Assert.Equal(ProcessingFailure.ProcessingFailed, Assert.Single(jobs, job => job.Id == abandonedId).Failure);
            Assert.Single(jobs, job => job.Status == ProcessingJobState.Succeeded);
            Assert.All(jobs, job => Assert.Equal(1, job.Attempt));
        }
        finally { await worker.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task RestartKeepsQueuedJobAndDoesNotDuplicateInterruptedAttempt()
    {
        await using var f = await Fixture.Start();
        await using (var scope = f.Host.Services.CreateAsyncScope())
            foreach (var doc in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, doc.Id, f.Source.Id, null, "restart-queue-test", default);
        var probe = (IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>();
        using (var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance))
        {
            await worker.StartAsync(default);
            await probe.First.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await worker.StopAsync(stop.Token);
        }
        Guid failedId;
        await using (var db = f.Database.CreateContext())
        {
            var rows = await db.ProcessingJobs.ToArrayAsync();
            Assert.Equal(2, rows.Length);
            failedId = Assert.Single(rows, job => job.Status == ProcessingJobState.Failed).Id;
            Assert.Single(rows, job => job.Status == ProcessingJobState.Queued);
            Assert.All(rows, job => Assert.Equal(1, job.Attempt));
        }
        probe.Release.TrySetResult();
        using (var restarted = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance))
        {
            await restarted.StartAsync(default);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while (true)
                {
                    await using var db = f.Database.CreateContext();
                    if (await db.ProcessingJobs.AnyAsync(job => job.Status == ProcessingJobState.Succeeded, timeout.Token)) break;
                    await Task.Delay(25, timeout.Token);
                }
            }
            finally { await restarted.StopAsync(default); }
        }
        await using (var db = f.Database.CreateContext())
        {
            Assert.Equal(2, await db.ProcessingJobs.CountAsync());
            Assert.Equal(ProcessingJobState.Failed, (await db.ProcessingJobs.SingleAsync(job => job.Id == failedId)).Status);
            Assert.Single(await db.ProcessingJobs.Where(job => job.Status == ProcessingJobState.Succeeded).ToArrayAsync());
        }
    }

    [PostgreSqlFact]
    public async Task KilledWorkerProcessRecoversExpiredAttemptAndPreservesQueuedJob()
    {
        if (Environment.GetEnvironmentVariable("GEO_AI_CRASH_WORKER_CHILD") == "1")
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgreSqlFactAttribute.ConnectionVariable));
            var name = connection.Database ?? "";
            const string prefix = "geo_ai_migration_";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _))
                throw new InvalidOperationException("Crash worker requires an isolated test database.");
            var root = Environment.GetEnvironmentVariable("GEO_AI_CRASH_DOCUMENT_ROOT") ?? throw new InvalidOperationException("Missing test document root.");
            var childDatabase = new Database(connection.ConnectionString, name);
            var options = BackendOptions.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), root) with
            {
                Storage = new(root, Path.Combine(root, "keys")),
                InferenceRequests = new(1, 0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5))
            };
            await using var childHost = await Fixture.StartHost(childDatabase, options);
            using var childWorker = new DocumentProcessingWorker(childHost.Services.GetRequiredService<IServiceScopeFactory>(), options, NullLogger<DocumentProcessingWorker>.Instance);
            await childWorker.StartAsync(default);
            await ((IndexProbe)childHost.Services.GetRequiredService<IDocumentIndex>()).First.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await Task.Delay(Timeout.InfiniteTimeSpan);
            return;
        }

        await using var f = await Fixture.Start();
        await using (var scope = f.Host.Services.CreateAsyncScope())
            foreach (var document in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, document.Id, f.Source.Id, null, "crash-worker-test", default);

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(typeof(PostgresSystemAdministrationTests).Assembly.Location);
        start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName~KilledWorkerProcessRecoversExpiredAttemptAndPreservesQueuedJob");
        start.Environment["GEO_AI_CRASH_WORKER_CHILD"] = "1";
        start.Environment[PostgreSqlFactAttribute.ConnectionVariable] = f.Database.ConnectionString;
        start.Environment["GEO_AI_CRASH_DOCUMENT_ROOT"] = f.Options.Storage.DocumentRoot;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Unable to start isolated worker process.");
        Guid interrupted;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (true)
            {
                if (child.HasExited) throw new InvalidOperationException("Worker process exited before the simulated crash.");
                await using var db = f.Database.CreateContext();
                var active = await db.ProcessingJobs.AsNoTracking().SingleOrDefaultAsync(job => job.Status == ProcessingJobState.Processing && job.Stage == ProcessingJobStage.Indexing, timeout.Token);
                if (active is not null) { interrupted = active.Id; break; }
                await Task.Delay(50, timeout.Token);
            }
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
        finally
        {
            if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); }
        }

        ((IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>()).Release.TrySetResult();
        using var restarted = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await restarted.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (true)
            {
                await using var db = f.Database.CreateContext();
                var jobs = await db.ProcessingJobs.AsNoTracking().ToArrayAsync(timeout.Token);
                if (jobs.Any(job => job.Id == interrupted && job.Status == ProcessingJobState.Failed) && jobs.Any(job => job.Status == ProcessingJobState.Succeeded))
                {
                    Assert.Equal(2, jobs.Length);
                    Assert.Equal(ProcessingFailure.ProcessingFailed, jobs.Single(job => job.Id == interrupted).Failure);
                    Assert.All(jobs, job => Assert.Equal(1, job.Attempt));
                    break;
                }
                await Task.Delay(50, timeout.Token);
            }
            using var retry = await f.Host.SendAsync(HttpMethod.Post, "/api/admin/jobs/retry", System.Text.Json.JsonSerializer.Serialize(new { jobId = interrupted }));
            Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
            var retryJob = (await retry.Content.ReadFromJsonAsync<doc_reader.Application.DTO.Jobs.ProcessingJobResponse>(timeout.Token))!;
            while (true)
            {
                await using var db = f.Database.CreateContext();
                var resumed = await db.ProcessingJobs.AsNoTracking().SingleAsync(job => job.Id == retryJob.Id, timeout.Token);
                if (resumed.Status == ProcessingJobState.Succeeded)
                {
                    Assert.Equal(2, resumed.Attempt);
                    Assert.Equal(3, await db.ProcessingJobs.CountAsync(timeout.Token));
                    break;
                }
                Assert.NotEqual(ProcessingJobState.Failed, resumed.Status);
                await Task.Delay(50, timeout.Token);
            }
        }
        finally { await restarted.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task QueuedJobsSurviveWorkerRestartAndOneFailureDoesNotStopAnother()
    {
        await using var f = await Fixture.Start();
        using (var stoppedWorker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance))
        {
            await stoppedWorker.StartAsync(default);
            await stoppedWorker.StopAsync(default);
        }
        await using (var scope = f.Host.Services.CreateAsyncScope())
            foreach (var doc in f.Docs)
                await scope.ServiceProvider.GetRequiredService<IProcessingJobStore>().EnqueueAsync(f.Admin.Id, doc.Id, f.Source.Id, null, "restart-test", default);

        await File.WriteAllTextAsync(Path.Combine(f.Options.Storage.DocumentRoot, f.Docs[0].RelativePath), "CHANGED_CONTENT");
        ((IndexProbe)f.Host.Services.GetRequiredService<IDocumentIndex>()).Release.TrySetResult();
        using var worker = new DocumentProcessingWorker(f.Host.Services.GetRequiredService<IServiceScopeFactory>(), f.Options, NullLogger<DocumentProcessingWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await using var db = f.Database.CreateContext();
                if (await db.ProcessingJobs.AllAsync(job => job.Status == ProcessingJobState.Failed || job.Status == ProcessingJobState.Succeeded, timeout.Token)) break;
                await Task.Delay(25, timeout.Token);
            }
            await using var check = f.Database.CreateContext();
            var jobs = await check.ProcessingJobs.OrderBy(job => job.DocumentId).ToArrayAsync();
            Assert.Equal(2, jobs.Length);
            Assert.Equal(ProcessingFailure.DocumentChanged, Assert.Single(jobs, job => job.DocumentId == f.Docs[0].Id).Failure);
            Assert.Equal(ProcessingJobState.Succeeded, Assert.Single(jobs, job => job.DocumentId == f.Docs[1].Id).Status);
            Assert.All(jobs, job => Assert.Equal(1, job.Attempt));
        }
        finally { await worker.StopAsync(default); }
    }

    private sealed class Fixture(Database database, Host host, AppUser admin, KnowledgeSource source, Document[] docs) : IAsyncDisposable
    {
        internal Database Database => database; internal Host Host => host; internal AppUser Admin => admin;
        internal KnowledgeSource Source => source; internal Document[] Docs => docs;
        internal BackendOptions Options => host.Services.GetRequiredService<BackendOptions>();
        internal static Task<Host> StartHost(Database database, BackendOptions? options = null) => Host.StartAsync(configureServices: services =>
        { services.AddScoped(_ => database.CreateContext()); services.AddScoped<IAccountStore, EfAccountStore>(); services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>(); services.AddScoped<IProcessingJobStore, EfProcessingJobStore>(); services.AddScoped<IDocumentProcessingStore, EfDocumentProcessingStore>(); services.AddScoped<ISystemAdministrationStore, EfSystemAdministrationStore>(); services.AddSingleton<IRuntimeSettings, RuntimeSettings>(); services.AddSingleton<IDocumentIndex, IndexProbe>(); if (options is not null) services.AddSingleton(options); });
        internal static async Task<Fixture> Start()
        {
            var database = await Database.CreateAsync();
            try
            {
                var admin = new AppUser { Username = "admin", NormalizedUsername = "ADMIN", Role = "admin" }; admin.PasswordHash = new UserPasswordHasher().Hash(admin, "settings-test-password");
                var source = new KnowledgeSource { Name = "source", UpdatedByUserId = admin.Id };
                await using (var db = database.CreateContext()) { await db.Database.MigrateAsync(); (await db.Set<SystemSettings>().SingleAsync()).MaxFileSizeBytes = 100_000_000; db.AddRange(admin, source); db.KnowledgeSourceUserAccess.Add(new() { KnowledgeSourceId = source.Id, UserId = admin.Id }); await db.SaveChangesAsync(); }
                var host = await StartHost(database); var docs = new List<Document>();
                for (var i = 0; i < 2; i++)
                {
                    var name = i + ".txt"; var options = host.Services.GetRequiredService<BackendOptions>(); await File.WriteAllTextAsync(Path.Combine(options.Storage.DocumentRoot, name), "DOCUMENT_CONTENT");
                    await using var db = database.CreateContext(); docs.Add(await new DocumentCatalogService(new EfDocumentCatalogStore(db), new DocumentContentReader(options, settings: TestDocumentLimits.Settings)).RegisterAsync(admin.Id, admin.Id, name, [], [], "settings-seed", default, [source.Id]));
                }
                using var login = await host.SendAsync(HttpMethod.Post, "/api/auth/login", """{"username":"admin","password":"settings-test-password"}"""); Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                return new(database, host, admin, source, docs.ToArray());
            }
            catch { await database.DisposeAsync(); throw; }
        }
        internal Task<HttpResponseMessage> Save(long? size, int? timeout, int? jobs) => host.SendAsync(HttpMethod.Put, "/api/admin/settings", System.Text.Json.JsonSerializer.Serialize(new { maxFileSizeBytes = size, modelTimeoutSeconds = timeout, maxConcurrentJobs = jobs }));
        public async ValueTask DisposeAsync() { await host.DisposeAsync(); await database.DisposeAsync(); }
    }
    private sealed class IndexProbe : IDocumentIndex
    {
        internal int Active; internal TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously), Second = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<int> IndexAsync(doc_reader.Application.Models.SourceDocument document, Func<CancellationToken, Task> validate, CancellationToken token)
        { var active = Interlocked.Increment(ref Active); if (active == 1) First.TrySetResult(); if (active == 2) Second.TrySetResult(); try { await Release.Task.WaitAsync(token); await validate(token); return document.Fragments!.Count; } finally { Interlocked.Decrement(ref Active); } }
        public Task RemoveAsync(Guid id, Func<CancellationToken, Task> validate, CancellationToken token) => Task.CompletedTask;
    }
}
