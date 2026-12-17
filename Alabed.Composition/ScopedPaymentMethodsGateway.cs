using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Settings;

namespace Alabed.Composition;

/// <summary>طرق الدفع: قراءة وإضافة وإيقاف/تشغيل عبر CatalogService. الإيقاف مش حذف.</summary>
public sealed class ScopedPaymentMethodsGateway(IServiceScopeFactory scopes) : IPaymentMethodsGateway
{
    public async Task<IReadOnlyList<PaymentMethodRow>> ListAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct))
            .Select(m => new PaymentMethodRow(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task<Guid> AddAsync(string name, bool isCash, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return await s.ServiceProvider.GetRequiredService<CatalogService>().CreatePaymentMethodAsync(name, isCash, ct);
    }

    public async Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        await s.ServiceProvider.GetRequiredService<CatalogService>().SetPaymentMethodActiveAsync(id, active, ct);
    }
}
