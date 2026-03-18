using System;
using System.Net;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Stegosaur.Core.Probes;

public sealed class DnsProbeRunner
{
    public static async Task RunAsync(
        string host,
        TimeSpan interval,
        TimeSpan timeout,
        ChannelWriter<DnsProbeSample> output,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);

                var addresses = await Dns.GetHostAddressesAsync(host).WaitAsync(timeoutCts.Token);
                sw.Stop();

                await output.WriteAsync(
                    new DnsProbeSample(DateTimeOffset.UtcNow, host, true, "Success", sw.ElapsedMilliseconds, addresses.Length),
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                sw.Stop();
                await output.WriteAsync(
                    new DnsProbeSample(DateTimeOffset.UtcNow, host, false, "Timeout", sw.ElapsedMilliseconds, null),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                sw.Stop();
                await output.WriteAsync(
                    new DnsProbeSample(DateTimeOffset.UtcNow, host, false, ex.GetType().Name, sw.ElapsedMilliseconds, null),
                    cancellationToken);
            }

            var elapsed = DateTimeOffset.UtcNow - started;
            var delay = interval - elapsed;
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
