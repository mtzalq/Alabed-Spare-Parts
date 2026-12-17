using Alabed.Domain.Common;

namespace Alabed.Presentation.Core.Sales;

/// <summary>One searchable item+unit row for the invoice picker.</summary>
public sealed record ProductHit(
    Guid ProductId, Guid ProductUnitId, string Name, string UnitName,
    string? Code = null, string? Barcode = null, IReadOnlyList<string>? AltNames = null,
    Money? DefaultPrice = null, Money? DefaultCost = null, IReadOnlyList<NamedPrice>? OtherPrices = null,
    /// <summary>How many base units one of this unit contains (1 for the base unit, e.g. 12 for a box of 12). Feeds the pre-posting stock check.</summary>
    decimal BasePerUnit = 1m,
    /// <summary>Stage 10.1: the item is tracked by batch/expiry, so a transfer line must name the batch it moves.</summary>
    bool TracksExpiry = false);

/// <summary>A named sale price (جملة / قطاعي...) the user can pick on a sales line. Only a default; the line price stays editable.</summary>
public sealed record NamedPrice(string Name, Money Price);

/// <summary>
/// Port for the single search box (name / code / barcode / alt names, PO-32/33/34).
/// STUB: the backend lane is adding SearchProductsAsync; an adapter will implement this over it.
/// </summary>
public interface IProductSearch
{
    Task<IReadOnlyList<ProductHit>> SearchAsync(string query, int take, CancellationToken ct = default);
    Task<ProductHit?> FindByBarcodeAsync(string barcode, CancellationToken ct = default);
    /// <summary>Every unit of one product (for reopening a saved draft). Empty when the product is not in the index.</summary>
    Task<IReadOnlyList<ProductHit>> UnitsOfProductAsync(Guid productId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProductHit>>([]);
    /// <summary>The whole index, first `take` rows (the ▾ "open list" button beside the search box).</summary>
    Task<IReadOnlyList<ProductHit>> ListAllAsync(int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProductHit>>([]);
}

/// <summary>
/// In-memory index (PO-32/34: instant search from memory). Every query word must match the start of a word
/// (or contain, for 3+ chars) in the normalized name, code, barcode or alt names. Used for training mode,
/// tests, and as the first runtime implementation until the backend search lands.
/// </summary>
public sealed class InMemoryProductIndex : IProductSearch
{
    private readonly List<(ProductHit Hit, string Key)> rows;

    public InMemoryProductIndex(IEnumerable<ProductHit> hits)
    {
        rows = hits.Select(h => (h, ArabicNormalizer.Normalize(
            string.Join(' ', new[] { h.Name, h.Code, h.Barcode }.Concat(h.AltNames ?? [])
                .Where(s => !string.IsNullOrWhiteSpace(s)))))).ToList();
    }

    public Task<IReadOnlyList<ProductHit>> SearchAsync(string query, int take, CancellationToken ct = default)
    {
        var words = ArabicNormalizer.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return Task.FromResult<IReadOnlyList<ProductHit>>([]);
        var compact = Compact(string.Join(' ', words));   // "AB1234X" finds "AB-1234 X": spaces and dashes are ignored
        IReadOnlyList<ProductHit> result = rows
            .Where(r => words.All(w => Matches(r.Key, w)) || (compact.Length >= 3 && Compact(r.Key).Contains(compact, StringComparison.Ordinal)))
            .OrderBy(r => r.Hit.Name.Length)
            .Take(take).Select(r => r.Hit).ToList();
        return Task.FromResult(result);
    }

    public Task<ProductHit?> FindByBarcodeAsync(string barcode, CancellationToken ct = default) =>
        Task.FromResult(rows.Select(r => r.Hit).FirstOrDefault(h => h.Barcode == barcode.Trim()));

    public Task<IReadOnlyList<ProductHit>> ListAllAsync(int take, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProductHit>>(rows.OrderBy(r => r.Hit.Name).Take(take).Select(r => r.Hit).ToList());

    public Task<IReadOnlyList<ProductHit>> UnitsOfProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProductHit>>(rows.Select(r => r.Hit).Where(h => h.ProductId == productId).ToList());

    private static string Compact(string key) => new string(key.Where(char.IsLetterOrDigit).ToArray());

    private static bool Matches(string key, string word)
    {
        foreach (var token in key.Split(' '))
            if (token.StartsWith(word, StringComparison.Ordinal) || (word.Length >= 3 && token.Contains(word, StringComparison.Ordinal)))
                return true;
        return false;
    }
}
