namespace Controleo.Domain.Entities;

public sealed record DashboardSummary(IReadOnlyList<DashboardCategoryItem> Categories, IReadOnlyList<DashboardPaymentMethodItem> Payments);
