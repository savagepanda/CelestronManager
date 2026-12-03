using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

/// <summary>The app's logic runs without a UI: on a SessionContext thread, against the simulator.</summary>
public class SessionTests
{
    private static AppSettings TestSettings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        PhoneEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        Connection = ConnectionKind.SimulatorAux,
    };

    [Fact]
    public async Task Session_runs_headless_against_the_simulator()
    {
        using var context = new SessionContext();
        var prompt = new FixedAnswerPrompt(true);
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), prompt));
        try
        {
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            Assert.True(await context.InvokeAsync(() => session.IsConnected), await context.InvokeAsync(() => session.LastMessage));

            // The status timer ticks on the session thread.
            await Task.Delay(1500);
            Assert.NotEqual("-", await context.InvokeAsync(() => session.MountState));

            // Align asks first; the prompt says yes.
            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars[0];
                await session.SyncCommand.ExecuteAsync(null);
            });
            Assert.Contains(prompt.Asked, q => q.StartsWith("Align on", StringComparison.Ordinal));
            Assert.StartsWith("Aligned on", await context.InvokeAsync(() => session.LastMessage));
            Assert.Single(await context.InvokeAsync(() => session.SyncPoints.ToList()));

            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars[^1];
                await session.GotoCommand.ExecuteAsync(null);
            });
            Assert.StartsWith("Slewing to", await context.InvokeAsync(() => session.LastMessage));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task Answering_no_cancels_the_align()
    {
        using var context = new SessionContext();
        var prompt = new FixedAnswerPrompt(false);
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), prompt));
        try
        {
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            await context.InvokeAsync(async () =>
            {
                session.SelectedObject = session.AlignmentStars[0];
                await session.SyncCommand.ExecuteAsync(null);
            });
            Assert.Single(prompt.Asked);
            Assert.Empty(await context.InvokeAsync(() => session.SyncPoints.ToList()));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task Session_timer_ticks_on_its_context_and_stops()
    {
        using var context = new SessionContext();
        int ticks = 0;
        bool onThread = true;
        var timer = await context.InvokeAsync(() =>
        {
            var t = new SessionTimer(context, TimeSpan.FromMilliseconds(30), () =>
            {
                ticks++;
                onThread &= context.IsOnThread;
            });
            t.Start();
            return t;
        });
        await Task.Delay(400);
        await context.InvokeAsync(() => { timer.Stop(); return 0; });
        int stoppedAt = await context.InvokeAsync(() => ticks);
        await Task.Delay(200);
        Assert.True(stoppedAt >= 3, $"only {stoppedAt} ticks");
        Assert.Equal(stoppedAt, await context.InvokeAsync(() => ticks));
        Assert.True(onThread);
    }
}
