using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Real ScopedSalesInvoiceGateway.GetBalanceNoteAsync on a real SQLite file through AppHost: one credit customer, one debit customer, walk-in cash.
public class BalanceNoteIntegrationTests
{
    [Fact] public async Task Balance_note_for_credit_customer_debit_customer_and_cash_sale()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-bn-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(f, training: false);
        try
        {
            await AppHost.InitializeDatabaseAsync(host.Services);
            Guid debitCust, creditCust, product, pu, wh, cashInv, debitInv, creditInv;
            var gw = new ScopedSalesInvoiceGateway(host.Services.GetRequiredService<IServiceScopeFactory>());
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة");
                wh = await cat.CreateWarehouseAsync("الرئيسي");
                debitCust = await cat.CreatePartyAsync("D1", "عميل مدين", PartyType.Customer);
                creditCust = await cat.CreatePartyAsync("C1", "عميل دائن", PartyType.Customer);
                product = await cat.CreateProductAsync("P1", "بلية 30205", unit);
                await TestStock.SeedAsync(s.ServiceProvider.GetRequiredService<Alabed.Infrastructure.Persistence.AlabedDbContext>(), product); // no selling without stock (2026-11-30)
                await cat.AddPartyOpeningBalanceAsync(debitCust, 2250m, BalanceSide.Debit, new DateOnly(2026, 1, 1));
                await cat.AddPartyOpeningBalanceAsync(creditCust, 50m, BalanceSide.Credit, new DateOnly(2026, 1, 1));
                pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(product))!.Units.First().Id;
            }
            async Task<Guid> Sell(Guid? customer, decimal price)
            {
                var id = await gw.SaveDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), customer, null, wh, null, null,
                    [new InvoiceLineInput(product, pu, 1m, price)]));
                await gw.PostAsync(id, new PostSalesOptions());
                return id;
            }
            debitInv = await Sell(debitCust, 600m);     // owes 2250 -> 2850
            creditInv = await Sell(creditCust, 30m);    // has 50 credit -> 20 credit
            cashInv = await Sell(null, 100m);           // walk-in cash customer

            var d = await gw.GetBalanceNoteAsync(debitInv);
            d!.Value.Previous.Piastres.ShouldBe(225000); d.Value.After.Piastres.ShouldBe(285000);
            var c = await gw.GetBalanceNoteAsync(creditInv);
            c!.Value.Previous.Piastres.ShouldBe(-5000); c.Value.After.Piastres.ShouldBe(-2000);
            (await gw.GetBalanceNoteAsync(cashInv)).ShouldBeNull();   // no balance lines for the cash customer
            Alabed.Presentation.Core.Sales.Fmt.BalanceNote(c.Value).ShouldBe("الرصيد السابق: 50.00 دائن\nالرصيد بعد الفاتورة: 20.00 دائن");
        }
        finally
        {
            host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x);
        }
    }
}
