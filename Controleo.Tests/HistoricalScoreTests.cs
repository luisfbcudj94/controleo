using Controleo.Application.Options;
using Controleo.Application.Services;
using Controleo.Domain.Entities;
using Controleo.Domain.Interfaces;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Controleo.Tests;

public class HistoricalScoreTests
{
    [Fact]
    public async Task UsesEffectiveCategoriesAndCalendarDaysAcrossMonths()
    {
        var budgets = new Mock<IBudgetRepository>(MockBehavior.Strict);
        budgets.Setup(r => r.GetMonthlyBudgetsAsync("u", It.IsAny<IReadOnlyList<string>>(), default))
            .ReturnsAsync(new Dictionary<string, IReadOnlyList<BudgetItem>> {
                ["2024-01"] = [new BudgetItem("A", 310, default)], ["2024-02"] = [new BudgetItem("B", 580, default)]
            });
        var expenses = new Mock<IExpenseRepository>();
        var start = new DateOnly(2024, 1, 31);
        var end = new DateOnly(2024, 2, 1);
        expenses.Setup(r => r.GetExpensesAsync("u", "2024-01", default)).ReturnsAsync([new ExpenseItem("1",start,"",10,"A","",default,default)]);
        expenses.Setup(r => r.GetExpensesAsync("u", "2024-02", default)).ReturnsAsync([
            new ExpenseItem("2",end,"",5,"B","",default,default), new ExpenseItem("3",end,"",200,"A","",default,default)]);
        var obligations = new Mock<IObligationRepository>();
        obligations.Setup(r => r.GetObligationsAsync("u", default)).ReturnsAsync([]);
        var service = new FinancialInsightsService(expenses.Object, budgets.Object, obligations.Object,
            Mock.Of<IUserProfileRepository>(), Mock.Of<IFinancialInsightRepository>(), Mock.Of<IAiRecommendationProvider>(), Options.Create(new AiBudgetOptions()));
        var score = await service.GetFinancialScoreAsync("u", start, end, default);
        Assert.Equal(0.5m, score.BudgetUtilizationRatio);
    }
}
