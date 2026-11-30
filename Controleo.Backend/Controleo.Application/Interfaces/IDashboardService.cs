using Controleo.Domain.Entities;
namespace Controleo.Application.Interfaces;
public interface IDashboardService
{
    Task<DashboardSummary> GetSummaryAsync(string userId, string mk, CancellationToken ct);
    Task<IReadOnlyList<DashboardCategoryItem>> GetDashboardByCategoryAsync(string userId, string monthKey, CancellationToken ct);
    Task<IReadOnlyList<DashboardPaymentMethodItem>> GetDashboardByPaymentMethodAsync(string userId, string monthKey, CancellationToken ct);
}
