using Controleo.Domain.Common;
using Controleo.Domain.Entities;
using Controleo.Domain.Interfaces;
using Controleo.Infrastructure.Options;
using Controleo.Infrastructure.Persistence;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Controleo.Tests;

public sealed class CosmosFixture : IAsyncLifetime
{
    private readonly CosmosStorageOptions options = new()
    {
        Endpoint = "https://localhost:8081",
        Key = Environment.GetEnvironmentVariable("CONTROLEO_EMULATOR_KEY") ?? throw new InvalidOperationException("Start the local test emulator and set CONTROLEO_EMULATOR_KEY."),
        DatabaseName = "workflow-tests-" + Guid.NewGuid().ToString("N")
    };
    private CosmosClient client = null!;
    private Database database = null!;
    public ChargeMeter Meter { get; } = new();
    public sealed class ChargeMeter : RequestHandler
    {
        public double Total { get; private set; }
        public override async Task<ResponseMessage> SendAsync(RequestMessage request, CancellationToken cancellationToken)
        {
            var result = await base.SendAsync(request, cancellationToken);
            Total += result.Headers.RequestCharge;
            return result;
        }
    }
    public CosmosContainerProvider Provider { get; private set; } = null!;
    public async Task InitializeAsync()
    {
        client = new CosmosClient(options.Endpoint, options.Key);
        database = (await client.CreateDatabaseIfNotExistsAsync(options.DatabaseName, 400)).Database;
        var goals = new ContainerProperties(options.GoalsContainerName, "/userId");
        // Duplicate notes deliberately fail the contribution write to exercise batch rollback.
        goals.UniqueKeyPolicy.UniqueKeys.Add(new UniqueKey { Paths = { "/note" } });
        foreach (var properties in new[] { goals, new ContainerProperties(options.ExpensesContainerName, "/monthKey"),
            new ContainerProperties(options.RecurringExpensesContainerName, "/userId") })
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await database.CreateContainerIfNotExistsAsync(properties);
                    break;
                }
                catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && attempt < 8)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                }
            }
        }
        var settings = new CosmosClientOptions { SerializerOptions = new CosmosSerializationOptions { PropertyNamingPolicy = CosmosPropertyNamingPolicy.CamelCase } };
        settings.CustomHandlers.Add(Meter);
        Provider = new CosmosContainerProvider(Options.Create(options), settings);
    }

    public async Task DisposeAsync()
    {
        if (database is not null) await database.DeleteAsync();
        client?.Dispose();
    }

}

public sealed class EmulatorFactAttribute : FactAttribute
{
    public EmulatorFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONTROLEO_EMULATOR_KEY")))
            Skip = "Requires a local Cosmos emulator.";
    }
}

[Trait("Category", "Cosmos")]
public sealed class CosmosWorkflowTests(CosmosFixture fixture) : IClassFixture<CosmosFixture>
{
    private CosmosContainerProvider provider => fixture.Provider;

