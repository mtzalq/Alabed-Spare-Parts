using Microsoft.EntityFrameworkCore;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Expenses;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Pricing;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Settings;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Treasury;
using Alabed.Domain.Entities.Units;
using Alabed.Domain.Entities.Warehouses;

namespace Alabed.Infrastructure.Persistence;

public class SystemClock : ISystemClock
{
    public DateTime UtcNow => DateTime.UtcNow;
    /// <summary>Legacy UTC date only. Never a business-day default.</summary>
    [Obsolete("UTC date only. Use BusinessDateService.TodayAsync.")]
    public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
}

public class UnitOfWork(AlabedDbContext context) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken ct = default) =>
        context.SaveChangesAsync(ct);
}

public class CatalogRepository(AlabedDbContext context) : ICatalogRepository
{
    public Task<Unit?> GetUnitAsync(Guid id, CancellationToken ct = default) =>
        context.Units.FirstOrDefaultAsync(u => u.Id == id, ct);
    public async Task<IReadOnlyList<Unit>> ListUnitsAsync(CancellationToken ct = default) =>
        await context.Units.OrderBy(u => u.Name).ToListAsync(ct);
    public async Task AddUnitAsync(Unit unit, CancellationToken ct = default) =>
        await context.Units.AddAsync(unit, ct);

