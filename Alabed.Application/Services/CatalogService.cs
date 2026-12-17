using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Pricing;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Units;
using Alabed.Domain.Entities.Warehouses;

namespace Alabed.Application.Services;

/// <summary>Master-data use cases (MD): units, categories, products+units, price lists+prices, parties+opening balances, payment methods, warehouses.</summary>
public class CatalogService(ICatalogRepository catalog, IUnitOfWork uow)
{
    public async Task<Guid> CreateUnitAsync(string name, CancellationToken ct = default)
    {
        var trimmed = InputGuards.RequireName(name, "اسم الوحدة");
        if ((await catalog.ListUnitsAsync(ct)).Any(u => u.Name == trimmed))
            throw new DomainException($"في وحدة بنفس الاسم موجودة: {trimmed}");
        var unit = new Unit(trimmed);
        await catalog.AddUnitAsync(unit, ct);
        await uow.SaveChangesAsync(ct);
        return unit.Id;
    }

    public async Task<Guid> CreateCategoryAsync(string name, Guid? parentId = null, CancellationToken ct = default)
    {
        var category = new ProductCategory(InputGuards.RequireName(name, "اسم الفئة"), parentId);
        await catalog.AddCategoryAsync(category, ct);
        await uow.SaveChangesAsync(ct);
        return category.Id;
    }

    public async Task<Guid> CreateProductAsync(
        string code, string name, Guid baseUnitId,
        string? barcode = null, Guid? categoryId = null, bool tracksExpiry = false,
        CancellationToken ct = default)
    {
        if (await catalog.ProductCodeExistsAsync(code, ct))
            throw new DomainException($"Product code already exists: {code}");

        _ = await catalog.GetUnitAsync(baseUnitId, ct)
            ?? throw new DomainException("Base unit not found.");

        var product = new Product(code, name, baseUnitId, barcode, categoryId, tracksExpiry);
        await catalog.AddProductAsync(product, ct);
        await uow.SaveChangesAsync(ct);
        return product.Id;
    }

    public async Task AddProductUnitAsync(
        Guid productId, Guid unitId, decimal conversionFactor, string? barcode = null, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("Product not found.");

        _ = await catalog.GetUnitAsync(unitId, ct)
            ?? throw new DomainException("Unit not found.");

        InputGuards.RequirePositiveUnits(conversionFactor, "معامل التحويل");
        if (!string.IsNullOrWhiteSpace(barcode))
        {
            var trimmed = barcode.Trim();
            if (await catalog.FindProductUnitByBarcodeAsync(trimmed, ct) is not null)
                throw new DomainException("الباركود ده مستخدم لوحدة تانية.");
            if (await catalog.FindProductByBarcodeAsync(trimmed, ct) is not null)
                throw new DomainException("الباركود ده مستخدم لصنف تاني.");
        }

        product.AddUnit(unitId, Quantity.FromUnits(conversionFactor), barcode);
        await uow.SaveChangesAsync(ct);
    }

    // ---- PO-46 units 1..n CRUD (D-UX-6 editor) ----

    /// <summary>One row of the units editor: base unit first, then by factor.</summary>
    public sealed record ProductUnitRow(
        Guid ProductUnitId, Guid UnitId, string UnitName, decimal ConversionFactor,
        string? Barcode, bool IsBase, bool IsArchived);

