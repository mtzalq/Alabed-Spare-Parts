using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Expenses;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Pricing;
using Alabed.Domain.Entities.Settings;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Warehouses;


namespace Alabed.Infrastructure.Persistence;

/// <summary>
/// Demo trial dataset (seed design v4, PO-24/44/45): the synthetic sample item names with
/// deterministic INVENTED prices/costs/stock (seeded RNG, plausible ranges, integer
/// piastres/thousandths per PO-26), all clearly trial data. Documents are posted through
/// the real Application services so every invariant (stock never negative, paid <= total,
/// computed == stored) holds by construction. Dates are fixed offsets from the
/// first-launch day (DEF-58). Never seeds into a non-empty database.
/// </summary>
public static class AlabedDbSeeder
{
    private sealed class SeedClock(DateTime now) : ISystemClock
    {
        public DateTime UtcNow => now;
        public DateOnly Today => DateOnly.FromDateTime(now);
    }

    public const string TrialModeKey = "TrialMode";
    public const string SeedMarkerKey = "TrialSeedVersion";
    private const string SeedMarkerValue = "v1";

    /// <summary>Marks that the starter rows (below) were ensured once, so later deletions are respected.</summary>
    public const string StarterMarkerKey = "StarterSeedVersion";

    /// <summary>
    /// Starter rows for a FRESH real/owner database (no demo data): the "نقدي" payment
    /// method, the four EXP-01 expense categories (إيجار، كهرباء، نقل، رواتب), the walk-in
    /// cash customer, and the main warehouse when inventory tracking is on. Idempotent by
    /// name; runs once per database (starter marker), so rows the owner later deletes stay
    /// deleted. Demo data lives in SeedTrialAsync and is seeded in training mode only.
    /// </summary>
    public static async Task SeedStarterAsync(AlabedDbContext db, CancellationToken ct = default)
    {
        if (await db.AppSettings.AnyAsync(s => s.Key == StarterMarkerKey, ct))
            return;

        if (!await db.PaymentMethods.AnyAsync(m => m.Name == "نقدي", ct))
            db.PaymentMethods.Add(new PaymentMethod("نقدي", isCash: true));

        foreach (var name in new[] { "إيجار", "كهرباء", "نقل", "رواتب" })
            if (!await db.ExpenseCategories.AnyAsync(c => c.Name == name, ct))
                db.ExpenseCategories.Add(new ExpenseCategory(name));

        if (!await db.Parties.AnyAsync(p => p.Type == PartyType.Customer && p.Name == CatalogService.CashCustomerName, ct))
        {
            var code = await db.Parties.AnyAsync(p => p.Code == "C-000", ct) ? "C-CASH" : "C-000";
            db.Parties.Add(new Party(code, CatalogService.CashCustomerName, PartyType.Customer));
        }

        var tracking = await db.AppSettings
            .Where(s => s.Key == AppSetting.TrackInventoryKey)
            .Select(s => s.Value).FirstOrDefaultAsync(ct) == "true";
        if (tracking && !await db.Warehouses.AnyAsync(ct))
        {
            var starter = new Warehouse("المخزن الرئيسي");
            starter.MarkMain();   // PO-65: first warehouse is main by explicit rule
            db.Warehouses.Add(starter);
        }

        db.AppSettings.Add(new AppSetting(StarterMarkerKey, "v1"));
        await db.SaveChangesAsync(ct);
    }

    public static async Task<bool> IsSeededAsync(AlabedDbContext db, CancellationToken ct = default) =>
        await db.AppSettings.AnyAsync(s => s.Key == SeedMarkerKey, ct);

    /// <summary>Seeds the trial dataset. Returns false without touching anything when the DB was already seeded, or when warehouses exist but none is an active main.</summary>
    public static async Task<bool> SeedTrialAsync(
        AlabedDbContext db, IReadOnlyList<string> itemNames, DateOnly firstLaunchDay, CancellationToken ct = default)
    {
        if (await IsSeededAsync(db, ct) || await db.Products.AnyAsync(ct))
            return false;

        // PO-65: trial documents need a warehouse. Use the explicit main; with no warehouse at all one is created (and is main by rule).
        // Existing warehouses with no main: never guess and never add a warehouse just to have a default, so nothing is seeded.
        var warehouseCount = await db.Warehouses.CountAsync(ct);
        if (warehouseCount > 0 && !await db.Warehouses.AnyAsync(w => w.IsMain && w.IsActive, ct))
            return false;

        // MD-08/PO-45: seed from the merged import (verbatim duplicates collapsed), never raw rows.
        var mergedNames = ItemImporter.Import(itemNames).Items.Select(i => i.Name).ToList();

        var clock = new SeedClock(firstLaunchDay.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc));
        ICatalogRepository catalog = new CatalogRepository(db);
        IStockRepository stock = new StockRepository(db);
        ISettingsRepository settingsRepo = new SettingsRepository(db);
        IDocumentSequenceRepository sequences = new DocumentSequenceRepository(db);
        ISalesInvoiceRepository sales = new SalesInvoiceRepository(db);
        IPurchaseInvoiceRepository purchases = new PurchaseInvoiceRepository(db);
        IPartyPaymentRepository payments = new PartyPaymentRepository(db);
        IUnitOfWork uow = new UnitOfWork(db);

