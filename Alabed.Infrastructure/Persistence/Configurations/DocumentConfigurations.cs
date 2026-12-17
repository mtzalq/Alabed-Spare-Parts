using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Expenses;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Pricing;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Entities.Warehouses;

namespace Alabed.Infrastructure.Persistence.Configurations;

public class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> builder)
    {
        builder.ToTable("DocumentSequences");
        builder.HasKey(s => s.DocType);
        builder.Property(s => s.DocType).HasConversion<int>();
        builder.Property(s => s.LastNumber).IsRequired();
    }
}

public class SalesInvoiceConfiguration : IEntityTypeConfiguration<SalesInvoice>
{
    public void Configure(EntityTypeBuilder<SalesInvoice> builder)
    {
        builder.ToTable("SalesInvoices");
        builder.HasKey(i => i.Id);
        builder.HasIndex(i => i.Status);
        builder.HasIndex(i => i.CustomerId);
        builder.HasIndex(i => i.Date);
        builder.Property(i => i.Number).HasMaxLength(50);
        builder.HasIndex(i => i.Number).IsUnique();
        builder.Property(i => i.Subtotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.Total).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.PaidAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.ReceivedAmount).HasConversion(AlabedConverters.NullableMoneyConverter);
        builder.Ignore(i => i.ChangeGiven);
        builder.Property(i => i.Notes).HasMaxLength(1000);
        builder.Property(i => i.VoidReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PriceList>().WithMany().HasForeignKey(i => i.PriceListId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(i => i.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(i => i.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class SalesInvoiceLineConfiguration : IEntityTypeConfiguration<SalesInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLine> builder)
    {
        builder.ToTable("SalesInvoiceLines");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ProductName).IsRequired().HasMaxLength(200);
        builder.Property(l => l.Quantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.UnitName).HasMaxLength(100);
        builder.Property(l => l.UnitConversionFactor).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.Property(l => l.UnitPrice).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.LineTotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.Description).HasMaxLength(500);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(l => l.ProductUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PurchaseInvoiceConfiguration : IEntityTypeConfiguration<PurchaseInvoice>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoice> builder)
    {
        builder.ToTable("PurchaseInvoices");
        builder.HasKey(i => i.Id);
        builder.HasIndex(i => i.Status);
        builder.HasIndex(i => i.SupplierId);
        builder.HasIndex(i => i.Date);
        builder.Property(i => i.Number).HasMaxLength(50);
        builder.HasIndex(i => i.Number).IsUnique();
        builder.Property(i => i.SupplierInvoiceNumber).HasMaxLength(100);
        builder.Property(i => i.Subtotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.Total).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.OtherCharges).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(i => i.PaidAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Ignore(i => i.GrandTotal);
        builder.Property(i => i.Notes).HasMaxLength(1000);
        builder.Property(i => i.VoidReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(i => i.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(i => i.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(i => i.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class PurchaseInvoiceLineConfiguration : IEntityTypeConfiguration<PurchaseInvoiceLine>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoiceLine> builder)
    {
        builder.ToTable("PurchaseInvoiceLines");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ProductName).IsRequired().HasMaxLength(200);
        builder.Property(l => l.Quantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.UnitName).HasMaxLength(100);
        builder.Property(l => l.UnitConversionFactor).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.Property(l => l.UnitCost).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.LineTotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.Description).HasMaxLength(500);
        builder.Property(l => l.BatchNo).HasMaxLength(100);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(l => l.ProductUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PartyPaymentConfiguration : IEntityTypeConfiguration<PartyPayment>
{
    public void Configure(EntityTypeBuilder<PartyPayment> builder)
    {
        builder.ToTable("PartyPayments");
        builder.HasKey(p => p.Id);
        builder.HasIndex(p => p.Status);
        builder.HasIndex(p => p.PartyId);
        builder.HasIndex(p => p.Date);
        builder.Property(p => p.Number).HasMaxLength(50);
        builder.HasIndex(p => p.Number).IsUnique();
        builder.Property(p => p.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(p => p.Notes).HasMaxLength(1000);
        builder.Property(p => p.VoidReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(p => p.PartyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(p => p.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Allocations).WithOne().HasForeignKey(a => a.PaymentId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Allocations).HasField("_allocations").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(p => p.AllocatedAmount);
        builder.Ignore(p => p.UnallocatedAmount);
    }
}

public class PaymentAllocationConfiguration : IEntityTypeConfiguration<PaymentAllocation>
{
    public void Configure(EntityTypeBuilder<PaymentAllocation> builder)
    {
        builder.ToTable("PaymentAllocations");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.HasIndex(a => new { a.InvoiceKind, a.InvoiceId });
    }
}

public class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("StockMovements");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(m => m.UnitCost).HasConversion(AlabedConverters.NullableMoneyConverter);
        builder.Property(m => m.CostAmount).HasConversion(AlabedConverters.NullableMoneyConverter);
        builder.HasOne<Product>().WithMany().HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(m => m.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(m => new { m.ProductId, m.WarehouseId, m.Date });
        builder.HasIndex(m => new { m.SourceDocType, m.SourceDocId });
    }
}

public class StockBatchConfiguration : IEntityTypeConfiguration<StockBatch>
{
    public void Configure(EntityTypeBuilder<StockBatch> builder)
    {
        builder.ToTable("StockBatches");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.BatchNo).IsRequired().HasMaxLength(100);
        builder.HasOne<Product>().WithMany().HasForeignKey(b => b.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(b => new { b.ProductId, b.BatchNo }).IsUnique();
    }
}

public class SalesReturnConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Returns.SalesReturn>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Returns.SalesReturn> builder)
    {
        builder.ToTable("SalesReturns");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => r.Status);
        builder.HasIndex(r => r.CustomerId);
        builder.HasIndex(r => r.Date);
        builder.Property(r => r.Number).HasMaxLength(50);
        builder.HasIndex(r => r.Number).IsUnique();
        builder.Property(r => r.Subtotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(r => r.Total).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(r => r.Reason).HasMaxLength(500);
        builder.Property(r => r.Notes).HasMaxLength(1000);
        builder.Property(r => r.VoidReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(r => r.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.ReturnId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class SalesReturnLineConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Returns.SalesReturnLine>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Returns.SalesReturnLine> builder)
    {
        builder.ToTable("SalesReturnLines");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ProductName).IsRequired().HasMaxLength(200);
        builder.Property(l => l.Quantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.UnitName).HasMaxLength(100);
        builder.Property(l => l.UnitConversionFactor).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.Property(l => l.UnitPrice).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.InvoiceDiscountShare).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.LineTotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(l => l.ProductUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesInvoiceLine>().WithMany().HasForeignKey(l => l.SourceInvoiceLineId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PurchaseReturnConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Returns.PurchaseReturn>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Returns.PurchaseReturn> builder)
    {
        builder.ToTable("PurchaseReturns");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => r.Status);
        builder.HasIndex(r => r.SupplierId);
        builder.HasIndex(r => r.Date);
        builder.Property(r => r.Number).HasMaxLength(50);
        builder.HasIndex(r => r.Number).IsUnique();
        builder.Property(r => r.Subtotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(r => r.Total).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(r => r.ValuationVariance).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(r => r.Reason).HasMaxLength(500);
        builder.Property(r => r.Notes).HasMaxLength(1000);
        builder.Property(r => r.VoidReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(r => r.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(r => r.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PurchaseInvoice>().WithMany().HasForeignKey(r => r.PurchaseInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.ReturnId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class PurchaseReturnLineConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Returns.PurchaseReturnLine>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Returns.PurchaseReturnLine> builder)
    {
        builder.ToTable("PurchaseReturnLines");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ProductName).IsRequired().HasMaxLength(200);
        builder.Property(l => l.Quantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(l => l.UnitName).HasMaxLength(100);
        builder.Property(l => l.UnitConversionFactor).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.Property(l => l.UnitCost).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.DiscountAmount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.InvoiceDiscountShare).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(l => l.LineTotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(l => l.ProductUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PurchaseInvoiceLine>().WithMany().HasForeignKey(l => l.SourceInvoiceLineId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.ToTable("Expenses");
        builder.HasKey(e => e.Id);
        builder.HasIndex(e => e.Status);
        builder.HasIndex(e => e.CategoryId);
        builder.HasIndex(e => e.Date);
        builder.Property(e => e.Number).HasMaxLength(50);
        builder.HasIndex(e => e.Number).IsUnique();
        builder.Property(e => e.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(e => e.Notes).HasMaxLength(1000);
        builder.Property(e => e.VoidReason).HasMaxLength(500);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(e => e.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ChequeConfiguration : IEntityTypeConfiguration<Cheque>
{
    public void Configure(EntityTypeBuilder<Cheque> builder)
    {
        builder.ToTable("Cheques");
        builder.HasKey(c => c.Id);
        builder.HasIndex(c => c.Status);
        builder.HasIndex(c => c.PartyId);
        builder.HasIndex(c => c.DueDate);
        builder.Property(c => c.ChequeNumber).HasMaxLength(50);
        builder.Property(c => c.BankName).HasMaxLength(200);
        builder.Property(c => c.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(c => c.Notes).HasMaxLength(1000);
        builder.Property(c => c.BounceReason).HasMaxLength(500);
        builder.HasOne<Party>().WithMany().HasForeignKey(c => c.PartyId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class StockCountSessionConfiguration : IEntityTypeConfiguration<StockCountSession>
{
    public void Configure(EntityTypeBuilder<StockCountSession> builder)
    {
        builder.ToTable("StockCountSessions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Number).HasMaxLength(50);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.SessionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class StockCountLineConfiguration : IEntityTypeConfiguration<StockCountLine>
{
    public void Configure(EntityTypeBuilder<StockCountLine> builder)
    {
        builder.ToTable("StockCountLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CountedQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.Property(x => x.BookQuantity).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.SessionId, x.ProductId }).IsUnique();
    }
}

public class IncomeVoucherConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Treasury.IncomeVoucher>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Treasury.IncomeVoucher> builder)
    {
        builder.ToTable("IncomeVouchers");
        builder.HasKey(e => e.Id);
        builder.HasIndex(e => e.Status);
        builder.HasIndex(e => e.CategoryId);
        builder.HasIndex(e => e.Date);
        builder.Property(e => e.Number).HasMaxLength(50);
        builder.HasIndex(e => e.Number).IsUnique();
        builder.Property(e => e.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(e => e.Notes).HasMaxLength(1000);
        builder.Property(e => e.VoidReason).HasMaxLength(500);
        builder.HasOne<ExpenseCategory>().WithMany().HasForeignKey(e => e.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(e => e.PaymentMethodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class StockTransferConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Stock.StockTransfer>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Stock.StockTransfer> builder)
    {
        builder.ToTable("StockTransfers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Number).HasMaxLength(50);
        builder.HasIndex(x => x.Number).IsUnique();
        builder.HasIndex(x => x.Date);
        builder.Property(x => x.Notes).HasMaxLength(1000);
        // 10.2: void state on the transfer itself.
        builder.Property(x => x.VoidReason).HasMaxLength(500);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.FromWarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.ToWarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.TransferId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class StockTransferLineConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Stock.StockTransferLine>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Stock.StockTransferLine> builder)
    {
        builder.ToTable("StockTransferLines");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.BaseQuantity).HasConversion(AlabedConverters.QuantityConverter);
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        // 10.1: several lines of one product are allowed (per batch, and twice for one batch); the batch must
        // be a real one, and the stock guard sums the lines per product and per batch.
        builder.HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.TransferId, x.ProductId, x.BatchId });
    }
}

public class TreasuryTransferConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Treasury.TreasuryTransfer>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Treasury.TreasuryTransfer> builder)
    {
        builder.ToTable("TreasuryTransfers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Number).HasMaxLength(50);
        builder.HasIndex(x => x.Number).IsUnique();
        builder.HasIndex(x => x.Date);
        builder.Property(x => x.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(x => x.Notes).HasMaxLength(1000);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(x => x.FromMethodId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(x => x.ToMethodId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class InstallmentConfiguration : IEntityTypeConfiguration<Alabed.Domain.Entities.Invoices.Installment>
{
    public void Configure(EntityTypeBuilder<Alabed.Domain.Entities.Invoices.Installment> builder)
    {
        builder.ToTable("Installments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Amount).HasConversion(AlabedConverters.MoneyConverter);
        builder.HasOne<Alabed.Domain.Entities.Invoices.SalesInvoice>().WithMany().HasForeignKey(x => x.SalesInvoiceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.SalesInvoiceId, x.InstallmentNo }).IsUnique();
        builder.HasIndex(x => x.DueDate);
    }
}
