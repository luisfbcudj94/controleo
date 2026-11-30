using System.Globalization;
using System.Text;
using Controleo.Domain.Entities;

namespace Controleo.Infrastructure.Persistence;

internal sealed class ExpenseSearch(string input)
{
    private readonly string[] tokens = Words(input);

    public bool Matches(ExpenseItem item)
    {
        var words = Words($"{item.Description} {item.MovementType} {item.PaymentMethod}");
        return tokens.All(token => words.Any(word => token.Contains(word) || word.Contains(token) || IsClose(token, word)));
    }

    private static string[] Words(string text) => string.Concat(text.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        .ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool IsClose(string query, string word)
    {
        var limit = query.Length >= 7 ? 2 : 1;
        if (Math.Abs(query.Length - word.Length) > limit) return false;
        var row = Enumerable.Range(0, word.Length + 1).ToArray();
        for (var i = 1; i <= query.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= word.Length; j++)
            {
                var prior = row[j];
                row[j] = Math.Min(Math.Min(prior, row[j - 1]) + 1, diagonal + (query[i - 1] == word[j - 1] ? 0 : 1));
                diagonal = prior;
            }
        }
        return row[^1] <= limit;
    }
}