    public Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken ct = default) =>
        context.ProductCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
    public async Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken ct = default) =>
        await context.ProductCategories.OrderBy(c => c.Name).ToListAsync(ct);
    public async Task AddCategoryAsync(ProductCategory category, CancellationToken ct = default) =>
        await context.ProductCategories.AddAsync(category, ct);

    public Task<Product?> GetProductAsync(Guid id, CancellationToken ct = default) =>
        context.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
    public Task<Product?> GetProductWithUnitsAsync(Guid id, CancellationToken ct = default) =>
        context.Products.Include(p => p.Units).FirstOrDefaultAsync(p => p.Id == id, ct);
    public async Task<IReadOnlyList<Product>> ListProductsAsync(CancellationToken ct = default) =>
        await context.Products.OrderBy(p => p.Name).ToListAsync(ct);
    public async Task AddProductAsync(Product product, CancellationToken ct = default) =>
        await context.Products.AddAsync(product, ct);
    public Task<bool> ProductCodeExistsAsync(string code, CancellationToken ct = default) =>
        context.Products.AnyAsync(p => p.Code == code, ct);

    public async Task<IReadOnlyList<Product>> SearchProductsAsync(string query, int take = 20, CancellationToken ct = default)
    {
        var products = await context.Products.Where(p => p.IsActive).ToListAsync(ct);
        var aliases = await context.ProductAliases.ToListAsync(ct);

        // One index entry per searchable string, mapped back to its product.
        var entries = new List<(Guid ProductId, string Text)>(products.Count + aliases.Count);
        entries.AddRange(products.Select(p => (p.Id, p.Name)));
        entries.AddRange(aliases.Select(a => (a.ProductId, a.Alias)));

        var index = new ArabicSearchIndex(entries.Select(e => e.Text));
        var matchedTexts = index.Search(query, take: int.MaxValue);
        if (matchedTexts.Count == 0)
            return [];

        var matchedSet = new HashSet<string>(matchedTexts, StringComparer.Ordinal);
        var rankedIds = entries
            .Where(e => matchedSet.Contains(e.Text))
            .Select(e => e.ProductId)
            .Distinct()
            .ToList();
        var byId = products.ToDictionary(p => p.Id);
        return rankedIds.Where(byId.ContainsKey).Select(id => byId[id]).Take(take).ToList();
    }

    public async Task AddAliasAsync(ProductAlias alias, CancellationToken ct = default) =>
        await context.ProductAliases.AddAsync(alias, ct);

    public async Task DeleteAliasesAsync(Guid productId, CancellationToken ct = default) =>
        await context.ProductAliases.Where(a => a.ProductId == productId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<Product>> ListProductsWithUnitsAsync(CancellationToken ct = default) =>
        await context.Products.Include(p => p.Units).OrderBy(p => p.Name).ToListAsync(ct);

    public async Task<IReadOnlyList<ProductAlias>> ListAliasesAsync(CancellationToken ct = default) =>
        await context.ProductAliases.ToListAsync(ct);

    public Task<Product?> FindProductByBarcodeAsync(string barcode, CancellationToken ct = default) =>
        context.Products.Include(p => p.Units).FirstOrDefaultAsync(p => p.Barcode == barcode, ct);

    public Task<ProductUnit?> FindProductUnitByBarcodeAsync(string barcode, CancellationToken ct = default) =>
        context.ProductUnits.FirstOrDefaultAsync(u => u.Barcode == barcode, ct);

    public async Task<bool> IsProductUnitUsedAsync(Guid productUnitId, CancellationToken ct = default) =>
        await context.SalesInvoiceLines.AnyAsync(l => l.ProductUnitId == productUnitId, ct)
        || await context.PurchaseInvoiceLines.AnyAsync(l => l.ProductUnitId == productUnitId, ct)
        || await context.SalesReturnLines.AnyAsync(l => l.ProductUnitId == productUnitId, ct)
        || await context.PurchaseReturnLines.AnyAsync(l => l.ProductUnitId == productUnitId, ct);

    public async Task DeletePricesForProductUnitAsync(Guid productUnitId, CancellationToken ct = default)
    {
        var rows = await context.ProductUnitPrices.Where(p => p.ProductUnitId == productUnitId).ToListAsync(ct);
        context.ProductUnitPrices.RemoveRange(rows);
    }

    public async Task<IReadOnlyList<ProductUnitPrice>> ListPricesAsync(Guid priceListId, CancellationToken ct = default) =>
        await context.ProductUnitPrices.Where(p => p.PriceListId == priceListId).ToListAsync(ct);

    public Task<PriceList?> GetPriceListAsync(Guid id, CancellationToken ct = default) =>
        context.PriceLists.FirstOrDefaultAsync(l => l.Id == id, ct);
    public async Task<IReadOnlyList<PriceList>> ListPriceListsAsync(CancellationToken ct = default) =>
        await context.PriceLists.OrderBy(l => l.Name).ToListAsync(ct);
    public async Task AddPriceListAsync(PriceList priceList, CancellationToken ct = default) =>
        await context.PriceLists.AddAsync(priceList, ct);
    public Task<ProductUnitPrice?> GetPriceAsync(Guid productUnitId, Guid priceListId, CancellationToken ct = default) =>
        context.ProductUnitPrices.FirstOrDefaultAsync(
            p => p.ProductUnitId == productUnitId && p.PriceListId == priceListId, ct);
    public async Task AddPriceAsync(ProductUnitPrice price, CancellationToken ct = default) =>
        await context.ProductUnitPrices.AddAsync(price, ct);

    public async Task<IReadOnlyList<ProductUnitPrice>> ListPricesForProductAsync(Guid productId, CancellationToken ct = default) =>
        await context.ProductUnitPrices
            .Where(p => context.ProductUnits.Any(u => u.ProductId == productId && u.Id == p.ProductUnitId))
            .ToListAsync(ct);

    public void RemovePrice(ProductUnitPrice price) => context.ProductUnitPrices.Remove(price);

    public Task<Party?> GetPartyAsync(Guid id, CancellationToken ct = default) =>
        context.Parties.FirstOrDefaultAsync(p => p.Id == id, ct);
    public async Task<IReadOnlyList<Party>> ListPartiesAsync(CancellationToken ct = default) =>
        await context.Parties.OrderBy(p => p.Name).ToListAsync(ct);
    public async Task AddPartyAsync(Party party, CancellationToken ct = default) =>
        await context.Parties.AddAsync(party, ct);
    public Task<bool> PartyCodeExistsAsync(string code, CancellationToken ct = default) =>
        context.Parties.AnyAsync(p => p.Code == code, ct);
    public async Task<IReadOnlyList<PartyOpeningBalance>> ListAllOpeningBalancesAsync(CancellationToken ct = default) =>
        await context.PartyOpeningBalances.ToListAsync(ct);

    public async Task<IReadOnlyList<PartyOpeningBalance>> GetOpeningBalancesAsync(Guid partyId, CancellationToken ct = default) =>
        await context.PartyOpeningBalances.Where(b => b.PartyId == partyId).ToListAsync(ct);
    public async Task AddOpeningBalanceAsync(PartyOpeningBalance balance, CancellationToken ct = default) =>
        await context.PartyOpeningBalances.AddAsync(balance, ct);

    public Task<PaymentMethod?> GetPaymentMethodAsync(Guid id, CancellationToken ct = default) =>
        context.PaymentMethods.FirstOrDefaultAsync(m => m.Id == id, ct);
    public async Task<IReadOnlyList<PaymentMethod>> ListPaymentMethodsAsync(CancellationToken ct = default) =>
        await context.PaymentMethods.OrderByDescending(m => m.IsCash).ThenBy(m => m.Name).ToListAsync(ct);   // cash first: alphabetical order must never decide where money is recorded
    public async Task AddPaymentMethodAsync(PaymentMethod method, CancellationToken ct = default) =>
        await context.PaymentMethods.AddAsync(method, ct);

    public Task<Warehouse?> GetWarehouseAsync(Guid id, CancellationToken ct = default) =>
        context.Warehouses.FirstOrDefaultAsync(w => w.Id == id, ct);
    public async Task<IReadOnlyList<Warehouse>> ListWarehousesAsync(CancellationToken ct = default) =>
        await context.Warehouses.OrderBy(w => w.Name).ToListAsync(ct);
    public async Task AddWarehouseAsync(Warehouse warehouse, CancellationToken ct = default) =>
        await context.Warehouses.AddAsync(warehouse, ct);
    public void DiscardWarehouse(Warehouse warehouse) =>
        context.Entry(warehouse).State = EntityState.Detached;
    public async Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default)
    {
        // Direct statements, not SaveChanges: the caller's unrelated pending changes are neither flushed nor rolled back with the switch.
        if (!await context.Warehouses.AsNoTracking().AnyAsync(w => w.Id == warehouseId, ct))
            throw new InvalidOperationException("Warehouse not found.");
        var outer = context.Database.CurrentTransaction;   // a caller transaction: savepoint, so its catch-and-continue sees no partial switch
        await using var tx = outer is null ? await context.Database.BeginTransactionAsync(ct) : null;
        const string savepoint = "set_main_warehouse";
        if (outer is not null) await outer.CreateSavepointAsync(savepoint, ct);
        try
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE Warehouses SET IsMain = 0 WHERE IsMain = 1 AND Id <> {warehouseId}", ct);   // old main first: the unique index never sees two
            await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE Warehouses SET IsMain = 1 WHERE Id = {warehouseId}", ct);
            if (tx is not null) await tx.CommitAsync(ct);
            else await outer!.ReleaseSavepointAsync(savepoint, ct);
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(ct);
            else await outer!.RollbackToSavepointAsync(savepoint, ct);
            await RefreshWarehousesAsync(ct);
            throw;
        }
        await RefreshWarehousesAsync(ct);
    }

    // Sync only IsMain of every tracked warehouse with the database, whatever else the caller has pending on it (a rename stays pending).
    private async Task RefreshWarehousesAsync(CancellationToken ct)
    {
        var tracked = context.ChangeTracker.Entries<Warehouse>()
            .Where(x => x.State is EntityState.Unchanged or EntityState.Modified).ToList();
        if (tracked.Count == 0) return;
        var db = await context.Warehouses.AsNoTracking().Select(w => new { w.Id, w.IsMain }).ToDictionaryAsync(w => w.Id, w => w.IsMain, ct);
        foreach (var entry in tracked)
        {
            if (!db.TryGetValue(entry.Entity.Id, out var isMain)) continue;
            var prop = entry.Property(nameof(Warehouse.IsMain));
            prop.OriginalValue = isMain;
            prop.CurrentValue = isMain;
            prop.IsModified = false;
        }
    }
}

