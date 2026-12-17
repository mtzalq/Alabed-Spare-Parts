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

namespace Alabed.Application.Abstractions;

/// <summary>Clock abstraction so tests use fixed dates (seed design mode A).</summary>
public interface ISystemClock
{
    DateTime UtcNow { get; }
    /// <summary>Legacy UTC calendar date, NOT the business day. Use BusinessDateService.TodayAsync for all business defaults and reports.</summary>
    [Obsolete("UTC date only. Use BusinessDateService.TodayAsync for the configured business day.")]
    DateOnly Today { get; }
}

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

/// <summary>
/// Runs a posted-invoice edit in ONE transaction with the PO-20 posted-document triggers
/// removed for its duration and put back before commit. A failure rolls back the work AND
/// leaves the triggers in place (DDL is transactional on SQLite; SQL Server disables/enables).
/// </summary>
public interface IPostedEditGate
{
    Task RunAsync(Func<Task> work, CancellationToken ct = default);
}

public interface ICatalogRepository
{
    // Units
    Task<Unit?> GetUnitAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Unit>> ListUnitsAsync(CancellationToken ct = default);
    Task AddUnitAsync(Unit unit, CancellationToken ct = default);

    // Categories
    Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken ct = default);
    Task AddCategoryAsync(ProductCategory category, CancellationToken ct = default);

    // Products
    Task<Product?> GetProductAsync(Guid id, CancellationToken ct = default);
    Task<Product?> GetProductWithUnitsAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Product>> ListProductsAsync(CancellationToken ct = default);
    Task AddProductAsync(Product product, CancellationToken ct = default);
    Task<bool> ProductCodeExistsAsync(string code, CancellationToken ct = default);
    /// <summary>SAL-19/G55/G57: tolerant Arabic search over product names and aliases (PO-37). The query is normalized inside; pass raw user typing. Returns at most take products, best match first.</summary>
    Task<IReadOnlyList<Product>> SearchProductsAsync(string query, int take = 20, CancellationToken ct = default);
    Task AddAliasAsync(ProductAlias alias, CancellationToken ct = default);
    /// <summary>Replaces alias sets (UpdateProductAsync): removes every alias of one product.</summary>
    Task DeleteAliasesAsync(Guid productId, CancellationToken ct = default);
    /// <summary>Products with their units eager-loaded (search index, pickers).</summary>
    Task<IReadOnlyList<Product>> ListProductsWithUnitsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProductAlias>> ListAliasesAsync(CancellationToken ct = default);
    /// <summary>SAL-34/PO-34: exact barcode lookup (scan path).</summary>
    Task<Product?> FindProductByBarcodeAsync(string barcode, CancellationToken ct = default);
    /// <summary>Any product's unit holding this barcode (POS scan uniqueness check).</summary>
    Task<ProductUnit?> FindProductUnitByBarcodeAsync(string barcode, CancellationToken ct = default);
    /// <summary>PO-46: true when any document line (sales/purchase invoice or return) references the unit.</summary>
    Task<bool> IsProductUnitUsedAsync(Guid productUnitId, CancellationToken ct = default);
    /// <summary>Hard-delete helper for RemoveProductUnitAsync: an unused unit's price rows go with it (prices are not documents).</summary>
    Task DeletePricesForProductUnitAsync(Guid productUnitId, CancellationToken ct = default);
    Task<IReadOnlyList<ProductUnitPrice>> ListPricesAsync(Guid priceListId, CancellationToken ct = default);

    // Price lists
    Task<PriceList?> GetPriceListAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PriceList>> ListPriceListsAsync(CancellationToken ct = default);
    Task AddPriceListAsync(PriceList priceList, CancellationToken ct = default);
    Task<ProductUnitPrice?> GetPriceAsync(Guid productUnitId, Guid priceListId, CancellationToken ct = default);
    Task AddPriceAsync(ProductUnitPrice price, CancellationToken ct = default);
    /// <summary>All price rows of every unit of one product (the item card's named sale prices).</summary>
    Task<IReadOnlyList<ProductUnitPrice>> ListPricesForProductAsync(Guid productId, CancellationToken ct = default);
    void RemovePrice(ProductUnitPrice price);

    // Parties
    Task<Party?> GetPartyAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Party>> ListPartiesAsync(CancellationToken ct = default);
    Task AddPartyAsync(Party party, CancellationToken ct = default);
    Task<bool> PartyCodeExistsAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<PartyOpeningBalance>> GetOpeningBalancesAsync(Guid partyId, CancellationToken ct = default);
    Task<IReadOnlyList<PartyOpeningBalance>> ListAllOpeningBalancesAsync(CancellationToken ct = default);
    Task AddOpeningBalanceAsync(PartyOpeningBalance balance, CancellationToken ct = default);

    // Payment methods
    Task<PaymentMethod?> GetPaymentMethodAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentMethod>> ListPaymentMethodsAsync(CancellationToken ct = default);
    Task AddPaymentMethodAsync(PaymentMethod method, CancellationToken ct = default);

    // Warehouses
    Task<Warehouse?> GetWarehouseAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Warehouse>> ListWarehousesAsync(CancellationToken ct = default);
    Task AddWarehouseAsync(Warehouse warehouse, CancellationToken ct = default);
    /// <summary>PO-65: clear the previous main and set this one in ONE transaction. On any failure the previous main is kept.</summary>
    Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default);
    /// <summary>Stop tracking a warehouse whose insert failed, so the context is clean for a retry.</summary>
    void DiscardWarehouse(Warehouse warehouse);
}

