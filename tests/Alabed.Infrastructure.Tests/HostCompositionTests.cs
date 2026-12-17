using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>G62: the host builds and every registered service resolves.</summary>
public class HostCompositionTests
{
    [Fact]
    public void G62_host_resolves_all_services()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"alabed-g62-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(dbFile);
            using var scope = host.Services.CreateScope();

            scope.ServiceProvider.GetRequiredService<CatalogService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<SalesInvoiceService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<PaymentService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<PartyLedgerService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<InventoryService>().ShouldNotBeNull();
            scope.ServiceProvider.GetRequiredService<SettingsService>().ShouldNotBeNull();
            host.Services.GetRequiredService<IProductSearch>().ShouldBeOfType<RepositoryProductSearch>();
            host.Services.GetRequiredService<SalesInvoiceViewModel>().ShouldNotBeNull();
        }
        finally
        {
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }
}
