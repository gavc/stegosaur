using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Stegosaur.Core.Probes;

public sealed class PingProbeRunner
{
    public static async Task RunAsync(
        IReadOnlyList<IPAddress> targets,
        TimeSpan interval,
        TimeSpan timeout,
        ChannelWriter<PingProbeSample> output,
        CancellationToken cancellationToken,
        int? maxPings = null)
    {
        if (targets.Count == 0)
        {
            return;
        }

        using var ping = new Ping();
        var payload = Array.Empty<byte>();
        int iteration = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (maxPings.HasValue && iteration >= maxPings.Value)
            {
                break;
            }
            iteration++;

            var started = DateTimeOffset.UtcNow;

            foreach (var target in targets)
            {
                PingReply? reply = null;
                try
                {
                    reply = await ping.SendPingAsync(target, (int)timeout.TotalMilliseconds, payload).WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    await output.WriteAsync(
                        new PingProbeSample(DateTimeOffset.UtcNow, target, false, ex.GetType().Name, null),
                        cancellationToken);
                    continue;
                }

                var success = reply.Status == IPStatus.Success;
                long? rtt = success ? reply.RoundtripTime : null;
                await output.WriteAsync(
                    new PingProbeSample(DateTimeOffset.UtcNow, target, success, reply.Status.ToString(), rtt),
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