    public async Task<IReadOnlyList<ProductUnitRow>> GetProductUnitsAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        var names = (await catalog.ListUnitsAsync(ct)).ToDictionary(u => u.Id, u => u.Name);
        return product.Units
            .OrderBy(u => u.UnitId == product.BaseUnitId ? 0 : 1)
            .ThenBy(u => u.ConversionFactor.Thousandths)
            .Select(u => new ProductUnitRow(
                u.Id, u.UnitId, names.TryGetValue(u.UnitId, out var n) ? n : string.Empty,
                u.ConversionFactor.ToUnits(), u.Barcode,
                u.UnitId == product.BaseUnitId, u.IsArchived))
            .ToList();
    }

    /// <summary>
    /// Edit a unit's factor or barcode. Old documents are unaffected: they carry their own
    /// snapshot (PO-46(4)). The base unit's factor stays 1. A barcode already on another unit
    /// or product is refused (POS scan must resolve to exactly one).
    /// </summary>
    public async Task UpdateProductUnitAsync(
        Guid productId, Guid productUnitId, decimal conversionFactor, string? barcode, CancellationToken ct = default)
    {
        InputGuards.RequirePositiveUnits(conversionFactor, "معامل التحويل");

        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        var unit = product.Units.FirstOrDefault(u => u.Id == productUnitId)
            ?? throw new DomainException("الوحدة لا تنتمي للصنف.");
        if (unit.UnitId == product.BaseUnitId && conversionFactor != 1m)
            throw new DomainException("وحدة الأساس معاملها 1 دائما.");

        if (!string.IsNullOrWhiteSpace(barcode))
        {
            var trimmed = barcode.Trim();
            var holderUnit = await catalog.FindProductUnitByBarcodeAsync(trimmed, ct);
            if (holderUnit is not null && holderUnit.Id != productUnitId)
                throw new DomainException("الباركود ده مستخدم لوحدة تانية.");
            var holderProduct = await catalog.FindProductByBarcodeAsync(trimmed, ct);
            if (holderProduct is not null && holderProduct.Id != productId)
                throw new DomainException("الباركود ده مستخدم لصنف تاني.");
        }

        unit.SetConversionFactor(Quantity.FromUnits(conversionFactor));
        unit.SetBarcode(barcode);
        await uow.SaveChangesAsync(ct);
    }

    public enum ProductUnitRemoveResult { Deleted, Archived }

    /// <summary>
    /// PO-46 delete rules: the base unit is never removed; a unit used in any document is
    /// archived (hidden from entry, kept in history, GEN-02); an unused unit is deleted with
    /// its price rows (prices are not documents).
    /// </summary>
    public async Task<ProductUnitRemoveResult> RemoveProductUnitAsync(
        Guid productId, Guid productUnitId, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        var unit = product.Units.FirstOrDefault(u => u.Id == productUnitId)
            ?? throw new DomainException("الوحدة لا تنتمي للصنف.");
        if (unit.UnitId == product.BaseUnitId)
            throw new DomainException("وحدة الأساس لا تحذف ولا تتأرشف.");

        if (await catalog.IsProductUnitUsedAsync(productUnitId, ct))
        {
            unit.Archive();
            await uow.SaveChangesAsync(ct);
            return ProductUnitRemoveResult.Archived;
        }

        await catalog.DeletePricesForProductUnitAsync(productUnitId, ct);
        product.RemoveUnit(unit);
        await uow.SaveChangesAsync(ct);
        return ProductUnitRemoveResult.Deleted;
    }

    /// <summary>One sellable unit inside the atomic create call. The first entry is the base unit (factor forced to 1).</summary>
    public sealed record ProductUnitInput(Guid UnitId, decimal ConversionFactor, string? Barcode = null);

    // ---- Named sale prices per price list per unit (item card, D-08) ----

    /// <summary>One price cell of the item card: unit x price list, with names resolved.</summary>
    public sealed record ProductUnitPriceRow(
        Guid ProductUnitId, string UnitName, bool IsBase,
        Guid PriceListId, string PriceListName, decimal SalePrice);

    /// <summary>One price to set in SetProductPricesAsync; a null SalePrice removes that cell's price row.</summary>
    public sealed record SetProductPriceInput(Guid ProductUnitId, Guid PriceListId, decimal? SalePrice);

    /// <summary>Every named sale price of a product (all units x all price lists that have a row).</summary>
    public async Task<IReadOnlyList<ProductUnitPriceRow>> GetProductPricesAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        var unitNames = (await catalog.ListUnitsAsync(ct)).ToDictionary(u => u.Id, u => u.Name);
        var listNames = (await catalog.ListPriceListsAsync(ct)).ToDictionary(l => l.Id, l => l.Name);
        return (await catalog.ListPricesForProductAsync(productId, ct))
            .Select(p =>
            {
                var unit = product.Units.First(u => u.Id == p.ProductUnitId);
                return new ProductUnitPriceRow(
                    p.ProductUnitId,
                    unitNames.TryGetValue(unit.UnitId, out var un) ? un : string.Empty,
                    unit.UnitId == product.BaseUnitId,
                    p.PriceListId,
                    listNames.TryGetValue(p.PriceListId, out var ln) ? ln : string.Empty,
                    p.SalePrice.ToPounds());
            })
            .OrderBy(r => r.IsBase ? 0 : 1).ThenBy(r => r.UnitName).ThenBy(r => r.PriceListName)
            .ToList();
    }

    /// <summary>
    /// Sets a product's named sale prices in one call: each input upserts the (unit, list) cell,
    /// a null SalePrice removes that cell's row. Everything validates BEFORE any write; one save.
    /// </summary>
    public async Task SetProductPricesAsync(
        Guid productId, IReadOnlyList<SetProductPriceInput> prices, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        foreach (var input in prices)
        {
            if (product.Units.All(u => u.Id != input.ProductUnitId))
                throw new DomainException("الوحدة لا تنتمي للصنف.");
            _ = await catalog.GetPriceListAsync(input.PriceListId, ct)
                ?? throw new DomainException("قائمة الأسعار غير موجودة.");
            if (input.SalePrice is not null)
                InputGuards.RequireNonNegativePounds(input.SalePrice.Value, "سعر البيع");
        }

        var existing = (await catalog.ListPricesForProductAsync(productId, ct))
            .ToDictionary(p => (p.ProductUnitId, p.PriceListId));
        foreach (var input in prices)
        {
            if (input.SalePrice is null)
            {
                if (existing.TryGetValue((input.ProductUnitId, input.PriceListId), out var row))
                    catalog.RemovePrice(row);
                continue;
            }
            var price = Money.FromPounds(input.SalePrice.Value);
            if (existing.TryGetValue((input.ProductUnitId, input.PriceListId), out var current))
                current.UpdatePrice(price);
            else
                await catalog.AddPriceAsync(new ProductUnitPrice(input.ProductUnitId, input.PriceListId, price), ct);
        }
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// DEF-103: atomic product creation - name, optional code (auto-generated when null), barcode, OEM and aliases,
    /// units with factors, min stock and the default-list sale price, all committed in one unit of work.
    /// Validation happens before anything is added; a failure (validation or save-time, e.g. duplicate barcode)
    /// leaves nothing behind.
    /// </summary>
    public async Task<Guid> CreateProductAsync(
        string name, string? code, string? barcode, string? oem,
        IReadOnlyList<string> aliases, IReadOnlyList<ProductUnitInput> units,
        decimal? minStock, decimal? salePrice,
        CancellationToken ct = default,
        /// <summary>Optional default/last purchase cost in pounds (base unit). Placed after ct so existing callers keep compiling.</summary>
        decimal? purchaseCost = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("اسم الصنف مطلوب");
        if (units.Count == 0)
            throw new DomainException("الصنف يحتاج وحدة واحدة على الأقل");

        code = string.IsNullOrWhiteSpace(code) ? await NextProductCodeAsync(ct) : code.Trim();
        if (await catalog.ProductCodeExistsAsync(code, ct))
            throw new DomainException("يوجد صنف آخر بنفس الكود");
        if (!string.IsNullOrWhiteSpace(barcode)
            && await catalog.FindProductByBarcodeAsync(barcode.Trim(), ct) is not null)
            throw new DomainException("هذا الباركود مستخدم لصنف آخر");

        var baseUnitId = units[0].UnitId;
        _ = await catalog.GetUnitAsync(baseUnitId, ct)
            ?? throw new DomainException("الوحدة الأساسية غير موجودة");
        foreach (var extra in units.Skip(1))
        {
            _ = await catalog.GetUnitAsync(extra.UnitId, ct)
                ?? throw new DomainException("الوحدة غير موجودة");
            if (extra.ConversionFactor <= 0)
                throw new DomainException("معامل التحويل يجب أن يكون أكبر من صفر");
        }

        Guid? defaultPriceListId = null;
        if (salePrice is not null)
        {
            defaultPriceListId = (await catalog.ListPriceListsAsync(ct)).FirstOrDefault(l => l.IsDefault)?.Id
                ?? throw new DomainException("لا توجد قائمة أسعار افتراضية لحفظ سعر البيع");
        }

        var product = new Product(code, name, baseUnitId, barcode, categoryId: null, tracksExpiry: false);
        foreach (var extra in units.Skip(1))
            product.AddUnit(extra.UnitId, Quantity.FromUnits(extra.ConversionFactor), extra.Barcode);
        product.SetMinStock(minStock is null ? null : Quantity.FromUnits(minStock.Value));
        if (purchaseCost is not null)
            product.SetDefaultPurchaseCost(
                InputGuards.RequireNonNegativePounds(purchaseCost.Value, "تكلفة الشراء"));
        await catalog.AddProductAsync(product, ct);

        var baseProductUnitId = product.Units.First(u => u.UnitId == baseUnitId).Id;
        if (salePrice is not null)
            await catalog.AddPriceAsync(
                new ProductUnitPrice(baseProductUnitId, defaultPriceListId!.Value, Money.FromPounds(salePrice.Value)), ct);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in AliasesWithOem(aliases, oem))
            if (seen.Add(raw))
                await catalog.AddAliasAsync(new ProductAlias(product.Id, raw), ct);

        await uow.SaveChangesAsync(ct);
        return product.Id;
    }

    /// <summary>Duplicate-name lookup: exact match after Arabic normalization (tolerant search is a separate path).</summary>
    public async Task<IReadOnlyList<Product>> FindProductsByNameAsync(string name, CancellationToken ct = default)
    {
        var needle = ArabicNormalizer.Normalize(name);
        if (needle.Length == 0) return Array.Empty<Product>();
        var all = await catalog.ListProductsAsync(ct);
        return all.Where(p => ArabicNormalizer.Normalize(p.Name) == needle).ToList();
    }

    /// <summary>Updates fields, the default-list sale price of the base unit, and replaces the alias set (OEM included).</summary>
    public async Task UpdateProductAsync(
        Guid productId, string name, string? barcode, string? oem,
        IReadOnlyList<string> aliases, decimal? minStock, decimal? salePrice,
        CancellationToken ct = default,
        /// <summary>Optional default/last purchase cost in pounds (base unit); null leaves the stored cost untouched. Placed after ct so existing callers keep compiling.</summary>
        decimal? purchaseCost = null,
        /// <summary>True clears the stored purchase cost. Refused together with a purchaseCost value.</summary>
        bool clearPurchaseCost = false)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود");
        if (!string.IsNullOrWhiteSpace(barcode))
        {
            var holder = await catalog.FindProductByBarcodeAsync(barcode.Trim(), ct);
            if (holder is not null && holder.Id != productId)
                throw new DomainException("هذا الباركود مستخدم لصنف آخر");
        }
        product.UpdateDetails(name, barcode, product.CategoryId);
        product.SetMinStock(minStock is null ? null : Quantity.FromUnits(minStock.Value));
        if (clearPurchaseCost && purchaseCost is not null)
            throw new DomainException("حدد تكلفة شراء أو امسحها، مش الاتنين مع بعض.");
        if (clearPurchaseCost)
            product.SetDefaultPurchaseCost(null);
        else if (purchaseCost is not null)
            product.SetDefaultPurchaseCost(
                InputGuards.RequireNonNegativePounds(purchaseCost.Value, "تكلفة الشراء"));

        if (salePrice is not null)
        {
            var defaultListId = (await catalog.ListPriceListsAsync(ct)).FirstOrDefault(l => l.IsDefault)?.Id
                ?? throw new DomainException("لا توجد قائمة أسعار افتراضية لحفظ سعر البيع");
            var baseUnit = product.Units.First(u => u.UnitId == product.BaseUnitId);
            var existing = await catalog.GetPriceAsync(baseUnit.Id, defaultListId, ct);
            if (existing is null)
                await catalog.AddPriceAsync(new ProductUnitPrice(baseUnit.Id, defaultListId, Money.FromPounds(salePrice.Value)), ct);
            else
                existing.UpdatePrice(Money.FromPounds(salePrice.Value));
        }

        await catalog.DeleteAliasesAsync(productId, ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in AliasesWithOem(aliases, oem))
            if (seen.Add(raw))
                await catalog.AddAliasAsync(new ProductAlias(productId, raw), ct);

        await uow.SaveChangesAsync(ct);
    }

    /// <summary>Archives a product: hidden from search and sales, kept in history.</summary>
    public async Task ArchiveProductAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود");
        product.Deactivate();
        await uow.SaveChangesAsync(ct);
    }

    public async Task UnarchiveProductAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await catalog.GetProductWithUnitsAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود");
        product.Activate();
        await uow.SaveChangesAsync(ct);
    }

    private static IEnumerable<string> AliasesWithOem(IReadOnlyList<string> aliases, string? oem)
    {
        foreach (var alias in aliases)
            if (!string.IsNullOrWhiteSpace(alias)) yield return alias.Trim();
        if (!string.IsNullOrWhiteSpace(oem)) yield return oem.Trim();
    }

    private async Task<string> NextProductCodeAsync(CancellationToken ct)
    {
        var all = await catalog.ListProductsAsync(ct);
        var next = all.Count + 1;
        string code;
        do { code = $"P-{next++:D4}"; }
        while (await catalog.ProductCodeExistsAsync(code, ct));
        return code;
    }

    public async Task<Guid> CreatePriceListAsync(string name, bool isDefault = false, CancellationToken ct = default)
    {
        var list = new PriceList(name, isDefault);
        await catalog.AddPriceListAsync(list, ct);
        await uow.SaveChangesAsync(ct);
        return list.Id;
    }

    public async Task SetProductUnitPriceAsync(
        Guid productUnitId, Guid priceListId, decimal salePrice, CancellationToken ct = default)
    {
        var existing = await catalog.GetPriceAsync(productUnitId, priceListId, ct);
        if (existing is null)
            await catalog.AddPriceAsync(
                new ProductUnitPrice(productUnitId, priceListId, Money.FromPounds(salePrice)), ct);
        else
            existing.UpdatePrice(Money.FromPounds(salePrice));

        await uow.SaveChangesAsync(ct);
    }

    public async Task<Guid> CreatePartyAsync(
        string code, string name, PartyType type,
        string? phone = null, string? address = null,
        decimal? creditLimit = null, Guid? defaultPriceListId = null,
        CancellationToken ct = default)
    {
        var partyName = InputGuards.RequireName(name, "اسم الطرف");
        code = InputGuards.RequireName(code, "كود الطرف", InputGuards.MaxCodeLength);
        if (creditLimit is < 0)
            throw new DomainException("حد الائتمان لا ينفع يكون بالسالب.");

        if (await catalog.PartyCodeExistsAsync(code, ct))
            throw new DomainException($"كود الطرف موجود قبل كده: {code}");

        var party = new Party(
            code, partyName, type, phone, address,
            creditLimit is null ? null : Money.FromPounds(creditLimit.Value),
            defaultPriceListId);

        await catalog.AddPartyAsync(party, ct);
        await uow.SaveChangesAsync(ct);
        return party.Id;
    }

    /// <summary>عرض name used for the walk-in cash customer (SAL-15, T-SAL-01b).</summary>
    public const string CashCustomerName = "عميل نقدي";

    /// <summary>
    /// SAL-15: quick sale defaults to the walk-in cash customer. Returns the existing
    /// one (the seeder creates it as C-000) or creates it on first use.
    /// </summary>
    /// <summary>
    /// Edit a party's details. The default cash customer's NAME never changes: SAL-15 finds it by name.
    /// </summary>
    public async Task UpdatePartyAsync(
        Guid partyId, string name, PartyType type, string? phone, string? address,
        decimal? creditLimitPounds, Guid? defaultPriceListId, CancellationToken ct = default)
    {
        InputGuards.RequireName(name, "اسم الطرف");
        if (creditLimitPounds is not null)
            InputGuards.RequireNonNegativePounds(creditLimitPounds.Value, "حد الائتمان");

        var party = await catalog.GetPartyAsync(partyId, ct)
            ?? throw new DomainException("الطرف غير موجود.");
        if (party.Type == PartyType.Customer && party.Name == CashCustomerName && name.Trim() != CashCustomerName)
            throw new DomainException("عميل النقدي الافتراضي لا يتغير اسمه.");

        party.UpdateDetails(name, type, phone, address,
            creditLimitPounds is null ? null : Money.FromPounds(creditLimitPounds.Value), defaultPriceListId);
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Search-box suggestions: active parties of the wanted kind whose name or code contains the
    /// text (case-insensitive); names that START with the text come first. Empty text lists the
    /// first <paramref name="take"/> by name. Suppliers = Supplier or Both; customers = Customer or Both.
    /// </summary>
    public async Task<IReadOnlyList<PartySuggestion>> SearchPartiesAsync(
        string? text, bool suppliers, int take = 10, CancellationToken ct = default)
    {
        var q = (text ?? string.Empty).Trim();
        var all = await catalog.ListPartiesAsync(ct);
        return all
            .Where(p => p.IsActive && (p.Type == PartyType.Both
                || p.Type == (suppliers ? PartyType.Supplier : PartyType.Customer)))
            .Where(p => q.Length == 0
                || p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || p.Code.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.Name, StringComparer.CurrentCulture)
            .Take(Math.Max(1, take))
            .Select(p => new PartySuggestion(p.Id, p.Code, p.Name, p.Phone))
            .ToList();
    }

    public async Task<Guid> GetOrCreateCashCustomerAsync(CancellationToken ct = default)
    {
        var parties = await catalog.ListPartiesAsync(ct);
        var existing = parties.FirstOrDefault(p => p.Type == PartyType.Customer && p.Name == CashCustomerName);
        if (existing is not null)
            return existing.Id;

        var code = await catalog.PartyCodeExistsAsync("C-000", ct) ? "C-CASH" : "C-000";
        return await CreatePartyAsync(code, CashCustomerName, PartyType.Customer, ct: ct);
    }

    public async Task AddPartyOpeningBalanceAsync(
        Guid partyId, decimal amount, BalanceSide side, DateOnly date, CancellationToken ct = default)
    {
        _ = await catalog.GetPartyAsync(partyId, ct)
            ?? throw new DomainException("Party not found.");

        await catalog.AddOpeningBalanceAsync(
            new PartyOpeningBalance(partyId, Money.FromPounds(amount), side, date), ct);
        await uow.SaveChangesAsync(ct);
    }

    public async Task<Guid> CreatePaymentMethodAsync(string name, bool isCash = true, CancellationToken ct = default)
    {
        var trimmed = InputGuards.RequireName(name, "اسم طريقة الدفع");
        if ((await catalog.ListPaymentMethodsAsync(ct)).Any(m => m.Name == trimmed))
            throw new DomainException($"في طريقة دفع بنفس الاسم موجودة: {trimmed}");
        var method = new PaymentMethod(trimmed, isCash);
        await catalog.AddPaymentMethodAsync(method, ct);
        await uow.SaveChangesAsync(ct);
        return method.Id;
    }

    /// <summary>
    /// 11.4: deactivating a payment method hides it from the lists a new voucher picks from and leaves every
    /// existing voucher and its history untouched. It is never a delete. One refusal only: the last active
    /// method, because then no voucher could be recorded at all. A shop with no cash method is allowed - its
    /// drawer total is honestly zero.
    /// </summary>
    public async Task SetPaymentMethodActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        var method = await catalog.GetPaymentMethodAsync(id, ct)
            ?? throw new DomainException("طريقة الدفع غير موجودة.");
        var others = (await catalog.ListPaymentMethodsAsync(ct)).Where(m => m.Id != id && m.IsActive).ToList();
        if (!active)
        {
            if (others.Count == 0)
                throw new DomainException($"مينفعش توقف «{method.Name}»: دي آخر طريقة دفع شغالة، ومش هتقدر تسجل أي سند بعدها.");
        }
        if (method.IsActive == active) return;
        if (active) method.Activate(); else method.Deactivate();
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>INV-09: set or clear a product's minimum stock (null clears).</summary>
    public async Task SetProductMinStockAsync(Guid productId, decimal? min, CancellationToken ct = default)
    {
        var product = await catalog.GetProductAsync(productId, ct)
            ?? throw new DomainException("الصنف غير موجود.");
        product.SetMinStock(min is null ? null : Quantity.FromUnits(min.Value));
        await uow.SaveChangesAsync(ct);
    }

    public async Task<Guid> CreateWarehouseAsync(string name, CancellationToken ct = default)
    {
        var trimmed = InputGuards.RequireName(name, "اسم المخزن");
        if ((await catalog.ListWarehousesAsync(ct)).Any(w => w.Name == trimmed))
            throw new DomainException($"في مخزن بنفس الاسم موجود: {trimmed}");
        var isFirst = (await catalog.ListWarehousesAsync(ct)).Count == 0;
        var warehouse = new Warehouse(trimmed);
        if (isFirst) warehouse.MarkMain();   // PO-65: explicit rule at creation, only for the very first warehouse
        await catalog.AddWarehouseAsync(warehouse, ct);
        try { await uow.SaveChangesAsync(ct); }
        catch (Exception) when (isFirst && !ct.IsCancellationRequested)
        {
            // Two sessions both saw "no warehouse" and both tried to create the main. The unique index let one win.
            catalog.DiscardWarehouse(warehouse);
            if ((await catalog.ListWarehousesAsync(ct)).Any(w => w.IsMain))
                throw new DomainException("اتعمل مخزن رئيسي في نفس اللحظة من شاشة تانية. راجع قايمة المخازن وأضف المخزن ده تاني لو لسه محتاجه.");
            throw;
        }
        return warehouse.Id;
    }

    /// <summary>PO-65: the explicitly marked main warehouse, or null when none is set. Never inferred from name or age.</summary>
    public async Task<Guid?> GetMainWarehouseIdAsync(CancellationToken ct = default) =>
        (await catalog.ListWarehousesAsync(ct)).FirstOrDefault(w => w.IsMain)?.Id;

    /// <summary>PO-65: make one warehouse main and clear any previous main in ONE transaction. A failure keeps the previous main
    /// (no lost main). The database also enforces at most one.</summary>
    public async Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default)
    {
        var all = await catalog.ListWarehousesAsync(ct);
        var target = all.FirstOrDefault(w => w.Id == warehouseId) ?? throw new DomainException("المخزن غير موجود.");
        if (!target.IsActive) throw new DomainException($"المخزن «{target.Name}» موقوف. فعّله الأول وبعدين عيّنه رئيسي.");
        if (target.IsMain) return;
        await catalog.SetMainWarehouseAsync(warehouseId, ct);   // atomic: a failure keeps the previous main
    }
}
