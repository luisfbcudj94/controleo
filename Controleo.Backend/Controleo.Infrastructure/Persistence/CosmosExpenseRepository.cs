using System.Globalization;
using System.Net;
using Controleo.Domain.Common;
using Controleo.Domain.Entities;
using Controleo.Domain.Interfaces;
using Microsoft.Azure.Cosmos;

namespace Controleo.Infrastructure.Persistence;

public sealed class CosmosExpenseRepository(CosmosContainerProvider p, ICatalogRepository catalogRepo) : IExpenseRepository
{
    public async Task<SaveExpenseResult> SaveAsync(
        string userId,
        string desc,
        decimal amount,
        DateOnly date,
        string mt,
        string pm,
        bool isCredit,
        int? installments,
        string? clientMutationId,
        CancellationToken ct)
    {
        try
        {
            var normalizedClientMutationId = NormalizeClientMutationId(clientMutationId);
            if (!string.IsNullOrWhiteSpace(normalizedClientMutationId))
            {
                var existing = await CosmosHelper.QueryAsync<ExpenseIdentity>(
                    p.Expenses,
                    new QueryDefinition("SELECT TOP 1 c.id FROM c WHERE c.userId = @uid AND c.clientMutationId = @cmid")
                        .WithParameter("@uid", userId)
                        .WithParameter("@cmid", normalizedClientMutationId),
                    ct);

                var existingId = existing.FirstOrDefault()?.Id;
                if (!string.IsNullOrWhiteSpace(existingId))
                {
                    return new SaveExpenseResult(true, $"Gasto guardado (id: {existingId}).", 0, existingId);
                }
            }

            var now = DateTimeOffset.UtcNow;
            var doc = new ExpenseDocument
            {
                Id = string.IsNullOrWhiteSpace(normalizedClientMutationId) ? Guid.NewGuid().ToString("N") :
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{userId.Length}:{userId}{normalizedClientMutationId}"))),
                UserId = userId,
                Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                MonthKey = date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                Description = desc.Trim(),
                Amount = amount,
                MovementType = mt.Trim(),
                PaymentMethod = pm.Trim(),
                IsCredit = isCredit,
                Installments = installments,
                ClientMutationId = normalizedClientMutationId,
                CreatedAt = now.ToString("O", CultureInfo.InvariantCulture),
                UpdatedAt = now.ToString("O", CultureInfo.InvariantCulture)
            };

            try
            {
                await p.Expenses.CreateItemAsync(doc, new PartitionKey(doc.MonthKey), cancellationToken: ct);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict && !string.IsNullOrWhiteSpace(normalizedClientMutationId))
            {
                // Concurrent replay already created the same user-scoped expense.
            }
            return new SaveExpenseResult(true, $"Gasto guardado (id: {doc.Id}).", 0, doc.Id);
        }
        catch (Exception ex)
        {
            return new SaveExpenseResult(false, $"Error: {ex.Message}", 0);
        }
    }

