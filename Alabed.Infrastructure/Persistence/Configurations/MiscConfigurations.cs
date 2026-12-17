using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Expenses;
using Alabed.Domain.Entities.Messaging;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Reminders;

namespace Alabed.Infrastructure.Persistence.Configurations;

public class ProductAliasConfiguration : IEntityTypeConfiguration<ProductAlias>
{
    public void Configure(EntityTypeBuilder<ProductAlias> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Alias).IsRequired();
        builder.HasOne<Product>()
            .WithMany()
            .HasForeignKey(a => a.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.ProductId);
    }
}

public class ExpenseCategoryConfiguration : IEntityTypeConfiguration<ExpenseCategory>
{
    public void Configure(EntityTypeBuilder<ExpenseCategory> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).IsRequired().HasMaxLength(200);
        builder.HasIndex(c => c.Name).IsUnique(); // one category per normalized name
    }
}

public class MessageTemplateConfiguration : IEntityTypeConfiguration<MessageTemplate>
{
    public void Configure(EntityTypeBuilder<MessageTemplate> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Key).IsRequired();
        builder.HasIndex(t => t.Key).IsUnique();
        builder.Property(t => t.Body).IsRequired();
    }
}

public class MessageLogConfiguration : IEntityTypeConfiguration<MessageLog>
{
    public void Configure(EntityTypeBuilder<MessageLog> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Body).IsRequired();
        builder.HasIndex(l => l.PartyId);
    }
}

public class ReminderConfiguration : IEntityTypeConfiguration<Reminder>
{
    public void Configure(EntityTypeBuilder<Reminder> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Text).IsRequired();
        builder.HasIndex(r => r.DueDate);
    }
}

public class DrawerCountSessionConfiguration : IEntityTypeConfiguration<DrawerCountSession>
{
    public void Configure(EntityTypeBuilder<DrawerCountSession> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.CountedTotal).HasConversion(AlabedConverters.MoneyConverter);
        builder.Property(s => s.BookBalance).HasConversion(AlabedConverters.MoneyConverter);
        builder.Ignore(s => s.Difference);
    }
}

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Action).IsRequired().HasMaxLength(100);
        builder.HasIndex(a => a.At);
        builder.HasIndex(a => new { a.DocumentKind, a.DocumentId });
    }
}

public class InvoiceRevisionConfiguration : IEntityTypeConfiguration<InvoiceRevision>
{
    public void Configure(EntityTypeBuilder<InvoiceRevision> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.ShopZoneId).IsRequired().HasMaxLength(100);
        builder.Property(r => r.Reason).IsRequired().HasMaxLength(500);
        builder.Property(r => r.BeforeJson).IsRequired();
        builder.Property(r => r.AfterJson).IsRequired();
        builder.Property(r => r.StockEffectJson).IsRequired();
        builder.HasIndex(r => new { r.DocumentKind, r.DocumentId, r.RevisionNo }).IsUnique();
    }
}
