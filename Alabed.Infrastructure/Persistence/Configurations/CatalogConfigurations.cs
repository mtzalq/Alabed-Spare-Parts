using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Alabed.Domain.Entities.Parties;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Pricing;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Settings;
using Alabed.Domain.Entities.Units;
using Alabed.Domain.Entities.Warehouses;

namespace Alabed.Infrastructure.Persistence.Configurations;

public class UnitConfiguration : IEntityTypeConfiguration<Unit>
{
    public void Configure(EntityTypeBuilder<Unit> builder)
    {
        builder.ToTable("Units");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Name).IsRequired().HasMaxLength(100);
        builder.Property(u => u.IsActive).IsRequired();
    }
}

public class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> builder)
    {
        builder.ToTable("ProductCategories");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).IsRequired().HasMaxLength(200);
        builder.HasOne<ProductCategory>()
            .WithMany()
            .HasForeignKey(c => c.ParentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("Products");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Code).IsRequired().HasMaxLength(50);
        builder.HasIndex(p => p.Code).IsUnique();
        builder.Property(p => p.Name).IsRequired().HasMaxLength(200);
        builder.Property(p => p.Barcode).HasMaxLength(50);
        // Unique per non-null barcode (POS scan must hit exactly one item); nulls coexist.
        builder.HasIndex(p => p.Barcode).IsUnique()
            .HasDatabaseName("ux_products_barcode").HasFilter("[Barcode] IS NOT NULL");
        builder.HasOne<Unit>().WithMany().HasForeignKey(p => p.BaseUnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProductCategory>().WithMany().HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(p => p.MinStock).HasConversion(AlabedConverters.NullableQuantityConverter);
        builder.Property(p => p.DefaultPurchaseCost).HasConversion(AlabedConverters.NullableMoneyConverter);
        builder.HasMany(p => p.Units).WithOne().HasForeignKey(u => u.ProductId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Units).HasField("_units").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public class ProductUnitConfiguration : IEntityTypeConfiguration<ProductUnit>
{
    public void Configure(EntityTypeBuilder<ProductUnit> builder)
    {
        builder.ToTable("ProductUnits");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.ConversionFactor).HasConversion(AlabedConverters.QuantityConverter).IsRequired();
        builder.Property(u => u.Barcode).HasMaxLength(50);
        // Scan lookup per unit (PO-32 barcode per unit); uniqueness stays on Product.Barcode.
        builder.HasIndex(u => u.Barcode).HasFilter("[Barcode] IS NOT NULL");
        builder.HasOne<Unit>().WithMany().HasForeignKey(u => u.UnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(u => new { u.ProductId, u.UnitId }).IsUnique();
    }
}

public class PriceListConfiguration : IEntityTypeConfiguration<PriceList>
{
    public void Configure(EntityTypeBuilder<PriceList> builder)
    {
        builder.ToTable("PriceLists");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Name).IsRequired().HasMaxLength(100);
    }
}

public class ProductUnitPriceConfiguration : IEntityTypeConfiguration<ProductUnitPrice>
{
    public void Configure(EntityTypeBuilder<ProductUnitPrice> builder)
    {
        builder.ToTable("ProductUnitPrices");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.SalePrice).HasConversion(AlabedConverters.MoneyConverter).IsRequired();
        builder.HasOne<ProductUnit>().WithMany().HasForeignKey(p => p.ProductUnitId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PriceList>().WithMany().HasForeignKey(p => p.PriceListId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(p => new { p.ProductUnitId, p.PriceListId }).IsUnique();
    }
}

public class PartyConfiguration : IEntityTypeConfiguration<Party>
{
    public void Configure(EntityTypeBuilder<Party> builder)
    {
        builder.ToTable("Parties");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Code).IsRequired().HasMaxLength(50);
        builder.HasIndex(p => p.Code).IsUnique();
        builder.Property(p => p.Name).IsRequired().HasMaxLength(200);
        builder.Property(p => p.Phone).HasMaxLength(50);
        builder.Property(p => p.Address).HasMaxLength(400);
        builder.Property(p => p.CreditLimit).HasConversion(AlabedConverters.NullableMoneyConverter);
        builder.HasOne<PriceList>().WithMany().HasForeignKey(p => p.DefaultPriceListId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PartyOpeningBalanceConfiguration : IEntityTypeConfiguration<PartyOpeningBalance>
{
    public void Configure(EntityTypeBuilder<PartyOpeningBalance> builder)
    {
        builder.ToTable("PartyOpeningBalances");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Amount).HasConversion(AlabedConverters.MoneyConverter).IsRequired();
        builder.HasOne<Party>().WithMany().HasForeignKey(b => b.PartyId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class PaymentMethodConfiguration : IEntityTypeConfiguration<PaymentMethod>
{
    public void Configure(EntityTypeBuilder<PaymentMethod> builder)
    {
        builder.ToTable("PaymentMethods");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Name).IsRequired().HasMaxLength(100);
    }
}

public class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("Warehouses");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Name).IsRequired().HasMaxLength(100);
        builder.Property(w => w.IsMain).HasDefaultValue(false);
        builder.HasIndex(w => w.IsMain).IsUnique().HasFilter("\"IsMain\" = 1").HasDatabaseName("ux_warehouses_main");
    }
}

public class AppSettingConfiguration : IEntityTypeConfiguration<AppSetting>
{
    public void Configure(EntityTypeBuilder<AppSetting> builder)
    {
        builder.ToTable("AppSettings");
        builder.HasKey(s => s.Key);
        builder.Property(s => s.Key).HasMaxLength(100);
        builder.Property(s => s.Value).IsRequired().HasMaxLength(500);
    }
}
