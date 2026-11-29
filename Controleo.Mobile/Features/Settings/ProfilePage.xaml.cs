using Controleo.Mobile.Core.Interfaces;
using Controleo.Mobile.Features.Auth;
using System.Globalization;
using System.Text.Json;
using Controleo.Mobile.Core.Models;

namespace Controleo.Mobile.Features.Settings;

public partial class ProfilePage : ContentPage
{
    private readonly IAuthService _authService;
    private readonly IExpenseApiClient _apiClient;

    private readonly IOfflineDataStore _store;
    private readonly IOfflineSyncService _sync;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ProfilePage(IAuthService authService, IExpenseApiClient apiClient, IOfflineDataStore store, IOfflineSyncService sync)
    {
        InitializeComponent();
        _authService = authService;
        _apiClient = apiClient;
        _store = store;
        _sync = sync;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshPendingAsync();
        var name = _authService.CurrentUserName;
        NameLabel.Text = name;
        EmailLabel.Text = _authService.CurrentUserEmail;
        AvatarLabel.Text = string.IsNullOrWhiteSpace(name)
            ? "C"
            : name.Trim()[0].ToString().ToUpperInvariant();

        IncomeStatusLabel.Text = string.Empty;
        var sessionIncome = _authService.CurrentMonthlyIncome;
        MonthlyIncomeEntry.Text = sessionIncome.HasValue
            ? sessionIncome.Value.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

        var profile = await _apiClient.GetUserProfileAsync(CancellationToken.None);
        if (profile.IsSuccess)
        {
            MonthlyIncomeEntry.Text = profile.MonthlyIncome.HasValue
                ? profile.MonthlyIncome.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;

            _authService.UpdateCurrentMonthlyIncome(profile.MonthlyIncome);
            return;
        }

        if (!string.IsNullOrWhiteSpace(profile.Message))
        {
            IncomeStatusLabel.Text = profile.Message;
        }
    }

    private async Task RefreshPendingAsync()
    {
        var pending = await _store.GetPendingMutationsAsync(_authService.CurrentUserId, 1);
        var first = (await _store.GetPendingMutationsAsync(_authService.CurrentUserId, 1, rejectedOnly: true)).FirstOrDefault() ?? pending.FirstOrDefault();
        SyncStatus.Text = first?.FailureReason ?? (first is null ? string.Empty : "Hay cambios pendientes de sincronizar.");
        ReviewButton.IsVisible = first is not null || string.IsNullOrEmpty(_authService.CurrentUserId);
        if (string.IsNullOrEmpty(_authService.CurrentUserId))
        {
            SyncStatus.Text = "Inicia sesión de nuevo para sincronizar tus cambios.";
            ReviewButton.Text = "Iniciar sesión";
        }
    }

    private async void ReviewPending(object? sender, EventArgs e)
    {
        var user = _authService.CurrentUserId;
        if (string.IsNullOrEmpty(user))
        {
            OnLogoutClicked(sender, e);
            return;
        }
        ReviewButton.IsEnabled = false;
        try
        {
            var pending = (await _store.GetPendingMutationsAsync(user, 1, rejectedOnly: true)).FirstOrDefault();
            if (pending?.FailureReason is not null)
            {
                var json = pending.PayloadJson;
                if (pending.MutationType == OfflineMutationTypes.ExpenseCreate)
                {
                    var create = JsonSerializer.Deserialize<OfflineExpenseCreateMutationPayload>(json, Json)!;
                    var corrected = await CorrectExpenseAsync(create.Request);
                    if (corrected is null) return;
                    json = JsonSerializer.Serialize(create with { Request = corrected }, Json);
                }
                else if (pending.MutationType == OfflineMutationTypes.ExpenseUpdate)
                {
                    var update = JsonSerializer.Deserialize<OfflineExpenseUpdateMutationPayload>(json, Json)!;
                    var corrected = await CorrectExpenseAsync(update.Request);
                    if (corrected is null) return;
                    json = JsonSerializer.Serialize(update with { Request = corrected }, Json);
                }

                if (!await _store.ReviseMutationAsync(user, pending, json, CancellationToken.None)) return;
            }
            await _sync.TriggerSyncAsync();
            await RefreshPendingAsync();
        }
        catch (Exception)
        {
            SyncStatus.Text = "No se pudo revisar este registro. Los cambios siguen guardados en el dispositivo.";
        }
        finally
        {
            ReviewButton.IsEnabled = true;
        }
    }

