using Microsoft.EntityFrameworkCore;
using Rewaq.Domain.Entities.Documents;
using Rewaq.Domain.Entities.Expenses;
using Rewaq.Domain.Entities.Messaging;
using Rewaq.Domain.Entities.Reminders;
using Rewaq.Domain.Entities.Invoices;
using Rewaq.Domain.Entities.Parties;
using Rewaq.Domain.Entities.Payments;
using Rewaq.Domain.Entities.Pricing;
using Rewaq.Domain.Entities.Products;
using Rewaq.Domain.Entities.Settings;
using Rewaq.Domain.Entities.Stock;
using Rewaq.Domain.Entities.Treasury;
using Rewaq.Domain.Entities.Units;
using Rewaq.Domain.Entities.Warehouses;

namespace Rewaq.Infrastructure.Persistence;

/// <summary>
/// Dual-provider context (PO-24): SQLite for the v1 trial and tests, SQL Server for
/// production. Money/Quantity map to integer columns via value converters (PO-26).
/// </summary>
public class RewaqDbContext : DbContext
{
    public RewaqDbContext(DbContextOptions<RewaqDbContext> options) : base(options)
    {
    }

    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductUnit> ProductUnits => Set<ProductUnit>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<ProductUnitPrice> ProductUnitPrices => Set<ProductUnitPrice>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<PartyOpeningBalance> PartyOpeningBalances => Set<PartyOpeningBalance>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines => Set<PurchaseInvoiceLine>();
    public DbSet<PartyPayment> PartyPayments => Set<PartyPayment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Rewaq.Domain.Entities.Returns.SalesReturn> SalesReturns => Set<Rewaq.Domain.Entities.Returns.SalesReturn>();
    public DbSet<Rewaq.Domain.Entities.Returns.SalesReturnLine> SalesReturnLines => Set<Rewaq.Domain.Entities.Returns.SalesReturnLine>();
    public DbSet<Rewaq.Domain.Entities.Returns.PurchaseReturn> PurchaseReturns => Set<Rewaq.Domain.Entities.Returns.PurchaseReturn>();
    public DbSet<Rewaq.Domain.Entities.Returns.PurchaseReturnLine> PurchaseReturnLines => Set<Rewaq.Domain.Entities.Returns.PurchaseReturnLine>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockCountSession> StockCountSessions => Set<StockCountSession>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();
    public DbSet<ProductAlias> ProductAliases => Set<ProductAlias>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<IncomeVoucher> IncomeVouchers => Set<IncomeVoucher>();
    public DbSet<Rewaq.Domain.Entities.Stock.StockTransfer> StockTransfers => Set<Rewaq.Domain.Entities.Stock.StockTransfer>();
    public DbSet<Rewaq.Domain.Entities.Stock.StockTransferLine> StockTransferLines => Set<Rewaq.Domain.Entities.Stock.StockTransferLine>();
    public DbSet<Rewaq.Domain.Entities.Treasury.TreasuryTransfer> TreasuryTransfers => Set<Rewaq.Domain.Entities.Treasury.TreasuryTransfer>();
    public DbSet<Rewaq.Domain.Entities.Invoices.Installment> Installments => Set<Rewaq.Domain.Entities.Invoices.Installment>();
    public DbSet<Cheque> Cheques => Set<Cheque>();
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();
    public DbSet<MessageLog> MessageLogs => Set<MessageLog>();
    public DbSet<Reminder> Reminders => Set<Reminder>();
    public DbSet<DrawerCountSession> DrawerCountSessions => Set<DrawerCountSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<InvoiceRevision> InvoiceRevisions => Set<InvoiceRevision>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RewaqDbContext).Assembly);

        // Every entity assigns its own Guid in its constructor. Without this EF treats a
        // child discovered on a tracked graph with its key already set as MODIFIED and its
        // insert becomes an UPDATE that hits 0 rows (found by the seeder via AddUnit).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var id = entityType.FindProperty("Id");
            if (id is not null && id.ClrType == typeof(Guid))
                id.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
        }
    }
}
