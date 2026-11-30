namespace Controleo.Mobile.Core.Models;

public sealed record DashboardSummary(IReadOnlyList<DashboardCategoryItem> Categories, IReadOnlyList<DashboardPaymentMethodItem> Payments);