        var catalogSvc = new CatalogService(catalog, uow);
        var settings = new SettingsService(settingsRepo, uow);
        var salesSvc = new SalesInvoiceService(sales, purchases, catalog, stock, sequences, payments, settingsRepo, uow, clock);
        var purchaseSvc = new PurchaseInvoiceService(purchases, catalog, stock, sequences, settingsRepo, uow, clock);
        var paymentSvc = new PaymentService(payments, sales, purchases, sequences, uow, clock);

        await settings.SetTrackInventoryAsync(true, ct);
        await settings.SetCostingMethodAsync(CostingMethod.WeightedAverage, ct);
        await settingsRepo.SetAsync(new AppSetting(TrialModeKey, "true"), ct);
        await settingsRepo.SetAsync(new AppSetting(SeedMarkerKey, SeedMarkerValue), ct);
        await uow.SaveChangesAsync(ct);

        // Spare-parts template (MD-09/PO-44): piece/box/carton, no expiry anywhere.
        var pieceId = await catalogSvc.CreateUnitAsync("قطعة", ct);
        var boxId = await catalogSvc.CreateUnitAsync("علبة", ct);
        var cartonId = await catalogSvc.CreateUnitAsync("كرتونة", ct);

        var categoryIds = new List<Guid>();
        foreach (var name in new[] { "بلي ورولمان", "فلاتر وزيوت", "كهرباء وبطاريات", "قطع هيكل", "إطارات وجنوط" })
            categoryIds.Add(await catalogSvc.CreateCategoryAsync(name, null, ct));

        var priceListId = await catalogSvc.CreatePriceListAsync("الافتراضية", isDefault: true, ct);
        // Reuse starter rows when they already exist (training mode starts from the starter set).
        var warehouseId = await db.Warehouses.Where(w => w.IsMain && w.IsActive).Select(w => w.Id).FirstOrDefaultAsync(ct);   // the explicit main, never "first"
        if (warehouseId == Guid.Empty && warehouseCount == 0)
            warehouseId = await catalogSvc.CreateWarehouseAsync("المخزن الرئيسي", ct);
        var cashMethodId = await db.PaymentMethods.Where(m => m.Name == "نقدي").Select(m => m.Id).FirstOrDefaultAsync(ct);
        if (cashMethodId == Guid.Empty)
            cashMethodId = await catalogSvc.CreatePaymentMethodAsync("نقدي", isCash: true, ct: ct);
        if (!await db.PaymentMethods.AnyAsync(m => m.Name == "تحويل بنكي", ct))
            _ = await catalogSvc.CreatePaymentMethodAsync("تحويل بنكي", isCash: false, ct: ct);

        var cashCustomerId = await db.Parties
            .Where(p => p.Type == PartyType.Customer && p.Name == CatalogService.CashCustomerName)
            .Select(p => p.Id).FirstOrDefaultAsync(ct);
        if (cashCustomerId == Guid.Empty)
            cashCustomerId = await catalogSvc.CreatePartyAsync("C-000", CatalogService.CashCustomerName, PartyType.Customer, ct: ct);
        var customerIds = new List<Guid>();
        foreach (var name in new[] { "ورشة النور", "مركز الصفا للصيانة", "ورشة أبو كريم", "موتورز المدينة", "ورشة السلام", "الإخلاص لقطع الغيار", "ورشة الحبيب" })
            customerIds.Add(await catalogSvc.CreatePartyAsync($"C-{customerIds.Count + 1:000}", name, PartyType.Customer, ct: ct));
        var supplierIds = new List<Guid>();
        foreach (var name in new[] { "شركة الجملة للقطع", "مؤسسة الاستيراد الحديث", "تاجر قطع الغيار المتحدة", "مخزن العاصمة", "الشركة الأهلية للموتوسيكلات" })
            supplierIds.Add(await catalogSvc.CreatePartyAsync($"S-{supplierIds.Count + 1:000}", name, PartyType.Supplier, ct: ct));

        var rng = new Random(1984); // fixed seed: reproducible demo data (seed design v4 mode B)