public interface ISalesInvoiceRepository
{
    Task<IReadOnlyList<SalesInvoice>> ListAccountingHistoryAsync(CancellationToken ct = default);
    Task<SalesInvoice?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<SalesInvoice>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default);
    /// <summary>Posted invoices with lines inside a period (reports: by-item, profit, top items).</summary>
    Task<IReadOnlyList<SalesInvoice>> ListPostedWithLinesAsync(DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default);
    Task AddAsync(SalesInvoice invoice, CancellationToken ct = default);
    /// <summary>Draft invoices with lines, newest first (A2 drafts lifecycle).</summary>
    Task<IReadOnlyList<SalesInvoice>> ListDraftsWithLinesAsync(CancellationToken ct = default);
    /// <summary>D-UX-15/DEF-141: posted invoices with lines for the return-source picker, newest first, capped.</summary>
    Task<IReadOnlyList<SalesInvoice>> SearchPostedWithLinesAsync(Guid? partyId, string? numberContains, int skip, int take, CancellationToken ct = default);
    /// <summary>Invoice history list (F-screens): any status, filtered, newest first, without lines.</summary>
    Task<IReadOnlyList<SalesInvoice>> SearchAsync(DocumentStatus? status, Guid? partyId, DateOnly? from, DateOnly? to, string? numberContains, int take, CancellationToken ct = default);
    /// <summary>Hard delete: only ever called for drafts (posted documents are voided, never deleted).</summary>
    void Remove(SalesInvoice invoice);
    /// <summary>PO-25: last sale price of a product unit, optionally for a specific customer.</summary>
    Task<Money?> GetLastSalePriceAsync(Guid productUnitId, Guid? customerId, CancellationToken ct = default);
}

public interface IPurchaseInvoiceRepository
{
    Task<PurchaseInvoice?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PurchaseInvoice>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default);
    Task AddAsync(PurchaseInvoice invoice, CancellationToken ct = default);
    /// <summary>Draft invoices with lines, newest first (A2 drafts lifecycle).</summary>
    Task<IReadOnlyList<PurchaseInvoice>> ListDraftsWithLinesAsync(CancellationToken ct = default);
    /// <summary>D-UX-15/DEF-141: posted invoices with lines for the return-source picker, newest first, capped.</summary>
    Task<IReadOnlyList<PurchaseInvoice>> SearchPostedWithLinesAsync(Guid? partyId, string? numberContains, int skip, int take, CancellationToken ct = default);
    /// <summary>Invoice history list (F-screens): any status, filtered, newest first, without lines.</summary>
    Task<IReadOnlyList<PurchaseInvoice>> SearchAsync(DocumentStatus? status, Guid? partyId, DateOnly? from, DateOnly? to, string? numberContains, int take, CancellationToken ct = default);
    /// <summary>Hard delete: only ever called for drafts (posted documents are voided, never deleted).</summary>
    void Remove(PurchaseInvoice invoice);
    /// <summary>PO-25 fallback / PUR-04: last purchase cost of a product unit.</summary>
    Task<Money?> GetLastPurchaseCostAsync(Guid productUnitId, CancellationToken ct = default);
}