    private async Task<ExpenseEntryRequest?> CorrectExpenseAsync(ExpenseEntryRequest entry)
    {
        var description = await DisplayPromptAsync("Corregir gasto", "Descripción", "Siguiente", "Cancelar", initialValue: entry.Description);
        if (string.IsNullOrWhiteSpace(description)) return null;
        var amount = await DisplayPromptAsync("Corregir gasto", "Importe", "Siguiente", "Cancelar",
            keyboard: Keyboard.Numeric, initialValue: entry.Amount.ToString(CultureInfo.CurrentCulture));
        if (amount is null) return null;
        if (!decimal.TryParse(amount, out var parsed) || parsed == 0)
        {
            await DisplayAlert("Importe inválido", "Ingresa un valor distinto de cero.", "Aceptar");
            return null;
        }
        var catalog = await _apiClient.GetCatalogsAsync(CancellationToken.None);
        var movement = await DisplayActionSheet("Categoría", "Cancelar", null, catalog.MovementTypes.ToArray());
        if (!catalog.MovementTypes.Contains(movement)) return null;
        var payment = await DisplayActionSheet("Método de pago", "Cancelar", null, catalog.PaymentMethods.ToArray());
        if (!catalog.PaymentMethods.Contains(payment)) return null;
        var config = catalog.PaymentMethodConfigs?.FirstOrDefault(method => method.Name == payment);
        return entry with { Description = description.Trim(), Amount = parsed, MovementType = movement,
            PaymentMethod = payment, IsCredit = config?.IsCredit, Installments = config?.IsCredit == true ? config.DefaultInstallments : null };
    }

    private async void OnLogoutClicked(object? sender, EventArgs e)
    {
        await _authService.SignOutAsync();
        if (Application.Current?.Windows.FirstOrDefault() is { } window)
        {
            var loginPage = new LoginPage(_authService);
            NavigationPage.SetHasNavigationBar(loginPage, false);
            window.Page = new NavigationPage(loginPage);
        }
    }

    private async void OnSaveIncomeClicked(object? sender, EventArgs e)
    {
        if (!TryParseMonthlyIncome(MonthlyIncomeEntry.Text, out var monthlyIncome, out var validationMessage))
        {
            IncomeStatusLabel.Text = validationMessage;
            return;
        }

        IncomeStatusLabel.Text = "Guardando...";
        var result = await _apiClient.UpdateMonthlyIncomeAsync(monthlyIncome, CancellationToken.None);
        if (result.IsSuccess)
        {
            _authService.UpdateCurrentMonthlyIncome(monthlyIncome);
            MonthlyIncomeEntry.Text = monthlyIncome.HasValue
                ? monthlyIncome.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;

            IncomeStatusLabel.Text = monthlyIncome.HasValue
                ? "Ingreso actualizado correctamente."
                : "Ingreso eliminado correctamente.";
            return;
        }

        IncomeStatusLabel.Text = result.Message;
    }

    private static bool TryParseMonthlyIncome(string? raw, out decimal? monthlyIncome, out string message)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            monthlyIncome = null;
            message = string.Empty;
            return true;
        }

        var normalized = raw.Trim();
        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.GetCultureInfo("es-CO"), out var parsed)
            && !decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
            && !decimal.TryParse(normalized.Replace(".", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out parsed)
            && !decimal.TryParse(normalized.Replace(",", string.Empty), NumberStyles.Number, CultureInfo.InvariantCulture, out parsed))
        {
            monthlyIncome = null;
            message = "Ingresa un valor numerico valido o deja el campo vacio para eliminarlo.";
            return false;
        }

        if (parsed <= 0)
        {
            monthlyIncome = null;
            message = "El ingreso mensual debe ser mayor a cero.";
            return false;
        }

        if (parsed > 999_999_999m)
        {
            monthlyIncome = null;
            message = "El valor supera el limite permitido.";
            return false;
        }

        monthlyIncome = decimal.Round(parsed, 2, MidpointRounding.AwayFromZero);
        message = string.Empty;
        return true;
    }
}
