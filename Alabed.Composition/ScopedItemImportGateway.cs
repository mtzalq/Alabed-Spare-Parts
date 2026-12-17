using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Products;
using Alabed.Presentation.Core.Import;

namespace Alabed.Composition;

/// <summary>DEF-108: reads txt/csv/xlsx name lists and adds the items in one save (names only, no price, no stock).</summary>
public sealed class ScopedItemImportGateway(IServiceScopeFactory scopes) : IItemImportGateway
{
    private static string Collapse(string s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public Task<IReadOnlyList<string>> ReadRowsAsync(string path, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return Task.Run<IReadOnlyList<string>>(() => ext switch
        {
            ".txt" => File.ReadAllLines(path),
            ".csv" => ReadCsv(path),
            ".xlsx" => ReadXlsx(path),
            _ => throw new DomainException("نوع الملف ده مش مدعوم. اختار ملف txt أو csv أو xlsx."),
        }, ct);
    }

    private static string[] ReadCsv(string path)
    {
        var rows = File.ReadAllLines(path).Select(SplitCsv).ToList();
        if (rows.Count == 0) return [];
        string[] headers = ["name", "الاسم", "اسم الصنف", "اسم", "الصنف"];
        var col = Array.FindIndex(rows[0], h => headers.Contains(Collapse(h), StringComparer.OrdinalIgnoreCase));
        if (col < 0) col = 0;
        return rows.Select(r => col < r.Length ? r[col] : "").ToArray();
    }

    private static string[] SplitCsv(string line)
    {
        var fields = new List<string>(); var cur = new System.Text.StringBuilder(); var q = false;
        var sep = line.Contains(';') && !line.Contains(',') ? ';' : ',';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else q = false; } else cur.Append(c); }
            else if (c == '"') q = true;
            else if (c == sep) { fields.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        fields.Add(cur.ToString());
        return fields.ToArray();
    }

    /// <summary>First worksheet, column A (or the column titled name), shared strings and inline strings.</summary>
    private static string[] ReadXlsx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = new List<string>();
        var sst = zip.GetEntry("xl/sharedStrings.xml");
        if (sst is not null)
        {
            using var st = sst.Open();
            foreach (var si in XDocument.Load(st).Descendants(ns + "si")) shared.Add(string.Concat(si.Descendants(ns + "t").Select(t => t.Value)));
        }
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet") && e.FullName.EndsWith(".xml"))
            ?? throw new DomainException("ملف الإكسيل ده فاضي.");
        using var ss = sheet.Open();
        var cells = new List<(int Row, string Col, string Text)>();
        foreach (var c in XDocument.Load(ss).Descendants(ns + "c"))
        {
            var r = (string?)c.Attribute("r") ?? ""; var col = new string(r.TakeWhile(char.IsLetter).ToArray()); var row = int.Parse("0" + new string(r.SkipWhile(char.IsLetter).ToArray()));
            var type = (string?)c.Attribute("t");
            var v = c.Element(ns + "v")?.Value ?? "";
            var text = type == "s" && int.TryParse(v, out var idx) && idx < shared.Count ? shared[idx]
                : type == "inlineStr" ? string.Concat(c.Descendants(ns + "t").Select(t => t.Value)) : v;
            cells.Add((row, col, text));
        }
        string[] headers = ["name", "الاسم", "اسم الصنف", "اسم", "الصنف"];
        var first = cells.Where(c => c.Row == cells.Min(x => x.Row)).ToList();
        var nameCol = first.FirstOrDefault(c => headers.Contains(Collapse(c.Text), StringComparer.OrdinalIgnoreCase)).Col ?? "A";
        return cells.Where(c => c.Col == nameCol).OrderBy(c => c.Row).Select(c => c.Text).ToArray();
    }

    public async Task<IReadOnlySet<string>> ExistingNamesAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var all = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync(ct);
        return all.Select(p => Collapse(p.Name)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<int> ImportAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var existing = await catalog.ListProductsAsync(ct);
        var have = existing.Select(p => Collapse(p.Name)).ToHashSet(StringComparer.Ordinal);
        var codes = existing.Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        var unit = (await catalog.ListUnitsAsync(ct)).FirstOrDefault(u => u.Name == "قطعة");
        var unitId = unit?.Id ?? await sp.GetRequiredService<CatalogService>().CreateUnitAsync("قطعة", ct);
        var next = existing.Count + 1; var added = 0;
        foreach (var raw in names)
        {
            var name = Collapse(raw);
            if (name.Length == 0 || !have.Add(name)) continue;
            string code; do { code = $"P-{next++:D4}"; } while (!codes.Add(code));
            await catalog.AddProductAsync(new Product(code, name, unitId, null, null, false), ct);
            added++;
        }
        await uow.SaveChangesAsync(ct);   // one save: either all items are added or none
        return added;
    }
}