public interface IStockRepository
{
    Task AddMovementAsync(StockMovement movement, CancellationToken ct = default);
    Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, Guid warehouseId, CancellationToken ct = default);
    Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid productId, CancellationToken ct = default);
    /// <summary>All movements in one read (stock valuation and low-stock reports group them in memory).</summary>
    Task<IReadOnlyList<StockMovement>> ListAllMovementsAsync(CancellationToken ct = default);
    Task<StockBatch?> FindBatchAsync(Guid productId, string batchNo, CancellationToken ct = default);
    Task<IReadOnlyList<StockBatch>> ListBatchesAsync(Guid productId, CancellationToken ct = default);
    Task<StockBatch?> GetBatchAsync(Guid batchId, CancellationToken ct = default);
    Task AddBatchAsync(StockBatch batch, CancellationToken ct = default);
}

public interface IDocumentSequenceRepository
{
    /// <summary>Allocates the next number for the document kind inside the current transaction (PO-04).</summary>
    Task<long> NextNumberAsync(DocumentKind kind, CancellationToken ct = default);
}

public interface ISalesReturnRepository
{
    Task<IReadOnlyList<Alabed.Domain.Entities.Returns.SalesReturn>> ListAccountingHistoryAsync(CancellationToken ct = default);
    Task<Alabed.Domain.Entities.Returns.SalesReturn?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Returns.SalesReturn>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default);
    Task AddAsync(Alabed.Domain.Entities.Returns.SalesReturn document, CancellationToken ct = default);
    /// <summary>RET-06: base quantity already returned (posted returns) against one original invoice line.</summary>
    Task<Quantity> GetReturnedBaseQuantityAsync(Guid sourceInvoiceLineId, CancellationToken ct = default);
    /// <summary>RET-06 batch form for pickers: one query for many source lines; missing ids mean nothing returned.</summary>
    Task<IReadOnlyDictionary<Guid, Quantity>> GetReturnedBaseQuantitiesAsync(IReadOnlyCollection<Guid> sourceLineIds, CancellationToken ct = default);
}

public interface IPurchaseReturnRepository
{
    Task<IReadOnlyList<Alabed.Domain.Entities.Returns.PurchaseReturn>> ListAccountingHistoryAsync(CancellationToken ct = default);
    Task<Alabed.Domain.Entities.Returns.PurchaseReturn?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Returns.PurchaseReturn>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default);
    Task AddAsync(Alabed.Domain.Entities.Returns.PurchaseReturn document, CancellationToken ct = default);
    /// <summary>RET-06: base quantity already returned (posted returns) against one original invoice line.</summary>
    Task<Quantity> GetReturnedBaseQuantityAsync(Guid sourceInvoiceLineId, CancellationToken ct = default);
    /// <summary>RET-06 batch form for pickers: one query for many source lines; missing ids mean nothing returned.</summary>
    Task<IReadOnlyDictionary<Guid, Quantity>> GetReturnedBaseQuantitiesAsync(IReadOnlyCollection<Guid> sourceLineIds, CancellationToken ct = default);
}

public interface IStockCountRepository
{
    Task<StockCountSession?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<StockCountSession>> ListAsync(CancellationToken ct = default);
    Task AddAsync(StockCountSession session, CancellationToken ct = default);
}

public interface IAuditLogRepository
{
    Task<DateTime?> GetLastActionAtAsync(DocumentKind kind, Guid documentId, string action, CancellationToken ct = default);
    Task AddAsync(Alabed.Domain.Entities.Documents.AuditLog entry, CancellationToken ct = default);
}