public class SalesInvoiceRepository(AlabedDbContext context) : ISalesInvoiceRepository
{
    public async Task<IReadOnlyList<SalesInvoice>> ListAccountingHistoryAsync(CancellationToken ct = default) =>
        await context.SalesInvoices.Include(i=>i.Lines).Where(i=>i.Status==DocumentStatus.Posted || i.Status==DocumentStatus.Voided).ToListAsync(ct);

    public Task<SalesInvoice?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        context.SalesInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<SalesInvoice>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default) =>
        await context.SalesInvoices
            .Where(i => i.Status == DocumentStatus.Posted)
            .Where(i => partyId == null || i.CustomerId == partyId)
            .OrderBy(i => i.Date)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SalesInvoice>> ListPostedWithLinesAsync(
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default) =>
        await context.SalesInvoices.Include(i => i.Lines)
            .Where(i => i.Status == DocumentStatus.Posted)
            .Where(i => from == null || i.Date >= from.Value)
            .Where(i => to == null || i.Date <= to.Value)
            .OrderBy(i => i.Date)
            .ToListAsync(ct);

    public async Task AddAsync(SalesInvoice invoice, CancellationToken ct = default) =>
        await context.SalesInvoices.AddAsync(invoice, ct);

    public async Task<IReadOnlyList<SalesInvoice>> ListDraftsWithLinesAsync(CancellationToken ct = default) =>
        await context.SalesInvoices.Include(i => i.Lines)
            .Where(i => i.Status == DocumentStatus.Draft)
            .OrderByDescending(i => i.CreatedAt)
            .ToListAsync(ct);

    public void Remove(SalesInvoice invoice) => context.SalesInvoices.Remove(invoice);

    public async Task<IReadOnlyList<SalesInvoice>> SearchPostedWithLinesAsync(
        Guid? partyId, string? numberContains, int skip, int take, CancellationToken ct = default) =>
        await context.SalesInvoices.Include(i => i.Lines)
            .Where(i => i.Status == DocumentStatus.Posted)
            .Where(i => partyId == null || i.CustomerId == partyId)
            .Where(i => numberContains == null || (i.Number != null && i.Number.Contains(numberContains)))
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.PostedAt).ThenByDescending(i => i.Number)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SalesInvoice>> SearchAsync(
        DocumentStatus? status, Guid? partyId, DateOnly? from, DateOnly? to, string? numberContains, int take, CancellationToken ct = default) =>
        await context.SalesInvoices
            .Where(i => status == null || i.Status == status)
            .Where(i => partyId == null || i.CustomerId == partyId)
            .Where(i => from == null || i.Date >= from.Value)
            .Where(i => to == null || i.Date <= to.Value)
            .Where(i => numberContains == null || (i.Number != null && i.Number.Contains(numberContains)))
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<Money?> GetLastSalePriceAsync(Guid productUnitId, Guid? customerId, CancellationToken ct = default)
    {
        var line = await context.SalesInvoiceLines
            .Join(context.SalesInvoices.Where(i => i.Status == DocumentStatus.Posted),
                l => l.InvoiceId, i => i.Id, (l, i) => new { Line = l, Invoice = i })
            .Where(x => x.Line.ProductUnitId == productUnitId)
            .Where(x => customerId == null || x.Invoice.CustomerId == customerId)
            .OrderByDescending(x => x.Invoice.Date)
            .ThenByDescending(x => x.Invoice.PostedAt)
            .Select(x => (Money?)x.Line.UnitPrice)
            .FirstOrDefaultAsync(ct);

        return line; // null only when no posted sale exists; a stored 0 stays a real price
    }
}

