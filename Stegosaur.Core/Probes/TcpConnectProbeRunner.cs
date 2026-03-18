using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Stegosaur.Core.Probes;

public sealed class TcpConnectProbeRunner
{
    public static async Task RunAsync(
        string host,
        int port,
        TimeSpan interval,
        TimeSpan timeout,
        ChannelWriter<TcpConnectProbeSample> output,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                socket.NoDelay = true;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);

                await socket.ConnectAsync(host, port, timeoutCts.Token);
                sw.Stop();

                await output.WriteAsync(
                    new TcpConnectProbeSample(DateTimeOffset.UtcNow, host, port, true, "Connected", sw.ElapsedMilliseconds),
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
                    new TcpConnectProbeSample(DateTimeOffset.UtcNow, host, port, false, "Timeout", sw.ElapsedMilliseconds),
                    cancellationToken);
            }
            catch (SocketException ex)
            {
                sw.Stop();
                await output.WriteAsync(
                    new TcpConnectProbeSample(DateTimeOffset.UtcNow, host, port, false, ex.SocketErrorCode.ToString(), sw.ElapsedMilliseconds),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                sw.Stop();
                await output.WriteAsync(
                    new TcpConnectProbeSample(DateTimeOffset.UtcNow, host, port, false, ex.GetType().Name, sw.ElapsedMilliseconds),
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
