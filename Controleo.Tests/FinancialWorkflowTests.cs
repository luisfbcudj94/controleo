using Controleo.Application.DTOs;
using Controleo.Application.Services;
using Controleo.Domain.Interfaces;
using Controleo.Infrastructure.Auth;
using Controleo.Infrastructure.Options;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using Controleo.Infrastructure.Persistence;

namespace Controleo.Tests;

public class FinancialWorkflowTests
{
    [Theory]
    [InlineData("2026-01", 20)]
    [InlineData("2026-02", 30)]
    [InlineData("2026-03", 30)]
    [InlineData("2026-04", null)]
    [InlineData("2026-05", 45)]
    public void BudgetHistoryIncludesLegacyChangesAndDeletion(string month, int? expected)
    {
        BudgetDocument[] versions = [
            new() { MovementType = "Hogar", Amount = 20, UpdatedAt = "2026-01-04T00:00:00Z" },
            new() { MovementType = "Hogar", Amount = 30, EffectiveMonth = "2026-02" },
            new() { MovementType = "Hogar", Deleted = true, EffectiveMonth = "2026-04" },
            new() { MovementType = "Hogar", Amount = 45, EffectiveMonth = "2026-05" }
        ];
        var result = CosmosBudgetRepository.SelectVersions(versions, month);
        if (expected.HasValue) Assert.Equal((decimal)expected.Value, Assert.Single(result).Amount);
        else Assert.Empty(result);
    }

    [Fact]
    public void ReversingContributionReopensCompletedGoal()
    {
        var goal = new Controleo.Infrastructure.Persistence.GoalDocument { Status = "Active", TargetAmount = 100, CurrentAmount = 75 };
        goal.ApplyContribution(25);
        Assert.Equal("Completed", goal.Status);
        Assert.Equal(100m, goal.CurrentAmount);
        goal.ApplyContribution(-25);
        Assert.Equal("Active", goal.Status);
        Assert.Equal(75m, goal.CurrentAmount);
    }

    [Fact]
    public async Task PublicRegistrationRejectsReservedAddressBeforeDatabaseAccess()
    {
        var storage = Options.Create(new CosmosStorageOptions { Endpoint = "https://localhost:8081", Key = Convert.ToBase64String(new byte[64]) });
        var auth = new LocalUserAuthService(new CosmosContainerProvider(storage), Options.Create(new LocalAuthOptions { SuperAdminEmail = "owner@example.org" }));

        var result = await auth.RegisterAsync("Example", " OWNER@example.org ", "example-password", default);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Session);
        Assert.Contains("administrativa", result.ErrorMessage);
    }

    [Theory]
    [InlineData("2025-12")]
    [InlineData("invalid")]
    public async Task RecurrenceRejectsInvalidEndBeforeWriting(string endMonth)
    {
        var repository = new Mock<IRecurringExpenseRepository>(MockBehavior.Strict);
        var service = new RecurringExpenseService(repository.Object, Mock.Of<ICatalogRepository>(), Mock.Of<IExpenseRepository>());
        var request = new RecurringExpenseUpsertRequest("Renta", 1, "Hogar", "Banco", 1, "2026-01", endMonth, null, null, true);

        var result = await service.UpsertRecurringExpenseAsync("owner", null, request, default);

        Assert.False(result.IsSuccess);
        repository.VerifyNoOtherCalls();
    }
}