public class PurchaseInvoiceRepository(AlabedDbContext context) : IPurchaseInvoiceRepository
{
    public Task<PurchaseInvoice?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        context.PurchaseInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<PurchaseInvoice>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default) =>
        await context.PurchaseInvoices
            .Where(i => i.Status == DocumentStatus.Posted)
            .Where(i => partyId == null || i.SupplierId == partyId)
            .OrderBy(i => i.Date)
            .ToListAsync(ct);

    public async Task AddAsync(PurchaseInvoice invoice, CancellationToken ct = default) =>
        await context.PurchaseInvoices.AddAsync(invoice, ct);

    public async Task<IReadOnlyList<PurchaseInvoice>> ListDraftsWithLinesAsync(CancellationToken ct = default) =>
        await context.PurchaseInvoices.Include(i => i.Lines)
            .Where(i => i.Status == DocumentStatus.Draft)
            .OrderByDescending(i => i.CreatedAt)
            .ToListAsync(ct);

    public void Remove(PurchaseInvoice invoice) => context.PurchaseInvoices.Remove(invoice);

    public async Task<IReadOnlyList<PurchaseInvoice>> SearchPostedWithLinesAsync(
        Guid? partyId, string? numberContains, int skip, int take, CancellationToken ct = default) =>
        await context.PurchaseInvoices.Include(i => i.Lines)
            .Where(i => i.Status == DocumentStatus.Posted)
            .Where(i => partyId == null || i.SupplierId == partyId)
            .Where(i => numberContains == null || (i.Number != null && i.Number.Contains(numberContains)))
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.PostedAt).ThenByDescending(i => i.Number)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PurchaseInvoice>> SearchAsync(
        DocumentStatus? status, Guid? partyId, DateOnly? from, DateOnly? to, string? numberContains, int take, CancellationToken ct = default) =>
        await context.PurchaseInvoices
            .Where(i => status == null || i.Status == status)
            .Where(i => partyId == null || i.SupplierId == partyId)
            .Where(i => from == null || i.Date >= from.Value)
            .Where(i => to == null || i.Date <= to.Value)
            .Where(i => numberContains == null || (i.Number != null && i.Number.Contains(numberContains)))
            .OrderByDescending(i => i.Date).ThenByDescending(i => i.TimeUtc).ThenByDescending(i => i.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<Money?> GetLastPurchaseCostAsync(Guid productUnitId, CancellationToken ct = default)
    {
        var line = await context.PurchaseInvoiceLines
            .Join(context.PurchaseInvoices.Where(i => i.Status == DocumentStatus.Posted),
                l => l.InvoiceId, i => i.Id, (l, i) => new { Line = l, Invoice = i })
            .Where(x => x.Line.ProductUnitId == productUnitId)
            .OrderByDescending(x => x.Invoice.Date)
            .ThenByDescending(x => x.Invoice.PostedAt)
            .Select(x => (Money?)x.Line.UnitCost)
            .FirstOrDefaultAsync(ct);

        return line; // null only when no posted purchase exists; a stored 0 stays a real cost
    }
}