    [EmulatorFact]
    public async Task ExpensePageBenchmarks()
    {
        var repo = new CosmosExpenseRepository(provider, Mock.Of<ICatalogRepository>());
        var report = new List<string> { "Rows | Operation | p50 ms | p95 ms | RU | API page bytes | Web transfer bytes", "---|---|---:|---:|---:|---:|---:" };
        foreach (var count in new[] { 50, 500, 5000 })
        {
            var user = "bench-" + count;
            for (var start = 0; start < count; start += 100)
            {
                var batch = provider.Expenses.CreateTransactionalBatch(new PartitionKey("2023-01"));
                for (int i = start; i < Math.Min(count, start + 100); i++)
                    batch.CreateItem(new ExpenseDocument { Id = user + "-" + i, UserId = user, MonthKey = "2023-01",
                        Date = $"2023-01-{1 + i % 31:00}", Amount = 10, Description = "Synthetic expense " + i,
                        MovementType = "Hogar", PaymentMethod = "Banco", UpdatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i).ToString("O") });
                using var result = await batch.ExecuteAsync();
                Assert.True(result.IsSuccessStatusCode, result.ErrorMessage);
            }
            foreach (var select in new[] { "SELECT COUNT(1) AS records, SUM(c.amount) AS amount", "SELECT c.id,c.date,c.updatedAt,c.amount", "SELECT *" })
            {
                var query = new QueryDefinition(select + " FROM c WHERE c.userId=@uid").WithParameter("@uid", user);
                var initialCharge = fixture.Meter.Total;
                await CosmosHelper.QueryAsync<Newtonsoft.Json.Linq.JObject>(provider.Expenses, query, default, new PartitionKey("2023-01"));
                report.Add($"{count} | {select} | — | — | {fixture.Meter.Total - initialCharge:F2} | — | —");
            }
            foreach (var paged in new[] { false, true })
            {
                var times = new List<double>();
                var initial = fixture.Meter.Total;
                int bytes = 0;
                int webBytes = 0;
                for (var trial = 0; trial < 10; trial++)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    PagedExpenseResult page;
                    IReadOnlyList<ExpenseItem>? original = null;
                    if (paged) page = await repo.GetExpensesPageAsync(user, "2023-01", 1, 5, null, null, null, default);
                    else
                    {
                        var all = await repo.GetExpensesAsync(user, "2023-01", default);
                        original = all;
                        page = new PagedExpenseResult(all.Take(5).ToArray(), 1, 5, all.Count, all.Sum(e => e.Amount), count / 5, false, true);
                    }
                    times.Add(watch.Elapsed.TotalMilliseconds);
                    if (trial == 0 && original is not null) webBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(original).Length;
                    Assert.Equal(count, page.TotalCount);
                    Assert.Equal(count * 10m, page.TotalAmount);
                    Assert.Equal(5, page.Items.Count);
                    bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(page).Length;
                }
                times.Sort();
                report.Add($"{count} | {(paged ? "paged" : "baseline")} | {times[4]:F1} | {times[9]:F1} | {(fixture.Meter.Total - initial) / times.Count:F2} | {bytes} | {(paged ? bytes : webBytes)}");
            }
        }
        var markdown = string.Join(Environment.NewLine, report);
        System.Console.WriteLine(markdown);
        var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary)) await File.AppendAllTextAsync(summary, markdown + Environment.NewLine);
    }

    [EmulatorFact]
    public async Task MonthListIncludesLegacyDatesAndSkipsOtherOwners()
    {
        const string owner = "legacy-months";
        var repo = new CosmosExpenseRepository(provider, Mock.Of<ICatalogRepository>());
        await provider.Expenses.CreateItemAsync(new { id = "a", userId = owner, monthKey = "2024-01", date = "2024-01-02" });
        Assert.Equal(new[] { "2024-01" }, await repo.GetAvailableMonthKeysAsync(owner, default));
        await provider.Expenses.CreateItemAsync(new { id = "b", userId = owner, date = "2024-02-15" }, PartitionKey.None);
        await provider.Expenses.CreateItemAsync(new { id = "c", userId = owner, monthKey = "old", date = "2024-02-28" });
        await provider.Expenses.CreateItemAsync(new { id = "d", userId = "another-owner", monthKey = "2024-03" });
        Assert.Equal(new[] { "2024-01", "2024-02" }, await repo.GetAvailableMonthKeysAsync(owner, default));
    }

    [EmulatorFact]
    public async Task ConcurrentContributionsAndRejectedWritePreserveBalance()
    {
        const string owner = "owner";
        var repo = new CosmosSavingsGoalRepository(provider);
        var date = new DateOnly(2024, 1, 1);
        Assert.True((await repo.CreateGoalAsync(owner, "Viaje", "", 200, date, "Media", default)).IsSuccess);
        var goal = Assert.Single(await repo.GetGoalsAsync(owner, default));
        var results = await Task.WhenAll(repo.AddContributionAsync(owner, goal.Id, 20, date, "a", default),
            repo.AddContributionAsync(owner, goal.Id, 30, date, "b", default));
        Assert.All(results, r => Assert.True(r.IsSuccess, r.Message));
        Assert.False((await repo.AddContributionAsync(owner, goal.Id, 70, date, "a", default)).IsSuccess);
        var contributions = await repo.GetContributionsAsync(owner, goal.Id, default);
        Assert.Equal(2, contributions.Count);
        Assert.Equal(50m, contributions.Sum(c => c.Amount));
        Assert.Equal(50m, (await repo.GetGoalByIdAsync(owner, goal.Id, default))!.CurrentAmount);
    }

    [EmulatorFact]
    public async Task FebruaryClampsDayAndIncludesOnlyEligibleRecurringExpenses()
    {
        const string user = "user";
        var recurring = new CosmosRecurringExpenseRepository(provider);
        Assert.True((await recurring.UpsertRecurringExpenseAsync(user, null, "Renta", 100, "Hogar", "Banco", 31, "2024-01", "2024-02", true, default)).IsSuccess);
        await provider.Recurring.CreateItemAsync(new ObligationDocument { Id = "bill", UserId = user, StartMonth = "2024-01",
            MovementType = "Hogar", PaymentMethod = "Banco", IsActive = true });
        var catalog = new Mock<ICatalogRepository>();
        catalog.Setup(c => c.GetCatalogsAsync(user, default)).ReturnsAsync(new ExpenseCatalog(["Hogar"], ["Banco"]));
        var repo = new CosmosExpenseRepository(provider, catalog.Object);
        var item = Assert.Single(await repo.GetExpensesAsync(user, "2024-02", default));
        Assert.Equal(new DateOnly(2024, 2, 29), item.Date);
        Assert.Equal(item.Id, Assert.Single(await repo.GetExpensesAsync(user, "2024-02", default)).Id);
        Assert.Empty(await repo.GetExpensesAsync(user, "2024-03", default));
    }
}
