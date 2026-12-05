using Microsoft.AspNetCore.Components.Server.Circuits;

namespace ComicPos.Web.Services;

// Tells this tab's CurrentWorkerContext whether its browser is still connected.
// Without it the idle timer also fired for tabs that were closed or asleep, and
// sending one of those to the Dashboard fails ("Navigation failed ... A task
// was canceled" in the server window, 2026-12-03).
public class ConnectionTracker : CircuitHandler
{
    private readonly CurrentWorkerContext _worker;
    public ConnectionTracker(CurrentWorkerContext worker) => _worker = worker;

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken token)
    {
        _worker.Connected = true;
        return Task.CompletedTask;
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken token)
    {
        _worker.Connected = false;
        return Task.CompletedTask;
    }
}