public class StockRepository(AlabedDbContext context) : IStockRepository
{
    public async Task<IReadOnlyList<StockMovement>> ListAllMovementsAsync(CancellationToken ct = default) =>
        await context.StockMovements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToListAsync(ct);

    public async Task AddMovementAsync(StockMovement movement, CancellationToken ct = default) =>
        await context.StockMovements.AddAsync(movement, ct);

    public async Task<IReadOnlyList<StockMovement>> GetMovementsAsync(
        Guid productId, Guid warehouseId, CancellationToken ct = default) =>
        await context.StockMovements
            .Where(m => m.ProductId == productId && m.WarehouseId == warehouseId)
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, CancellationToken ct = default) =>
        await context.StockMovements
            .Where(m => m.ProductId == productId)
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)
            .ToListAsync(ct);

    public Task<StockBatch?> FindBatchAsync(Guid productId, string batchNo, CancellationToken ct = default) =>
        context.StockBatches.FirstOrDefaultAsync(b => b.ProductId == productId && b.BatchNo == batchNo, ct);

    public async Task<IReadOnlyList<StockBatch>> ListBatchesAsync(Guid productId, CancellationToken ct = default) =>
        await context.StockBatches.Where(b => b.ProductId == productId).OrderBy(b => b.ExpiryDate).ToListAsync(ct);

    public async Task<StockBatch?> GetBatchAsync(Guid batchId, CancellationToken ct = default) =>
        await context.StockBatches.FirstOrDefaultAsync(b => b.Id == batchId, ct);

    public async Task AddBatchAsync(StockBatch batch, CancellationToken ct = default) =>
        await context.StockBatches.AddAsync(batch, ct);
}

public class DocumentSequenceRepository(AlabedDbContext context) : IDocumentSequenceRepository
{
    /// <summary>Single-user desktop app: read-modify-write inside the posting transaction is sufficient (D-11).</summary>
    public async Task<long> NextNumberAsync(DocumentKind kind, CancellationToken ct = default)
    {
        var sequence = await context.DocumentSequences.FirstOrDefaultAsync(s => s.DocType == kind, ct);
        if (sequence is null)
        {
            sequence = new DocumentSequence(kind);
            await context.DocumentSequences.AddAsync(sequence, ct);
        }

        return sequence.Next();
    }
}

public class PartyPaymentRepository(AlabedDbContext context) : IPartyPaymentRepository
{
    public Task<PartyPayment?> GetWithAllocationsAsync(Guid id, CancellationToken ct = default) =>
        context.PartyPayments.Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyList<PartyPayment>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default) =>
        await context.PartyPayments
            .Include(p => p.Allocations)
            .Where(p => p.Status == DocumentStatus.Posted)
            .Where(p => partyId == null || p.PartyId == partyId)
            .OrderBy(p => p.Date)
            .ToListAsync(ct);

    public async Task AddAsync(PartyPayment payment, CancellationToken ct = default) =>
        await context.PartyPayments.AddAsync(payment, ct);

    public async Task<IReadOnlyList<PartyPayment>> SearchPostedAsync(
        Guid? partyId, Alabed.Domain.Common.PaymentDirection? direction, DateOnly? from, DateOnly? to,
        string? numberContains, int take, CancellationToken ct = default) =>
        await context.PartyPayments.Include(p => p.Allocations)
            .Where(p => p.Status == DocumentStatus.Posted)
            .Where(p => partyId == null || p.PartyId == partyId)
            .Where(p => direction == null || p.Direction == direction)
            .Where(p => from == null || p.Date >= from.Value)
            .Where(p => to == null || p.Date <= to.Value)
            .Where(p => numberContains == null || (p.Number != null && p.Number.Contains(numberContains)))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<Money> GetAllocatedTotalAsync(DocumentKind invoiceKind, Guid invoiceId, CancellationToken ct = default)
    {
        var allocations = await context.PaymentAllocations
            .Where(a => a.InvoiceKind == invoiceKind && a.InvoiceId == invoiceId)
            .Join(context.PartyPayments.Where(p => p.Status == DocumentStatus.Posted),
                a => a.PaymentId, p => p.Id, (a, p) => a)
            .ToListAsync(ct);

        return allocations.Aggregate(Money.Zero, (sum, a) => sum + a.Amount);
    }
}

