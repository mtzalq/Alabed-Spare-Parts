using Microsoft.EntityFrameworkCore;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Expenses;
using Alabed.Domain.Entities.Messaging;
using Alabed.Domain.Entities.Reminders;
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

/// <summary>
/// Dual-provider context (PO-24): SQLite for the v1 trial and tests, SQL Server for
/// production. Money/Quantity map to integer columns via value converters (PO-26).
/// </summary>
public class AlabedDbContext : DbContext
{
    public AlabedDbContext(DbContextOptions<AlabedDbContext> options) : base(options)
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
    public DbSet<Alabed.Domain.Entities.Returns.SalesReturn> SalesReturns => Set<Alabed.Domain.Entities.Returns.SalesReturn>();
    public DbSet<Alabed.Domain.Entities.Returns.SalesReturnLine> SalesReturnLines => Set<Alabed.Domain.Entities.Returns.SalesReturnLine>();
    public DbSet<Alabed.Domain.Entities.Returns.PurchaseReturn> PurchaseReturns => Set<Alabed.Domain.Entities.Returns.PurchaseReturn>();
    public DbSet<Alabed.Domain.Entities.Returns.PurchaseReturnLine> PurchaseReturnLines => Set<Alabed.Domain.Entities.Returns.PurchaseReturnLine>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockCountSession> StockCountSessions => Set<StockCountSession>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();
    public DbSet<ProductAlias> ProductAliases => Set<ProductAlias>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<IncomeVoucher> IncomeVouchers => Set<IncomeVoucher>();
    public DbSet<Alabed.Domain.Entities.Stock.StockTransfer> StockTransfers => Set<Alabed.Domain.Entities.Stock.StockTransfer>();
    public DbSet<Alabed.Domain.Entities.Stock.StockTransferLine> StockTransferLines => Set<Alabed.Domain.Entities.Stock.StockTransferLine>();
    public DbSet<Alabed.Domain.Entities.Treasury.TreasuryTransfer> TreasuryTransfers => Set<Alabed.Domain.Entities.Treasury.TreasuryTransfer>();
    public DbSet<Alabed.Domain.Entities.Invoices.Installment> Installments => Set<Alabed.Domain.Entities.Invoices.Installment>();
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
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AlabedDbContext).Assembly);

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
