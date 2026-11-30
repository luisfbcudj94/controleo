using System.Globalization;
using Microsoft.Azure.Cosmos;
namespace Controleo.Infrastructure.Persistence;
internal static class CosmosHelper
{
    public static async Task<List<T>> QueryAsync<T>(Container container, QueryDefinition query, CancellationToken ct, PartitionKey? partition = null)
    {
        var options = new QueryRequestOptions { PartitionKey = partition, MaxItemCount = partition.HasValue ? -1 : null };
        using var iterator = container.GetItemQueryIterator<T>(query, requestOptions: options);
        var rows = new List<T>();
        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(ct);
            rows.AddRange(page);
        }
        return rows;
    }
    public static string[] NormalizeCatalog(IEnumerable<string>? s) => (s ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static bool IsAllowedValue(string v, IEnumerable<string> a) => a.Any(x => string.Equals(x.Trim(), v.Trim(), StringComparison.OrdinalIgnoreCase));
    public static DateTimeOffset ParseDateTimeOffset(string? raw, DateTimeOffset fb) => string.IsNullOrWhiteSpace(raw) ? fb : DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var p) ? p.ToUniversalTime() : fb;
    public static bool IsValidMonthKey(string? mk) => !string.IsNullOrWhiteSpace(mk) && DateOnly.TryParseExact($"{mk}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