public class IncomeVoucherRepository(AlabedDbContext context) : IIncomeVoucherRepository
{
    public Task<IncomeVoucher?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.IncomeVouchers.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<IReadOnlyList<IncomeVoucher>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null,
        bool includeVoided = false, CancellationToken ct = default) =>
        await context.IncomeVouchers
            .Where(e => includeVoided || e.Status == DocumentStatus.Posted)
            .Where(e => from == null || e.Date >= from)
            .Where(e => to == null || e.Date <= to)
            .Where(e => categoryId == null || e.CategoryId == categoryId)
            .OrderBy(e => e.Date)
            .ToListAsync(ct);

    public async Task AddAsync(IncomeVoucher voucher, CancellationToken ct = default) =>
        await context.IncomeVouchers.AddAsync(voucher, ct);
}

public class StockCountRepository(AlabedDbContext context) : IStockCountRepository
{
    public async Task<StockCountSession?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        await context.StockCountSessions.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<StockCountSession>> ListAsync(CancellationToken ct = default) =>
        await context.StockCountSessions.AsNoTracking().OrderByDescending(x => x.Date).ToListAsync(ct);

    public async Task AddAsync(StockCountSession session, CancellationToken ct = default) =>
        await context.StockCountSessions.AddAsync(session, ct);
}

public class StockTransferRepository(AlabedDbContext context) : IStockTransferRepository
{
    public async Task AddAsync(Alabed.Domain.Entities.Stock.StockTransfer transfer, CancellationToken ct = default) =>
        await context.StockTransfers.AddAsync(transfer, ct);

    public async Task<Alabed.Domain.Entities.Stock.StockTransfer?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        await context.StockTransfers.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Stock.StockTransfer>> ListAsync(CancellationToken ct = default) =>
        await context.StockTransfers.AsNoTracking().OrderByDescending(x => x.Date).ToListAsync(ct);
}

public class TreasuryTransferRepository(AlabedDbContext context) : ITreasuryTransferRepository
{
    public async Task AddAsync(Alabed.Domain.Entities.Treasury.TreasuryTransfer transfer, CancellationToken ct = default) =>
        await context.TreasuryTransfers.AddAsync(transfer, ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Treasury.TreasuryTransfer>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        var query = context.TreasuryTransfers.AsNoTracking().AsQueryable();
        if (from is not null) query = query.Where(x => x.Date >= from.Value);
        if (to is not null) query = query.Where(x => x.Date <= to.Value);
        return await query.OrderBy(x => x.Date).ThenBy(x => x.CreatedAt).ToListAsync(ct);
    }
}

public class SettingsRepository(AlabedDbContext context) : ISettingsRepository
{
    public Task<AppSetting?> GetAsync(string key, CancellationToken ct = default) =>
        context.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);

    public async Task SetAsync(AppSetting setting, CancellationToken ct = default)
    {
        var existing = await context.AppSettings.FirstOrDefaultAsync(s => s.Key == setting.Key, ct);
        if (existing is null)
            await context.AppSettings.AddAsync(setting, ct);
        else
            existing.SetValue(setting.Value);
    }
}

public class AuditLogRepository(AlabedDbContext context) : IAuditLogRepository
{
    public Task<DateTime?> GetLastActionAtAsync(DocumentKind kind, Guid documentId, string action, CancellationToken ct = default) =>
        context.AuditLogs.Where(a => a.DocumentKind == kind && a.DocumentId == documentId && a.Action == action)
            .OrderByDescending(a => a.At).Select(a => (DateTime?)a.At).FirstOrDefaultAsync(ct);
    public async Task AddAsync(Alabed.Domain.Entities.Documents.AuditLog entry, CancellationToken ct = default) =>
        await context.AuditLogs.AddAsync(entry, ct);
}

