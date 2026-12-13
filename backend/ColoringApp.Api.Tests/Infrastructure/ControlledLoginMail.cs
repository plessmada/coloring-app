using ColoringApp.Api.Integrations;

namespace ColoringApp.Testing;

internal sealed class ControlledLoginMail : ILoginMail
{
    private string? latestCode;
    private int deliveries;
    public string LatestCode => Volatile.Read(ref latestCode) ?? throw new InvalidOperationException("No code was delivered.");
    public int Deliveries => Volatile.Read(ref deliveries);
    public Func<int, CancellationToken, Task>? Deliver { get; init; }

    public Task SendCodeAsync(string email, string code, CancellationToken cancellationToken)
    {
        Volatile.Write(ref latestCode, code);
        var delivery = Interlocked.Increment(ref deliveries);
        return Deliver?.Invoke(delivery, cancellationToken) ?? Task.CompletedTask;
    }
}
