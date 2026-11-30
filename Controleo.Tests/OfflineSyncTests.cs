using System.Net;
using Controleo.Mobile.Core.Interfaces;
using Controleo.Mobile.Core.Models;
using Controleo.Mobile.Core.Services;
using Moq;
using Xunit;

namespace Controleo.Tests;

public class OfflineSyncTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeletePreservesRejectedChangesAndAcceptsAlreadyAbsentExpense(HttpStatusCode status)
    {
        var auth = new Mock<IAuthService>();
        auth.SetupGet(a => a.CurrentUserId).Returns("owner");
        auth.Setup(a => a.GetAccessTokenAsync(default)).ReturnsAsync("session");
        var online = Mock.Of<IConnectivityService>(c => c.IsOnline);
        var store = new Mock<IOfflineDataStore>();
        var pending = new OfflineMutation(1, OfflineMutationTypes.ExpenseDelete, """{"expenseId":"item","monthKey":"2026-11"}""", "2026-11", 7);
        store.SetupSequence(s => s.GetPendingMutationsAsync("owner", 32, default, It.IsAny<long>(), false))
            .ReturnsAsync(new[] { pending }).ReturnsAsync(Array.Empty<OfflineMutation>());
        using var client = new HttpClient(new Handler(status)) { BaseAddress = new Uri("https://test.invalid/") };
        using var sync = new OfflineSyncService(client, auth.Object, online, store.Object);

        await sync.TriggerSyncAsync();

        store.Verify(s => s.MarkMutationSucceededAsync(1, default), status == HttpStatusCode.NotFound ? Times.Once() : Times.Never());
        auth.Verify(a => a.SignOutAsync(default), status == HttpStatusCode.Unauthorized ? Times.Once() : Times.Never());
        store.Verify(s => s.FlagMutationAsync(1, It.IsAny<string>(), default), status == HttpStatusCode.BadRequest ? Times.Once() : Times.Never());
    }

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status));
    }
}
