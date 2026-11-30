using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Controleo.Mobile.Core.Interfaces;
using Controleo.Mobile.Core.Models;

namespace Controleo.Mobile.Core.Services;

public sealed class OfflineSyncService : IOfflineSyncService, IDisposable
{
    private readonly Timer _retryTimer;
    private const int MaxRetryDelaySeconds = 60;


    private readonly HttpClient _httpClient;
    private readonly IAuthService _authService;
    private readonly IConnectivityService _connectivityService;
    private readonly IOfflineDataStore _offlineDataStore;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private bool _disposed;

    public OfflineSyncService(
        HttpClient httpClient,
        IAuthService authService,
        IConnectivityService connectivityService,
        IOfflineDataStore offlineDataStore)
    {
        _httpClient = httpClient;
        _authService = authService;
        _connectivityService = connectivityService;
        _offlineDataStore = offlineDataStore;

        _retryTimer = new Timer(_ => OnConnectivityChanged(this, _connectivityService.IsOnline));
        _connectivityService.ConnectivityChanged += OnConnectivityChanged;
    }

    public bool IsSyncInProgress => _syncLock.CurrentCount == 0;

    public async Task TriggerSyncAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !_connectivityService.IsOnline)
        {
            return;
        }

        await _syncLock.WaitAsync(cancellationToken);

        try
        {
            var userId = (_authService.CurrentUserId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(userId))
            {
                return;
            }

            await _offlineDataStore.InitializeAsync(cancellationToken);
            var token = await _authService.GetAccessTokenAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            long cursor = 0;
            var blockedExpenses = new HashSet<string>(StringComparer.Ordinal);
            var batch = new Queue<OfflineMutation>();
            while (_connectivityService.IsOnline && !_disposed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_authService.CurrentUserId != userId) break;
                if (batch.Count == 0)
                    batch = new Queue<OfflineMutation>(await _offlineDataStore.GetPendingMutationsAsync(userId, 32, cancellationToken, cursor));
                if (!batch.TryDequeue(out var mutation)) break;
                cursor = mutation.Id;
                var expenseId = mutation.MutationType switch
                {
                    OfflineMutationTypes.ExpenseCreate => TryDeserialize<OfflineExpenseCreateMutationPayload>(mutation.PayloadJson)?.LocalExpenseId,
                    OfflineMutationTypes.ExpenseUpdate => TryDeserialize<OfflineExpenseUpdateMutationPayload>(mutation.PayloadJson)?.ExpenseId,
                    OfflineMutationTypes.ExpenseDelete => TryDeserialize<OfflineExpenseDeleteMutationPayload>(mutation.PayloadJson)?.ExpenseId,
                    _ => null
                };
                if (mutation.FailureReason is not null)
                {
                    if (expenseId is not null) blockedExpenses.Add(expenseId);
                    continue;
                }
                if (expenseId is not null && blockedExpenses.Contains(expenseId)) continue;

                bool shouldRemove;
                try
                {
                    shouldRemove = await ExecuteMutationAsync(userId, mutation, token, cancellationToken);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    if (_authService.CurrentUserId == userId) await _authService.SignOutAsync(cancellationToken);
                    break;
                }
                catch (HttpRequestException ex) when (ex.StatusCode.HasValue && !ShouldRetry(ex.StatusCode.Value))
                {
                    await _offlineDataStore.FlagMutationAsync(mutation.Id, $"La API rechazó el cambio (HTTP {(int)ex.StatusCode.Value}).", cancellationToken);
                    if (expenseId is not null) blockedExpenses.Add(expenseId);
                    continue;
                }
                catch (JsonException)
                {
                    await _offlineDataStore.FlagMutationAsync(mutation.Id, "El registro requiere revisión.", cancellationToken);
                    if (expenseId is not null) blockedExpenses.Add(expenseId);
                    continue;
                }
                if (shouldRemove)
                {
                    await _offlineDataStore.MarkMutationSucceededAsync(mutation.Id, cancellationToken);
                    if (mutation.MutationType == OfflineMutationTypes.ExpenseCreate && batch.Any(m => m.MutationType != OfflineMutationTypes.ExpenseCreate)) batch.Clear();
                }
                else
                {
                    var nextRetryCount = mutation.RetryCount + 1;
                    await _offlineDataStore.IncrementMutationRetryAsync(mutation.Id, cancellationToken);

                    _retryTimer.Change(GetRetryDelay(nextRetryCount), Timeout.InfiniteTimeSpan);
                    break;
                }
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private static TimeSpan GetRetryDelay(int retryCount)
    {
        var safeRetries = Math.Clamp(retryCount, 0, 10);
        var seconds = Math.Min(MaxRetryDelaySeconds, (int)Math.Pow(2, safeRetries));
        return TimeSpan.FromSeconds(seconds);
    }

    private async void OnConnectivityChanged(object? sender, bool isOnline)
    {
        if (!isOnline || _disposed)
        {
            return;
        }

        try
        {
            await TriggerSyncAsync(CancellationToken.None);
        }
        catch
        {
        }
    }

    private async Task<bool> ExecuteMutationAsync(string userId, OfflineMutation mutation, string token, CancellationToken cancellationToken)
    {
        try
        {
            return mutation.MutationType switch
            {
                OfflineMutationTypes.ExpenseCreate => await ExecuteExpenseCreateAsync(userId, mutation.PayloadJson, token, cancellationToken),
                OfflineMutationTypes.ExpenseUpdate => await ExecuteExpenseUpdateAsync(mutation.PayloadJson, token, cancellationToken),
                OfflineMutationTypes.ExpenseDelete => await ExecuteExpenseDeleteAsync(mutation.PayloadJson, token, cancellationToken),
                _ => throw new JsonException()
            };
        }
        catch (HttpRequestException ex) when (!ex.StatusCode.HasValue || ShouldRetry(ex.StatusCode.Value))
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<bool> ExecuteExpenseCreateAsync(string userId, string payloadJson, string token, CancellationToken cancellationToken)
    {
        var payload = TryDeserialize<OfflineExpenseCreateMutationPayload>(payloadJson);
        if (payload?.Request is null)
        {
            throw new JsonException();
        }

        var createRequest = payload.Request with { ClientMutationId = ResolveClientMutationId(payload.Request.ClientMutationId, payload.LocalExpenseId) };
        using var request = CreateExpenseJsonRequest(HttpMethod.Post, "api/expenses", createRequest);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<SaveExpenseResult>(cancellationToken: cancellationToken);
        var serverExpenseId = ResolveExpenseId(result);
        if (string.IsNullOrWhiteSpace(serverExpenseId)) return false;
        if (!string.IsNullOrWhiteSpace(serverExpenseId)
            && !string.IsNullOrWhiteSpace(payload.LocalExpenseId)
            && !string.Equals(serverExpenseId, payload.LocalExpenseId, StringComparison.Ordinal))
        {
            await _offlineDataStore.RemapExpenseIdAsync(userId, payload.MonthKey, payload.LocalExpenseId, serverExpenseId, cancellationToken);
        }

        return true;
    }

    private async Task<bool> ExecuteExpenseUpdateAsync(string payloadJson, string token, CancellationToken cancellationToken)
    {
        var payload = TryDeserialize<OfflineExpenseUpdateMutationPayload>(payloadJson);
        if (payload?.Request is null || string.IsNullOrWhiteSpace(payload.ExpenseId))
        {
            throw new JsonException();
        }

        if (IsOfflineLocalId(payload.ExpenseId))
        {
            return false;
        }

        using var request = CreateExpenseJsonRequest(HttpMethod.Put, $"api/expenses/{Uri.EscapeDataString(payload.ExpenseId)}", payload.Request);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return true;
    }

    private async Task<bool> ExecuteExpenseDeleteAsync(string payloadJson, string token, CancellationToken cancellationToken)
    {
        var payload = TryDeserialize<OfflineExpenseDeleteMutationPayload>(payloadJson);
        if (payload is null || string.IsNullOrWhiteSpace(payload.ExpenseId))
        {
            throw new JsonException();
        }

        if (IsOfflineLocalId(payload.ExpenseId))
        {
            return false;
        }

        using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/expenses/{Uri.EscapeDataString(payload.ExpenseId)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return true;
        response.EnsureSuccessStatusCode();
        return true;
    }

    private static bool ShouldRetry(System.Net.HttpStatusCode statusCode)
    {
        var numericCode = (int)statusCode;
        return numericCode == 408 || numericCode == 429 || numericCode >= 500;
    }

    private T? TryDeserialize<T>(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(payloadJson, _jsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private static string ResolveClientMutationId(string? requestClientMutationId, string? fallbackLocalExpenseId)
    {
        if (!string.IsNullOrWhiteSpace(requestClientMutationId))
        {
            return requestClientMutationId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(fallbackLocalExpenseId))
        {
            return fallbackLocalExpenseId.Trim();
        }

        return Guid.NewGuid().ToString("N");
    }

    private static string? ResolveExpenseId(SaveExpenseResult? result)
    {
        if (!string.IsNullOrWhiteSpace(result?.ExpenseId))
        {
            return result.ExpenseId!.Trim();
        }

        var message = result?.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var match = Regex.Match(message, @"id\s*:\s*([a-zA-Z0-9\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var id = match.Groups[1].Value.Trim();
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    private static bool IsOfflineLocalId(string? expenseId)
    {
        return !string.IsNullOrWhiteSpace(expenseId)
            && expenseId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CreateExpenseJsonRequest(HttpMethod method, string relativeUrl, ExpenseEntryRequest request)
    {
        var payload = new Dictionary<string, object?>
        {
            ["date"] = request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["description"] = request.Description,
            ["amount"] = request.Amount,
            ["movementType"] = request.MovementType,
            ["paymentMethod"] = request.PaymentMethod,
            ["isCredit"] = request.IsCredit,
            ["installments"] = request.Installments,
            ["clientMutationId"] = request.ClientMutationId
        };

        var json = JsonSerializer.Serialize(payload);
        return new HttpRequestMessage(method, relativeUrl)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _retryTimer.Dispose();
        _connectivityService.ConnectivityChanged -= OnConnectivityChanged;
    }
}
