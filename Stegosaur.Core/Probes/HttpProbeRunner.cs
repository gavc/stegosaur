using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Stegosaur.Core.Probes;

public sealed class HttpProbeRunner
{
    // Measure a fresh request to response headers for each sample.
    // A new handler/client avoids reusing an existing TCP/TLS connection across iterations.
    public static async Task RunAsync(
        string url,
        TimeSpan interval,
        TimeSpan timeout,
        ChannelWriter<HttpProbeSample> output,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                using var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.Zero,
                    PooledConnectionIdleTimeout = TimeSpan.Zero,
                    MaxConnectionsPerServer = 1,
                };
                using var http = new HttpClient(handler)
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                };
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.ConnectionClose = true;
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                sw.Stop();

                // Treat successful and redirect responses as healthy.
                var success = (int)resp.StatusCode >= 200 && (int)resp.StatusCode < 400;
                
                await output.WriteAsync(
                    new HttpProbeSample(DateTimeOffset.UtcNow, url, success, resp.ReasonPhrase ?? "HTTP", (int)resp.StatusCode, sw.ElapsedMilliseconds),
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
                    new HttpProbeSample(DateTimeOffset.UtcNow, url, false, "Timeout", null, sw.ElapsedMilliseconds),
                    cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                sw.Stop();
                await output.WriteAsync(
                    new HttpProbeSample(DateTimeOffset.UtcNow, url, false, ex.GetType().Name, null, sw.ElapsedMilliseconds),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                sw.Stop();
                await output.WriteAsync(
                    new HttpProbeSample(DateTimeOffset.UtcNow, url, false, ex.GetType().Name, null, sw.ElapsedMilliseconds),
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
