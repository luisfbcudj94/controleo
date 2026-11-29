using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Controleo.Mobile.Core.Interfaces;
using Controleo.Mobile.Core.Models;
using Controleo.Mobile.Core.Services;
using Moq;
using Xunit;

namespace Controleo.Tests;

public class OfflineRecoveryTests
{
    [Fact]
    public async Task RestartReauthenticationCorrectionAndRetryDrainIndependentExpenses()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            SQLitePCL.Batteries_V2.Init();
            const string user = "owner";
            var date = new DateOnly(2024, 2, 1);
            var expense = new ExpenseEntryRequest(date, "Mercado", 10, "Hogar", "Banco");
            var first = new OfflineExpenseCreateMutationPayload("offline-a", "2024-02", expense);
            await using (var offline = new OfflineDataStore(dir.FullName))
            {
                foreach (var entry in new[] { first, first with { LocalExpenseId = "offline-b" } })
                    await offline.EnqueueMutationAsync(user, OfflineMutationTypes.ExpenseCreate, "2024-02", JsonSerializer.Serialize(entry));
            }

            await using var store = new OfflineDataStore(dir.FullName);
            var auth = new Mock<IAuthService>();
            auth.SetupGet(a => a.CurrentUserId).Returns(user);
            auth.Setup(a => a.GetAccessTokenAsync(default)).ReturnsAsync("session");
            using var handler = new RecoveryHandler();
            using var client = new HttpClient(handler) { BaseAddress = new Uri("https://test.invalid/") };
            using var sync = new OfflineSyncService(client, auth.Object, Mock.Of<IConnectivityService>(c => c.IsOnline), store);
            await sync.TriggerSyncAsync();
            auth.Verify(a => a.SignOutAsync(default), Times.Once);
            Assert.Equal(2, (await store.GetPendingMutationsAsync(user, 10)).Count);

            handler.Authenticated = true;
            await sync.TriggerSyncAsync();
            var rejected = Assert.Single(await store.GetPendingMutationsAsync(user, 10));
            Assert.NotNull(rejected.FailureReason);
            var corrected = first with { Request = expense with { Description = "Corregido" } };
            Assert.True(await store.ReviseMutationAsync(user, rejected, JsonSerializer.Serialize(corrected), default));
            await sync.TriggerSyncAsync();
            // The server persisted the request but the response was lost. Wait for the scheduled retry.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while ((await store.GetPendingMutationsAsync(user, 10)).Count > 0) await Task.Delay(50, limit.Token);
            Assert.Equal(2, handler.Saved.Count);
            Assert.Equal(2, handler.CorrectedAttempts);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private sealed class RecoveryHandler : HttpMessageHandler
    {
        public bool Authenticated { get; set; }
        public HashSet<string> Saved { get; } = [];
        public int CorrectedAttempts { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (!Authenticated) return new(HttpStatusCode.Unauthorized);
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var key = body.GetProperty("clientMutationId").GetString()!;
            if (key == "offline-a" && body.GetProperty("description").GetString() != "Corregido") return new(HttpStatusCode.BadRequest);
            Saved.Add(key);
            if (key == "offline-a" && ++CorrectedAttempts == 1) throw new HttpRequestException("Response lost");
            return new(HttpStatusCode.Created) { Content = JsonContent.Create(new SaveExpenseResult(true, "", 0, "server-" + key)) };
        }
    }
}
