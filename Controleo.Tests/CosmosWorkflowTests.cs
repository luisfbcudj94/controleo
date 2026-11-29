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
        Provider = new CosmosContainerProvider(Options.Create(options));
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