public interface IInvoiceRevisionRepository
{
    /// <summary>Highest revision number of the document (0 when never edited).</summary>
    Task<int> GetCurrentRevisionNoAsync(DocumentKind kind, Guid documentId, CancellationToken ct = default);
    Task AddAsync(Alabed.Domain.Entities.Documents.InvoiceRevision revision, CancellationToken ct = default);
    /// <summary>All revisions of the document, oldest first.</summary>
    Task<IReadOnlyList<Alabed.Domain.Entities.Documents.InvoiceRevision>> ListAsync(DocumentKind kind, Guid documentId, CancellationToken ct = default);
}

public interface IPartyPaymentRepository
{
    Task<PartyPayment?> GetWithAllocationsAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PartyPayment>> ListPostedAsync(Guid? partyId = null, CancellationToken ct = default);
    Task AddAsync(PartyPayment payment, CancellationToken ct = default);
    /// <summary>Allocated total on an invoice from non-voided payments.</summary>
    Task<Money> GetAllocatedTotalAsync(DocumentKind invoiceKind, Guid invoiceId, CancellationToken ct = default);
    /// <summary>F4/F5 voucher lists: posted vouchers, filtered, newest first.</summary>
    Task<IReadOnlyList<PartyPayment>> SearchPostedAsync(Guid? partyId, PaymentDirection? direction, DateOnly? from, DateOnly? to, string? numberContains, int take, CancellationToken ct = default);
}

public interface IExpenseCategoryRepository
{
    Task<ExpenseCategory?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Exact match on the normalized (trimmed, whitespace-collapsed) name.</summary>
    Task<ExpenseCategory?> FindByNameAsync(string normalizedName, CancellationToken ct = default);
    Task<IReadOnlyList<ExpenseCategory>> ListAsync(CancellationToken ct = default);
    Task AddAsync(ExpenseCategory category, CancellationToken ct = default);
}

public interface IExpenseRepository
{
    Task<Expense?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Posted expenses by default; voided ones only when includeVoided (they stay visible with their reason, PO-21).</summary>
    Task<IReadOnlyList<Expense>> ListAsync(DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null, bool includeVoided = false, CancellationToken ct = default);
    Task AddAsync(Expense expense, CancellationToken ct = default);
}

public interface IIncomeVoucherRepository
{
    Task<IncomeVoucher?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Posted vouchers by default; voided ones only when includeVoided (they stay visible with their reason, PO-21).</summary>
    Task<IReadOnlyList<IncomeVoucher>> ListAsync(DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null, bool includeVoided = false, CancellationToken ct = default);
    Task AddAsync(IncomeVoucher voucher, CancellationToken ct = default);
}

public interface IChequeRepository
{
    Task<Cheque?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Cheque>> ListAsync(
        ChequeDirection? direction = null, ChequeStatus? status = null, Guid? partyId = null,
        DateOnly? dueBefore = null, CancellationToken ct = default);
    Task AddAsync(Cheque cheque, CancellationToken ct = default);
}

public interface ISettingsRepository
{
    Task<AppSetting?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(AppSetting setting, CancellationToken ct = default);
}

public interface IInstallmentRepository
{
    Task AddRangeAsync(IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment> items, CancellationToken ct = default);
    Task DeleteForInvoiceAsync(Guid salesInvoiceId, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment>> ListForInvoiceAsync(Guid salesInvoiceId, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Invoices.Installment>> ListAllAsync(CancellationToken ct = default);
}

public interface IStockTransferRepository
{
    Task AddAsync(Alabed.Domain.Entities.Stock.StockTransfer transfer, CancellationToken ct = default);
    Task<Alabed.Domain.Entities.Stock.StockTransfer?> GetWithLinesAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Stock.StockTransfer>> ListAsync(CancellationToken ct = default);
}

public interface ITreasuryTransferRepository
{
    Task AddAsync(Alabed.Domain.Entities.Treasury.TreasuryTransfer transfer, CancellationToken ct = default);
    Task<IReadOnlyList<Alabed.Domain.Entities.Treasury.TreasuryTransfer>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default);
}
