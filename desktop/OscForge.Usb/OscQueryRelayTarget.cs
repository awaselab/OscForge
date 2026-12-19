namespace Oscforge.Usb;

/// <summary>
/// Keeps a running relay pointed at one OSCQuery service, identified only by its exact instance name.
/// The service is searched for again every <see cref="CheckInterval"/>; a changed UDP endpoint is applied.
/// When the service is missing (or ambiguous) in two consecutive searches the relay pauses, and searches
/// repeat every <see cref="RetryInterval"/> until the same name returns. Another service is never used.
/// </summary>
public sealed class OscQueryRelayTarget : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource stop = new();

    public OscQueryRelayTarget(OscUdpRelay relay, string serviceName,
        Func<CancellationToken, Task<OscQuerySearchResult>> search)
        : this(relay, serviceName, search, CheckInterval, RetryInterval)
    {
    }

    internal OscQueryRelayTarget(OscUdpRelay relay, string serviceName,
        Func<CancellationToken, Task<OscQuerySearchResult>> search, TimeSpan checkInterval, TimeSpan retryInterval)
    {
        Completion = RunAsync(relay, serviceName, search, checkInterval, retryInterval, stop.Token);
    }

    internal Task Completion { get; }

    private static async Task RunAsync(OscUdpRelay relay, string serviceName,
        Func<CancellationToken, Task<OscQuerySearchResult>> search, TimeSpan checkInterval, TimeSpan retryInterval,
        CancellationToken cancellationToken)
    {
        var misses = 0;
        try
        {
            while (true)
            {
                await Task.Delay(misses == 0 ? checkInterval : retryInterval, cancellationToken);
                OscQueryService? service;
                try { service = OscQueryDiscovery.FindByName((await search(cancellationToken)).Services, serviceName); }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                    ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
                {
                    service = null;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (service is not null)
                {
                    misses = 0;
                    if (!service.Target.Equals(relay.Target))
                        relay.Retarget(service.Target);
                }
                else if (++misses >= 2)
                    relay.Retarget(null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    // The token stays readable by the running loop, so the source is cancelled but not disposed.
    public void Dispose() => stop.Cancel();
}