    public async Task<IReadOnlyList<ExpenseItem>> GetExpensesAsync(string userId, string mk, CancellationToken ct)
    {
        await EnsureRecurringAsync(userId, mk, ct);
        var data = await CosmosHelper.QueryAsync<ExpenseDocument>(
            p.Expenses,
            new QueryDefinition("SELECT * FROM c WHERE c.monthKey = @mk AND c.userId = @uid")
                .WithParameter("@mk", mk)
                .WithParameter("@uid", userId),
            ct);

        return data
            .Select(MapExpense)
            .Where(e => e is not null)
            .Cast<ExpenseItem>()
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.UpdatedAt)
            .ToArray();
    }

    public async Task<PagedExpenseResult> GetExpensesPageAsync(string userId, string mk, int pn, int ps, string? mt, string? pm, string? st, CancellationToken ct, bool fuzzy = false)
    {
        await EnsureRecurringAsync(userId, mk, ct);
        var partition = new PartitionKey(mk);
        var where = " FROM c WHERE c.userId = @uid";
        if (!string.IsNullOrWhiteSpace(mt)) where += " AND STRINGEQUALS(TRIM(c.movementType), @mt, true)";
        if (!string.IsNullOrWhiteSpace(pm)) where += " AND STRINGEQUALS(TRIM(c.paymentMethod), @pm, true)";
        if (!fuzzy && !string.IsNullOrWhiteSpace(st)) where += " AND CONTAINS(c.description, @st, true)";
        QueryDefinition Query(string select, string suffix = "") => new QueryDefinition(select + where + suffix)
            .WithParameter("@uid", userId).WithParameter("@mt", mt?.Trim())
            .WithParameter("@pm", pm?.Trim()).WithParameter("@st", st?.Trim());

        var search = fuzzy && !string.IsNullOrWhiteSpace(st) ? new ExpenseSearch(st) : null;
        PagedExpenseResult PageInMemory(IEnumerable<ExpenseDocument> documents)
        {
            var matches = OrderedExpenses(documents).Where(item => search?.Matches(item) ?? true).ToArray();
            var pages = Math.Max(1, (int)Math.Ceiling(matches.Length / (double)ps));
            var page = Math.Clamp(pn, 1, pages);
            return new PagedExpenseResult(matches.Skip((page - 1) * ps).Take(ps).ToArray(), page, ps,
                matches.Length, matches.Sum(e => e.Amount), pages, page > 1, page < pages);
        }

        // Below roughly 500 matching items, a single partition read costs less than separate totals and boundary queries.
        const int probeSize = 513;
        var probe = await CosmosHelper.QueryAsync<ExpenseDocument>(p.Expenses,
            Query(search is null ? $"SELECT TOP {probeSize} *" : "SELECT *"), ct, partition);
        if (probe.Count < probeSize || search is not null) return PageInMemory(probe);

        var totals = (await CosmosHelper.QueryAsync<ExpenseTotals>(p.Expenses,
            Query("SELECT COUNT(1) AS records, SUM(c.amount) AS amount"), ct, partition)).Single();
        var monthStart = DateOnly.ParseExact(mk + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var daysInMonth = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
        var dateParameters = Enumerable.Range(0, daysInMonth).Select(i => "@day" + i).ToArray();
        var validDates = Query("SELECT VALUE COUNT(1)", $" AND c.date IN ({string.Join(",", dateParameters)})");
        for (var i = 0; i < daysInMonth; i++)
            validDates.WithParameter(dateParameters[i], monthStart.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var canonicalCount = (await CosmosHelper.QueryAsync<int>(p.Expenses, validDates, ct, partition)).Single();
        if (canonicalCount != totals.Records)
            return PageInMemory(await CosmosHelper.QueryAsync<ExpenseDocument>(p.Expenses, Query("SELECT *"), ct, partition));

        var pageCount = Math.Max(1, (int)Math.Ceiling(totals.Records / (double)ps));
        var pageNumber = Math.Clamp(pn, 1, pageCount);
        var offset = (pageNumber - 1) * ps;
        var dates = await CosmosHelper.QueryAsync<string>(p.Expenses,
            Query("SELECT VALUE c.date", " ORDER BY c.date DESC OFFSET @offset LIMIT @size")
                .WithParameter("@offset", offset).WithParameter("@size", ps), ct, partition);
        if (dates.Count == 0)
            return PageInMemory(await CosmosHelper.QueryAsync<ExpenseDocument>(p.Expenses, Query("SELECT *"), ct, partition));

        var preceding = offset == 0 ? 0 : (await CosmosHelper.QueryAsync<int>(p.Expenses,
            Query("SELECT VALUE COUNT(1)", " AND c.date > @first").WithParameter("@first", dates[0]), ct, partition)).Single();
        var rows = await CosmosHelper.QueryAsync<ExpenseDocument>(p.Expenses,
            Query("SELECT *", " AND c.date >= @last AND c.date <= @first")
                .WithParameter("@last", dates[^1]).WithParameter("@first", dates[0]), ct, partition);
        var items = OrderedExpenses(rows).Skip(Math.Max(0, offset - preceding)).Take(ps).ToArray();
        return new PagedExpenseResult(items, pageNumber, ps, totals.Records, totals.Amount,
            pageCount, pageNumber > 1, pageNumber < pageCount);
    }

    private static IOrderedEnumerable<ExpenseItem> OrderedExpenses(IEnumerable<ExpenseDocument> rows) =>
        rows.Select(MapExpense).OfType<ExpenseItem>().OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.UpdatedAt).ThenBy(e => e.Id, StringComparer.Ordinal);

    private sealed record ExpenseTotals(int Records, decimal Amount);

    public async Task<IReadOnlyList<string>> GetAvailableMonthKeysAsync(string userId, CancellationToken ct)
    {
        var keys = await CosmosHelper.QueryAsync<string>(p.Expenses,
            new QueryDefinition("SELECT DISTINCT VALUE (IS_STRING(c.monthKey) ? c.monthKey : '') FROM c WHERE c.userId = @uid")
                .WithParameter("@uid", userId), ct);
        var valid = keys.Where(CosmosHelper.IsValidMonthKey).ToHashSet(StringComparer.Ordinal);
        if (keys.All(valid.Contains)) return valid.OrderBy(k => k).ToArray();
        var legacy = await CosmosHelper.QueryAsync<string>(p.Expenses,
            new QueryDefinition("SELECT DISTINCT VALUE c.date FROM c WHERE c.userId = @uid AND (NOT IS_DEFINED(c.monthKey) OR NOT ARRAY_CONTAINS(@valid, c.monthKey))")
                .WithParameter("@uid", userId).WithParameter("@valid", valid.ToArray()), ct);
        foreach (var raw in legacy)
            if (DateOnly.TryParse(raw, out var date)) valid.Add(date.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        return valid.OrderBy(k => k).ToArray();
    }

    public async Task<OperationResult> UpdateExpenseAsync(string userId, string id, string desc, decimal amount, DateOnly date, string mt, string pm, bool isCredit, int? installments, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new OperationResult(false, "El id es requerido.");

        try
        {
            var existing = await GetDocAsync(userId, id, ct);
            if (existing is null)
                return new OperationResult(false, "No existe.");

            var targetMonthKey = date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var updated = new ExpenseDocument
            {
                Id = existing.Id,
                UserId = userId,
                Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                MonthKey = targetMonthKey,
                Description = desc.Trim(),
                Amount = amount,
                MovementType = mt.Trim(),
                PaymentMethod = pm.Trim(),
                IsCredit = isCredit,
                Installments = installments,
                ClientMutationId = existing.ClientMutationId,
                SourceRecurringId = existing.SourceRecurringId,
                SourceRecurringMonth = existing.SourceRecurringMonth,
                CreatedAt = string.IsNullOrWhiteSpace(existing.CreatedAt)
                    ? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                    : existing.CreatedAt,
                UpdatedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };

            await p.Expenses.UpsertItemAsync(updated, new PartitionKey(updated.MonthKey), cancellationToken: ct);
            if (!string.Equals(existing.MonthKey, updated.MonthKey, StringComparison.Ordinal))
                await DelDocAsync(existing.Id, existing.MonthKey, ct);

            return new OperationResult(true, "Actualizado.");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<OperationResult> DeleteExpenseAsync(string userId, string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new OperationResult(false, "El id es requerido.");

        try
        {
            var existing = await GetDocAsync(userId, id, ct);
            if (existing is null)
                return new OperationResult(false, "No existe.");

            await DelDocAsync(existing.Id, existing.MonthKey, ct);
            return new OperationResult(true, "Eliminado.");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    public async Task<int> CountExpensesByMovementTypeAsync(string userId, string mt, CancellationToken ct)
    {
        try
        {
            var r = await CosmosHelper.QueryAsync<int>(
                p.Expenses,
                new QueryDefinition("SELECT VALUE COUNT(1) FROM c WHERE c.userId = @uid AND c.movementType = @mt")
                    .WithParameter("@uid", userId)
                    .WithParameter("@mt", mt),
                ct);

            return r.FirstOrDefault();
        }
        catch
        {
            return 0;
        }
    }

    public async Task<OperationResult> DeleteAllByMovementTypeAsync(string userId, string mt, CancellationToken ct)
    {
        try
        {
            var expenses = await CosmosHelper.QueryAsync<ExpenseDocument>(
                p.Expenses,
                new QueryDefinition("SELECT c.id, c.monthKey FROM c WHERE c.userId = @uid AND c.movementType = @mt")
                    .WithParameter("@uid", userId)
                    .WithParameter("@mt", mt),
                ct);

            foreach (var expense in expenses)
            {
                try
                {
                    await p.Expenses.DeleteItemAsync<ExpenseDocument>(expense.Id, new PartitionKey(expense.MonthKey), cancellationToken: ct);
                }
                catch
                {
                }
            }

            var recurring = await CosmosHelper.QueryAsync<RecurringExpenseDocument>(
                p.Recurring,
                new QueryDefinition("SELECT c.id FROM c WHERE c.userId = @uid AND c.movementType = @mt")
                    .WithParameter("@uid", userId)
                    .WithParameter("@mt", mt),
                ct);

            foreach (var item in recurring)
            {
                try
                {
                    await p.Recurring.DeleteItemAsync<RecurringExpenseDocument>(item.Id, new PartitionKey(item.Id), cancellationToken: ct);
                }
                catch
                {
                }
            }

            return new OperationResult(true, $"Eliminados {expenses.Count} gastos y {recurring.Count} recurrentes.");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, $"Error: {ex.Message}");
        }
    }

    private async Task EnsureRecurringAsync(string userId, string mk, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact($"{mk}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var monthStart))
            return;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (string.CompareOrdinal(mk, today.ToString("yyyy-MM", CultureInfo.InvariantCulture)) > 0)
            return;

        var items = await CosmosHelper.QueryAsync<RecurringExpenseDocument>(
            p.Recurring,
            new QueryDefinition("SELECT * FROM c WHERE c.userId = @uid AND c.isActive = true AND (NOT IS_DEFINED(c.docType) OR c.docType != 'obligation')").WithParameter("@uid", userId),
            ct);

        if (items.Count == 0)
            return;

        var catalog = await catalogRepo.GetCatalogsAsync(userId, ct);
        var generated = await CosmosHelper.QueryAsync<string>(p.Expenses, new QueryDefinition(
            "SELECT VALUE c.sourceRecurringId FROM c WHERE c.userId = @uid AND c.sourceRecurringMonth = @mk")
            .WithParameter("@uid", userId).WithParameter("@mk", mk), ct, new PartitionKey(mk));
        var existingIds = generated.ToHashSet(StringComparer.Ordinal);
        foreach (var rec in items)
        {
            if (string.IsNullOrWhiteSpace(rec.Id)
                || !CosmosHelper.IsValidMonthKey(rec.StartMonth)
                || (!string.IsNullOrEmpty(rec.EndMonth) && string.CompareOrdinal(mk, rec.EndMonth) > 0)
                || string.CompareOrdinal(mk, rec.StartMonth) < 0)
                continue;

            var dayOfMonth = Math.Min(Math.Max(rec.DayOfMonth, 1), DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
            var dueDate = new DateOnly(monthStart.Year, monthStart.Month, dayOfMonth);
            if (mk == today.ToString("yyyy-MM", CultureInfo.InvariantCulture) && dueDate > today)
                continue;

            if (!CosmosHelper.IsAllowedValue(rec.MovementType ?? string.Empty, catalog.MovementTypes)
                || !CosmosHelper.IsAllowedValue(rec.PaymentMethod ?? string.Empty, catalog.PaymentMethods))
                continue;

            if (existingIds.Contains(rec.Id))
                continue;

            var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            try
            {
                await p.Expenses.CreateItemAsync(
                new ExpenseDocument
                {
                    Id = "rec-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.UTF8.GetBytes($"{userId.Length}:{userId}{mk}{rec.Id}"))),
                    UserId = userId,
                    Date = dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    MonthKey = mk,
                    Description = rec.Description?.Trim() ?? string.Empty,
                    Amount = rec.Amount,
                    MovementType = rec.MovementType?.Trim() ?? string.Empty,
                    PaymentMethod = rec.PaymentMethod?.Trim() ?? string.Empty,
                    SourceRecurringId = rec.Id,
                    SourceRecurringMonth = mk,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new PartitionKey(mk),
                cancellationToken: ct);
            }
            catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                // Another request generated the same occurrence.
            }
        }
    }

    private async Task<ExpenseDocument?> GetDocAsync(string uid, string id, CancellationToken ct)
    {
        return (await CosmosHelper.QueryAsync<ExpenseDocument>(
            p.Expenses,
            new QueryDefinition("SELECT TOP 1 * FROM c WHERE c.id = @id AND c.userId = @uid")
                .WithParameter("@id", id)
                .WithParameter("@uid", uid),
            ct)).FirstOrDefault();
    }

    private async Task DelDocAsync(string id, string? mk, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(mk))
            return;

        try
        {
            await p.Expenses.DeleteItemAsync<ExpenseDocument>(id, new PartitionKey(mk), cancellationToken: ct);
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }

    private static ExpenseItem? MapExpense(ExpenseDocument d)
    {
        if (string.IsNullOrWhiteSpace(d.Id))
            return null;

        if (!DateOnly.TryParse(d.Date, out var date))
            date = DateOnly.FromDateTime(DateTime.UtcNow);

        var createdAt = CosmosHelper.ParseDateTimeOffset(d.CreatedAt, DateTimeOffset.UtcNow);
        return new ExpenseItem(
            d.Id,
            date,
            d.Description ?? string.Empty,
            d.Amount,
            d.MovementType ?? string.Empty,
            d.PaymentMethod ?? string.Empty,
            createdAt,
            CosmosHelper.ParseDateTimeOffset(d.UpdatedAt, createdAt),
            d.IsCredit,
            d.Installments);
    }

    private static string? NormalizeClientMutationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length <= 128 ? trimmed : trimmed[..128];
    }
}
