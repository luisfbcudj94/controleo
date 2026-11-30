using System.Globalization;
using Controleo.Domain.Common;
using Controleo.Domain.Entities;
using Controleo.Domain.Interfaces;
using Microsoft.Azure.Cosmos;

namespace Controleo.Infrastructure.Persistence;
public sealed class CosmosBudgetRepository(CosmosContainerProvider p) : IBudgetRepository
{
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<BudgetItem>>> GetMonthlyBudgetsAsync(string userId, IReadOnlyList<string> months, CancellationToken ct)
    {
        var data = await LoadVersionsAsync(userId, ct);
        return months.ToDictionary(month => month, month => SelectVersions(data, month));
    }

    private Task<List<BudgetDocument>> LoadVersionsAsync(string userId, CancellationToken ct) =>
        CosmosHelper.QueryAsync<BudgetDocument>(p.Budgets, new QueryDefinition("SELECT * FROM c WHERE c.userId = @uid").WithParameter("@uid", userId), ct);

    public async Task<IReadOnlyList<BudgetItem>> GetBudgetsAsync(string userId, CancellationToken ct, string? month = null)
    {
        var data = await LoadVersionsAsync(userId, ct);
        var selected = month ?? DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return SelectVersions(data, selected);
    }

    internal static IReadOnlyList<BudgetItem> SelectVersions(IEnumerable<BudgetDocument> data, string month)
    {
        return data.Where(d => !string.IsNullOrWhiteSpace(d.MovementType))
            .Select(d => new { Doc = d, From = d.EffectiveMonth ?? (d.UpdatedAt?.Length >= 7 ? d.UpdatedAt[..7] : "0001-01") })
            .Where(x => string.CompareOrdinal(x.From, month) <= 0)
            .GroupBy(x => x.Doc.MovementType, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.From, StringComparer.Ordinal)
                .ThenByDescending(x => x.Doc.EffectiveMonth != null)
                .ThenByDescending(x => x.Doc.UpdatedAt, StringComparer.Ordinal)
                .First().Doc)
            .Where(d => !d.Deleted)
            .Select(d => new BudgetItem(d.MovementType, d.Amount, CosmosHelper.ParseDateTimeOffset(d.UpdatedAt, DateTimeOffset.MinValue)))
            .OrderBy(b => b.MovementType).ToArray();
    }
    public Task<OperationResult> UpsertBudgetAsync(string userId, string mt, decimal amount, CancellationToken ct)
        => WriteVersionAsync(userId, mt, amount, false, ct);

    public Task<OperationResult> DeleteBudgetAsync(string userId, string mt, CancellationToken ct)
        => WriteVersionAsync(userId, mt, 0m, true, ct);

    private async Task<OperationResult> WriteVersionAsync(string userId, string mt, decimal amount, bool deleted, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mt)) return new OperationResult(false, "La categoría es requerida.");
        var name = mt.Trim();
        var now = DateTimeOffset.UtcNow;
        var month = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var document = new BudgetDocument {
            Id = BuildKey(userId, name) + "-" + month, UserId = userId, MovementType = name,
            EffectiveMonth = month, Deleted = deleted, Amount = amount, UpdatedAt = now.ToString("O")
        };
        try
        {
            await p.Budgets.UpsertItemAsync(document, new PartitionKey(name), cancellationToken: ct);
        }
        catch (CosmosException)
        {
            return new OperationResult(false, "No se pudo guardar el presupuesto. Intenta de nuevo.");
        }
        return new OperationResult(true, deleted ? "Presupuesto eliminado." : "Presupuesto guardado.");
    }
    private static string BuildKey(string uid, string mt) => $"{uid.Trim().Replace("/","_").ToLowerInvariant()}-budget-{mt.Trim().Replace("/","_").ToLowerInvariant()}";
}
