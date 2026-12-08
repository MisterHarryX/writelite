using WriteLite.AI.Local;
using WriteLite.Services.Ai;

namespace WriteLite.Tests.Ai;

/// <summary>
/// The instruction path must not spend the model's single slot on answers nobody will read.
/// </summary>
/// <remarks>
/// Measured on 2026-12-08 against the shipped build: nine minutes of ordinary typing in
/// another application sent ~600 continuation requests to llama-server, 268 of them abandoned
/// by the caller and executed anyway, keeping the server near one full core and delaying
/// explicit actions by up to 4.9 s. Two defects combined: the instruction path ignored a
/// cancellation that arrived while the request was waiting for the slot, and the field path
/// asked again for every republished snapshot of unchanged text.
/// </remarks>
[TestClass]
public sealed class InstructionQueueTests
{
    private const string Context = "В результате долгого исследования мы пришли к выводу, что ";

    private static QwenModelBackend BackendFor(SingleSlotInferenceServer server)
        => new(
            modelDirectory: Path.Combine(Path.GetTempPath(), "wl-no-pack-" + Guid.NewGuid()),
            endpoint: server.Endpoint,
            allowUnverifiedLoopback: true);

    [TestMethod]
    public async Task InstructionsCancelledWhileQueued_NeverReachTheServer()
    {
        using var server = new SingleSlotInferenceServer(
            SingleSlotInferenceServer.FreePort(),
            workDuration: TimeSpan.FromMilliseconds(300));
        await using var backend = BackendFor(server);

        // Ten requests queue behind one slot; every caller gives up while the first is still
        // being generated. Cancelled explicitly rather than by timer: under a loaded test run a
        // 30 ms timer fired late enough for queued requests to reach the server first.
        var sources = Enumerable.Range(0, 10).Select(_ => new CancellationTokenSource()).ToArray();
        var calls = sources
            .Select(cts => backend.CompleteAsync("system", "Продолжи: " + Context, 16, 0.2, cts.Token))
            .ToArray();

        await Task.Delay(TimeSpan.FromMilliseconds(60));
        foreach (var cts in sources) cts.Cancel();

        var results = await Task.WhenAll(calls);
        foreach (var cts in sources) cts.Dispose();
        Assert.IsTrue(results.All(r => r is null), "a cancelled caller must get nothing back");

        // Let anything that was dispatched finish, then count.
        await Task.Delay(TimeSpan.FromMilliseconds(900));
        Assert.IsLessThanOrEqualTo(
            1,
            server.RequestsStarted,
            $"only the request already on the wire may run; the server saw {server.RequestsStarted}");

        // And the slot is still usable afterwards.
        using var final = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.IsNotNull(await backend.CompleteAsync("system", "Продолжи: " + Context, 16, 0.2, final.Token));
    }

    [TestMethod]
    public async Task RepublishedSnapshot_DoesNotAskTheModelAgain()
    {
        using var server = new SingleSlotInferenceServer(
            SingleSlotInferenceServer.FreePort(),
            workDuration: TimeSpan.FromMilliseconds(50));
        await using var backend = BackendFor(server);
        var coordinator = new WritingAssistanceCoordinator(
            new WritingAssistanceService(backend), TimeSpan.FromMilliseconds(80));

        var text = Context + "результаты";
        var first = coordinator.RequestAsync(text, text.Length);
        var repeats = Enumerable.Range(0, 5).Select(_ => coordinator.RequestAsync(text, text.Length)).ToArray();
        await Task.WhenAll(repeats);
        await first;
        await Task.Delay(200);

        Assert.AreEqual(1, server.RequestsStarted, "the same text and caret were sent to the model more than once");
    }

    [TestMethod]
    public async Task TypingBurst_SendsNothingUntilTheUserPauses()
    {
        using var server = new SingleSlotInferenceServer(
            SingleSlotInferenceServer.FreePort(),
            workDuration: TimeSpan.FromMilliseconds(50));
        await using var backend = BackendFor(server);
        var coordinator = new WritingAssistanceCoordinator(
            new WritingAssistanceService(backend), TimeSpan.FromMilliseconds(250));

        var word = "результаты";
        var pending = new List<Task<WriteLite.Models.TextIssue?>>();
        for (var i = 1; i <= word.Length; i++)
        {
            var text = Context + word[..i];
            pending.Add(coordinator.RequestAsync(text, text.Length));
            await Task.Delay(40);
        }

        await Task.WhenAll(pending);
        await Task.Delay(200);

        Assert.AreEqual(1, server.RequestsStarted, "only the text the user paused on may be sent");
    }
}