public class InvoiceRevisionRepository(AlabedDbContext context) : IInvoiceRevisionRepository
{
    public async Task<int> GetCurrentRevisionNoAsync(DocumentKind kind, Guid documentId, CancellationToken ct = default)
    {
        var persisted = await context.InvoiceRevisions.Where(r => r.DocumentKind == kind && r.DocumentId == documentId)
            .Select(r => (int?)r.RevisionNo).MaxAsync(ct) ?? 0;
        var pending = context.ChangeTracker.Entries<Alabed.Domain.Entities.Documents.InvoiceRevision>()
            .Where(e => e.State == EntityState.Added && e.Entity.DocumentKind == kind && e.Entity.DocumentId == documentId)
            .Select(e => e.Entity.RevisionNo).DefaultIfEmpty(0).Max();
        return Math.Max(persisted, pending);
    }
    public async Task AddAsync(Alabed.Domain.Entities.Documents.InvoiceRevision revision, CancellationToken ct = default) =>
        await context.InvoiceRevisions.AddAsync(revision, ct);
    public async Task<IReadOnlyList<Alabed.Domain.Entities.Documents.InvoiceRevision>> ListAsync(DocumentKind kind, Guid documentId, CancellationToken ct = default) =>
        await context.InvoiceRevisions.AsNoTracking().Where(r => r.DocumentKind == kind && r.DocumentId == documentId)
            .OrderBy(r => r.RevisionNo).ToListAsync(ct);
}

public class SalesReturnRepository(AlabedDbContext context) : ISalesReturnRepository
{
    public async Task<IReadOnlyList<Alabed.Domain.Entities.Returns.SalesReturn>> ListAccountingHistoryAsync(CancellationToken ct = default) =>
        await context.SalesReturns.Include(i=>i.Lines).Where(i=>i.Status==DocumentStatus.Posted || i.Status==DocumentStatus.Voided).ToListAsync(ct);

    public Task<Alabed.Domain.Entities.Returns.SalesReturn?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        context.SalesReturns.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Returns.SalesReturn>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default) =>
        await context.SalesReturns
            .Where(r => r.Status == DocumentStatus.Posted)
            .Where(r => partyId == null || r.CustomerId == partyId)
            .OrderBy(r => r.Date)
            .ToListAsync(ct);

    public async Task AddAsync(Alabed.Domain.Entities.Returns.SalesReturn document, CancellationToken ct = default) =>
        await context.SalesReturns.AddAsync(document, ct);

    public async Task<Quantity> GetReturnedBaseQuantityAsync(Guid sourceInvoiceLineId, CancellationToken ct = default)
    {
        // Raw scalar: sums the converted (long) column directly, portable across both providers.
        var thousandths = await context.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(l.BaseQuantity), 0) AS "Value"
            FROM SalesReturnLines l
            JOIN SalesReturns r ON r.Id = l.ReturnId
            WHERE l.SourceInvoiceLineId = {sourceInvoiceLineId} AND r.Status = 2
            """).SingleAsync(ct);
        return Quantity.FromThousandths(thousandths);
    }

    public async Task<IReadOnlyDictionary<Guid, Quantity>> GetReturnedBaseQuantitiesAsync(
        IReadOnlyCollection<Guid> sourceLineIds, CancellationToken ct = default)
    {
        if (sourceLineIds.Count == 0)
            return new Dictionary<Guid, Quantity>();
        var rows = await context.SalesReturnLines
            .Join(context.SalesReturns.Where(r => r.Status == DocumentStatus.Posted),
                l => l.ReturnId, r => r.Id, (l, r) => l)
            .Where(l => l.SourceInvoiceLineId != null && sourceLineIds.Contains(l.SourceInvoiceLineId.Value))
            .Select(l => new { LineId = l.SourceInvoiceLineId!.Value, l.BaseQuantity })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.LineId)
            .ToDictionary(g => g.Key, g => g.Aggregate(Quantity.Zero, (sum, x) => sum + x.BaseQuantity));
    }
}

public class PurchaseReturnRepository(AlabedDbContext context) : IPurchaseReturnRepository
{
    public async Task<IReadOnlyList<Alabed.Domain.Entities.Returns.PurchaseReturn>> ListAccountingHistoryAsync(CancellationToken ct = default) =>
        await context.PurchaseReturns.Include(i=>i.Lines).Where(i=>i.Status==DocumentStatus.Posted || i.Status==DocumentStatus.Voided).ToListAsync(ct);

    public Task<Alabed.Domain.Entities.Returns.PurchaseReturn?> GetWithLinesAsync(Guid id, CancellationToken ct = default) =>
        context.PurchaseReturns.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Returns.PurchaseReturn>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default) =>
        await context.PurchaseReturns
            .Where(r => r.Status == DocumentStatus.Posted)
            .Where(r => partyId == null || r.SupplierId == partyId)
            .OrderBy(r => r.Date)
            .ToListAsync(ct);

    public async Task AddAsync(Alabed.Domain.Entities.Returns.PurchaseReturn document, CancellationToken ct = default) =>
        await context.PurchaseReturns.AddAsync(document, ct);

    public async Task<Quantity> GetReturnedBaseQuantityAsync(Guid sourceInvoiceLineId, CancellationToken ct = default)
    {
        var thousandths = await context.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(l.BaseQuantity), 0) AS "Value"
            FROM PurchaseReturnLines l
            JOIN PurchaseReturns r ON r.Id = l.ReturnId
            WHERE l.SourceInvoiceLineId = {sourceInvoiceLineId} AND r.Status = 2
            """).SingleAsync(ct);
        return Quantity.FromThousandths(thousandths);
    }

    public async Task<IReadOnlyDictionary<Guid, Quantity>> GetReturnedBaseQuantitiesAsync(
        IReadOnlyCollection<Guid> sourceLineIds, CancellationToken ct = default)
    {
        if (sourceLineIds.Count == 0)
            return new Dictionary<Guid, Quantity>();
        var rows = await context.PurchaseReturnLines
            .Join(context.PurchaseReturns.Where(r => r.Status == DocumentStatus.Posted),
                l => l.ReturnId, r => r.Id, (l, r) => l)
            .Where(l => l.SourceInvoiceLineId != null && sourceLineIds.Contains(l.SourceInvoiceLineId.Value))
            .Select(l => new { LineId = l.SourceInvoiceLineId!.Value, l.BaseQuantity })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.LineId)
            .ToDictionary(g => g.Key, g => g.Aggregate(Quantity.Zero, (sum, x) => sum + x.BaseQuantity));
    }
}