        var products = new List<(Guid Id, Guid UnitId, long CostPiastres, long PricePiastres)>();
        var onHand = new Dictionary<Guid, long>(); // base-unit thousandths
        var seq = 0;
        foreach (var rawName in mergedNames)
        {
            var name = rawName.Trim();
            if (name.Length == 0)
                continue;

            seq++;
            // Batched create (reviewer #22): build the entity graph in memory and add it
            // directly - no per-item duplicate checks, unit reloads or SaveChanges. The
            // seeder owns its codes, so the checks CreateProductAsync does cannot fire here.
            var product = new Alabed.Domain.Entities.Products.Product(
                $"P-{seq:0000}", name, pieceId, categoryId: categoryIds[seq % categoryIds.Count]);
            product.AddUnit(boxId, Quantity.FromUnits(12m));
            var productId = product.Id;
            var unitId = product.Units.Single(u => u.UnitId == pieceId).Id;
            await catalog.AddProductAsync(product, ct);

            var cost = (rng.Next(5, 501)) * 100L;                    // 5.00 - 500.00 EGP, integer piastres
            var price = cost * (115 + rng.Next(0, 26)) / 100;        // margin 15-40%, exact piastres
            await catalog.AddPriceAsync(new ProductUnitPrice(unitId, priceListId, Money.FromPiastres(price)), ct);

            var pieces = rng.Next(3, 51);
            await stock.AddMovementAsync(new StockMovement(
                productId, warehouseId, null, Quantity.FromUnits(pieces), Money.FromPiastres(cost),
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, productId,
                firstLaunchDay.AddDays(-30).ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc), clock.UtcNow), ct);

            products.Add((productId, unitId, cost, price));
            onHand[productId] = pieces * 1000L;
        }
        await uow.SaveChangesAsync(ct);

        // ~12 purchases spread over the last 25 days, posted through the real service.
        for (var i = 0; i < 12; i++)
        {
            var lines = new List<InvoiceLineInput>();
            for (var l = 0; l < 1 + rng.Next(3); l++)
            {
                var p = products[rng.Next(products.Count)];
                var qty = 5 + rng.Next(20);
                lines.Add(new InvoiceLineInput(p.Id, p.UnitId, qty, p.CostPiastres / 100m));
                onHand[p.Id] += qty * 1000L;
            }

            var draft = await purchaseSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                firstLaunchDay.AddDays(-25 + i * 2), supplierIds[i % supplierIds.Count], null, warehouseId, null, null, lines), ct);
            await purchaseSvc.PostAsync(draft, ct);
        }

        // ~25 sales over the last 29 days: credit, full cash, partial; 2 drafts; 1 voided WITH reason.
        var creditInvoices = new List<(Guid Id, Guid CustomerId, decimal Total)>();
        Guid? voidCandidate = null;
        for (var i = 0; i < 27; i++)
        {
            var lines = new List<InvoiceLineInput>();
            for (var l = 0; l < 1 + rng.Next(3); l++)
            {
                var p = products[rng.Next(products.Count)];
                var qty = 1 + rng.Next(3);
                if (onHand[p.Id] < qty * 1000L)
                    continue; // seed invariant: stock never negative
                lines.Add(new InvoiceLineInput(p.Id, p.UnitId, qty, p.PricePiastres / 100m));
                onHand[p.Id] -= qty * 1000L;
            }
            if (lines.Count == 0)
                continue;

            var isCash = i % 3 == 0;
            var customerId = isCash ? cashCustomerId : customerIds[i % customerIds.Count];
            var draftId = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                firstLaunchDay.AddDays(-29 + i), customerId, null, warehouseId, null, null, lines), ct);

            if (i >= 25)
                continue; // the last two stay drafts (T-MIG-01b variety)

            if (isCash)
            {
                await salesSvc.PostAsync(draftId, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: cashMethodId), ct);
            }
            else
            {
                var result = await salesSvc.PostAsync(draftId, new PostSalesOptions(), ct);
                var posted = await sales.GetWithLinesAsync(draftId, ct);
                creditInvoices.Add((draftId, customerId, posted!.Total.ToPounds()));
                if (i == 7)
                    voidCandidate = draftId;
            }
        }

        // ~15 partial payments against credit invoices.
        for (var i = 0; i < Math.Min(15, creditInvoices.Count); i++)
        {
            var (id, customerId, total) = creditInvoices[i];
            var part = Math.Round(total / 2m, 2);
            if (part <= 0)
                continue;
            await paymentSvc.CreateAsync(firstLaunchDay.AddDays(-20 + i), customerId,
                PaymentDirection.Receipt, part, cashMethodId,
                [new AllocationInput(DocumentKind.SalesInvoice, id, part)], ct: ct);
        }

        // One voided sale WITH written reason, atomically with its payment (GEN-10/T-SAL-41a shape).
        if (voidCandidate is not null)
            await salesSvc.VoidInvoiceWithPaymentsAsync(voidCandidate.Value, "إلغاء تجريبي - فاتورة بالخطأ", ct);

        return true;
    }
}
