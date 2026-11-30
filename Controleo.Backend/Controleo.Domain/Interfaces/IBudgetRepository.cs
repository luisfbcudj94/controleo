using Controleo.Domain.Common;
using Controleo.Domain.Entities;
namespace Controleo.Domain.Interfaces;
public interface IBudgetRepository
{
    Task<IReadOnlyDictionary<string, IReadOnlyList<BudgetItem>>> GetMonthlyBudgetsAsync(string userId, IReadOnlyList<string> months, CancellationToken ct);
    Task<IReadOnlyList<BudgetItem>> GetBudgetsAsync(string userId, CancellationToken ct, string? month = null);
    Task<OperationResult> UpsertBudgetAsync(string userId, string movementType, decimal amount, CancellationToken ct);
    Task<OperationResult> DeleteBudgetAsync(string userId, string movementType, CancellationToken ct);
}