public class ExpenseCategoryRepository(AlabedDbContext context) : IExpenseCategoryRepository
{
    public Task<ExpenseCategory?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<ExpenseCategory?> FindByNameAsync(string normalizedName, CancellationToken ct = default) =>
        context.ExpenseCategories.FirstOrDefaultAsync(c => c.Name == normalizedName, ct);

    public async Task<IReadOnlyList<ExpenseCategory>> ListAsync(CancellationToken ct = default) =>
        await context.ExpenseCategories.OrderBy(c => c.Name).ToListAsync(ct);

    public async Task AddAsync(ExpenseCategory category, CancellationToken ct = default) =>
        await context.ExpenseCategories.AddAsync(category, ct);
}

public class ExpenseRepository(AlabedDbContext context) : IExpenseRepository
{
    public Task<Expense?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Expenses.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<IReadOnlyList<Expense>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null,
        bool includeVoided = false, CancellationToken ct = default) =>
        await context.Expenses
            .Where(e => includeVoided || e.Status == DocumentStatus.Posted)
            .Where(e => from == null || e.Date >= from.Value)
            .Where(e => to == null || e.Date <= to.Value)
            .Where(e => categoryId == null || e.CategoryId == categoryId)
            .OrderBy(e => e.Date).ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);

    public async Task AddAsync(Expense expense, CancellationToken ct = default) =>
        await context.Expenses.AddAsync(expense, ct);
}

public class ChequeRepository(AlabedDbContext context) : IChequeRepository
{
    public Task<Cheque?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Cheques.FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<Cheque>> ListAsync(
        ChequeDirection? direction = null, ChequeStatus? status = null, Guid? partyId = null,
        DateOnly? dueBefore = null, CancellationToken ct = default) =>
        await context.Cheques
            .Where(c => direction == null || c.Direction == direction)
            .Where(c => status == null || c.Status == status)
            .Where(c => partyId == null || c.PartyId == partyId)
            .Where(c => dueBefore == null || c.DueDate <= dueBefore)
            .OrderBy(c => c.DueDate).ThenBy(c => c.CreatedAt)
            .ToListAsync(ct);

    public async Task AddAsync(Cheque cheque, CancellationToken ct = default) =>
        await context.Cheques.AddAsync(cheque, ct);
}

public class InstallmentRepository(AlabedDbContext context) : IInstallmentRepository
{
    public async Task AddRangeAsync(IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment> items, CancellationToken ct = default) =>
        await context.Installments.AddRangeAsync(items, ct);

    public async Task DeleteForInvoiceAsync(Guid salesInvoiceId, CancellationToken ct = default) =>
        await context.Installments.Where(i => i.SalesInvoiceId == salesInvoiceId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment>> ListForInvoiceAsync(Guid salesInvoiceId, CancellationToken ct = default) =>
        await context.Installments.AsNoTracking().Where(i => i.SalesInvoiceId == salesInvoiceId)
            .OrderBy(i => i.InstallmentNo).ToListAsync(ct);

    public async Task<IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment>> ListAllAsync(CancellationToken ct = default) =>
        await context.Installments.AsNoTracking().ToListAsync(ct);
}
