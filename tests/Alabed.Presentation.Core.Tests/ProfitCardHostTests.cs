using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Alabed.Presentation.Core.Dashboard;
using Shouldly;
using Xunit;

/// <summary>
/// The profit card against the real host (SQLite through AppHost): the numbers it shows are the posted
/// documents' numbers, they tie out with the income statement, and an item sold with no recorded cost
/// is flagged instead of being counted as pure profit.
/// </summary>
public class ProfitCardHostTests
{
    public sealed class Clock : ISystemClock
    {
        public DateTime UtcNow { get; set; } = new(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc);
        public DateOnly Today => DateOnly.FromDateTime(UtcNow);
    }

    [Fact]
    public async Task Card_figures_come_from_posted_documents_and_tie_out_with_the_income_statement()
    {
        var file = Path.Combine(Path.GetTempPath(), $"profit-card-{Guid.NewGuid():N}.db");
        try
        {
            var clock = new Clock();
            using var host = AppHost.Build(file, s => s.AddSingleton<ISystemClock>(clock));
            await AppHost.InitializeDatabaseAsync(host.Services);

            Guid warehouse, unit, productA, unitA, productB, unitB, customer, supplier, cashMethod;
            using (var scope = host.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var catalog = sp.GetRequiredService<CatalogService>();
                warehouse = await catalog.CreateWarehouseAsync("الرئيسي");
                unit = await catalog.CreateUnitAsync("قطعة");
                productA = await catalog.CreateProductAsync("A", "صنف معروف التكلفة", unit);
                unitA = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(productA))!.Units.Single().Id;
                productB = await catalog.CreateProductAsync("B", "صنف من غير تكلفة", unit);
                unitB = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(productB))!.Units.Single().Id;
                customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
                supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                cashMethod = (await sp.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync()).First(m => m.IsCash).Id;

                // A: bought at 20, so a sale of 2 units carries 40 of cost.
                var purchase = sp.GetRequiredService<PurchaseInvoiceService>();
                var buy = await purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                    new DateOnly(2026, 11, 20), supplier, null, warehouse, null, null,
                    [new InvoiceLineInput(productA, unitA, 10m, 20m)]));
                await purchase.PostAsync(buy);

                // B: stock received with no cost at all (the legacy / no-invoice case).
                await sp.GetRequiredService<IStockRepository>().AddMovementAsync(new StockMovement(
                    productB, warehouse, null, Quantity.FromUnits(5m), null,
                    StockMovementType.PurchaseReceipt, DocumentKind.PurchaseInvoice, Guid.NewGuid(),
                    clock.UtcNow, clock.UtcNow));

                var sales = sp.GetRequiredService<SalesInvoiceService>();
                async Task Sell(DateOnly day, Guid product, Guid pu, decimal price)
                {
                    var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                        day, customer, null, warehouse, null, null,
                        [new InvoiceLineInput(product, pu, 1m, price)]));
                    await sales.PostAsync(id, new PostSalesOptions());
                }
                await Sell(new DateOnly(2026, 11, 25), productA, unitA, 50m);   // previous period
                await Sell(new DateOnly(2026, 12, 2), productA, unitA, 50m);
                await Sell(new DateOnly(2026, 12, 3), productB, unitB, 80m);   // no cost: 80 pure profit unless flagged

                var expenses = sp.GetRequiredService<ExpenseService>();
                var category = await expenses.AddCategoryAsync("إيجار");
                await expenses.RecordAsync(new DateOnly(2026, 12, 4), category, 30m, cashMethod);
            }

            var card = await host.Services.GetRequiredService<IProfitCardGateway>()
                .GetAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 9));

            card.From.ShouldBe(new DateOnly(2026, 12, 1));
            card.To.ShouldBe(new DateOnly(2026, 12, 9));
            card.Current.Sales.Piastres.ShouldBe(13_000);            // 50 + 80
            card.Current.Returns.Piastres.ShouldBe(0);
            card.Current.CostOfGoodsSold.Piastres.ShouldBe(2_000);   // 1 unit of A at 20; B had no cost
            card.Current.Expenses.Piastres.ShouldBe(3_000);
            card.Current.Net.Piastres.ShouldBe(8_000);               // 130 - 0 - 20 - 30
            card.UnknownCostItemCount.ShouldBe(1);                   // B

            // The previous period is the same length, right before: 22..30 November.
            card.Previous.Sales.Piastres.ShouldBe(5_000);
            card.Previous.Net.Piastres.ShouldBe(3_000);              // 50 - 20

            card.History.ShouldNotBeNull();
            card.History!.Count.ShouldBe(6);
            card.History![^1].NetProfit.ShouldBe(card.Current.Net);
            card.History![^2].NetProfit.ShouldBe(card.Previous.Net);

            // Ties out with the report the app already ships, figure by figure.
            using var check = host.Services.CreateScope();
            var statement = await check.ServiceProvider.GetRequiredService<ReportsService>()
                .GetIncomeStatementAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 9));
            card.Current.Sales.ShouldBe(statement.Revenue);
            card.Current.Returns.ShouldBe(statement.SalesReturns);
            card.Current.CostOfGoodsSold.ShouldBe(statement.CostOfGoodsSold);
            card.Current.Expenses.ShouldBe(statement.Expenses);

            // And the card shows it with English digits and a real percentage against the previous period.
            var vm = new ProfitCardViewModel(host.Services.GetRequiredService<IProfitCardGateway>(), () => clock.UtcNow.ToLocalTime());
            await vm.ApplyPresetAsync(ProfitPeriodPreset.CurrentMonth);
            vm.SalesText.ShouldBe("130");
            vm.CostText.ShouldBe("20");
            vm.ExpensesText.ShouldBe("30");
            vm.NetProfitText.ShouldBe("80");
            vm.HasUnknownCost.ShouldBeTrue();
            vm.UnknownCostText.ShouldStartWith("صنف واحد");
            vm.HasDelta.ShouldBeTrue();
            vm.DeltaText.ShouldBe("+166.7%");   // (80 - 30) / 30
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }
}
