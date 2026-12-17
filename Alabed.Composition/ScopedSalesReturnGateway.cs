using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Returns;

namespace Alabed.Composition;

/// <summary>Adapter from the sales return screen to SalesReturnService. One DI scope per call.</summary>
public sealed class ScopedSalesReturnGateway(IServiceScopeFactory scopes) : ISalesReturnGateway
{
    public async Task<ReturnableInvoice?> FindInvoiceAsync(string number, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var posted = await sp.GetRequiredService<ISalesInvoiceRepository>().ListPostedAsync(null, ct);
        var head = posted.FirstOrDefault(i => i.Number == number);
        if (head is null) return null;
        var inv = await sp.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(head.Id, ct);
        if (inv?.CustomerId is not { } customerId) throw new DomainException("الفاتورة دي من غير عميل، مينفعش يتعمل ليها مرتجع مربوط.");
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var returns = sp.GetRequiredService<ISalesReturnRepository>();
        var party = await catalog.GetPartyAsync(customerId, ct);
        var unitNames = (await catalog.ListUnitsAsync(ct)).ToDictionary(u => u.Id, u => u.Name);
        var lines = new List<ReturnableLine>();
        foreach (var l in inv.Lines.OrderBy(l => l.LineNo))
        {
            var product = await catalog.GetProductWithUnitsAsync(l.ProductId, ct);
            var unit = product?.Units.FirstOrDefault(u => u.Id == l.ProductUnitId);
            var returnedBase = await returns.GetReturnedBaseQuantityAsync(l.Id, ct);
            // The service caps by base quantity; show the returned amount in the line's own unit.
            var returnedInUnit = l.BaseQuantity.Thousandths == 0 ? Quantity.Zero
                : Quantity.FromThousandths((long)Math.Round(returnedBase.Thousandths * (decimal)l.Quantity.Thousandths / l.BaseQuantity.Thousandths));
            lines.Add(new ReturnableLine(l.Id, l.ProductId, l.ProductUnitId, l.ProductName, unit is not null && unitNames.TryGetValue(unit.UnitId, out var un) ? un : "", l.Quantity, returnedInUnit, l.UnitPrice, l.DiscountKind, l.DiscountValue));
        }
        return new ReturnableInvoice(inv.Id, number, customerId, party?.Name ?? "", inv.WarehouseId, lines);
    }

    public async Task<IReadOnlyList<InvoicePick>> SearchInvoicesAsync(string? numberContains, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<SalesReturnService>().ListReturnableInvoicesAsync(null, numberContains, 50, ct);
        return rows.Select(r => new InvoicePick(r.Number, Alabed.Presentation.Core.Common.AppFormat.Date(r.Date), r.PartyName ?? "", Alabed.Presentation.Core.Sales.Fmt.Money(r.Total), Alabed.Presentation.Core.Sales.Fmt.Money(r.PaidAmount), r.LineCount)).ToList();
    }

    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var all = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct);
        return all.Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task<Alabed.Domain.Common.Money?> PreviewTotalAsync(CreateSalesReturnInput input, CancellationToken ct = default) => (await PreviewAsync(input, ct))?.Total;

    public async Task<ReturnPreviewData?> PreviewAsync(CreateSalesReturnInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var warehouse = input.WarehouseId;
        if (warehouse is null && input.SalesInvoiceId is { } source)
            warehouse = (await s.ServiceProvider.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(source, ct))?.WarehouseId;
        var pv = await s.ServiceProvider.GetRequiredService<SalesReturnService>().PreviewTotalAsync(input with { WarehouseId = warehouse }, ct);
        return new ReturnPreviewData(pv.Total, pv.ItemShares);
    }

    public async Task<string> CreateAndPostAsync(CreateSalesReturnInput input, PostReturnOptions options, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var warehouse = input.WarehouseId;
        if (warehouse is null && input.SalesInvoiceId is { } source)
            warehouse = (await s.ServiceProvider.GetRequiredService<ISalesInvoiceRepository>().GetWithLinesAsync(source, ct))?.WarehouseId;
        if (warehouse is null) throw new DomainException(MainWarehouse.MissingDocumentMessage);
        input = input with { WarehouseId = warehouse };
        var svc = s.ServiceProvider.GetRequiredService<SalesReturnService>();
        var id = await svc.CreateDraftAsync(input, ct);
        return await svc.PostAsync(id, options, ct);
    }

    public async Task VoidAsync(string returnNumber, string reason, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var posted = await s.ServiceProvider.GetRequiredService<ISalesReturnRepository>().ListPostedAsync(null, ct);
        var ret = posted.FirstOrDefault(r => r.Number == returnNumber) ?? throw new DomainException("المرتجع ده مش لاقيه. اتأكد إنه مترحّل.");
        await s.ServiceProvider.GetRequiredService<SalesReturnService>().VoidAsync(ret.Id, reason, ct);
    }
}
