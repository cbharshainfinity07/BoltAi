using System.Net.Http;
using Serilog;

namespace Bolt.Shell.Core;

/// <summary>
/// GET over a bad road. On 2026-12-26 one packet in five to the weather service got lost (none to anywhere else), and a lost packet costs a
/// connection one to three seconds: the first weather answer took 4 to 13 s. So the same small question goes out again on a new connection after
/// a moment, up to four times, and the first answer counts.
/// </summary>
public static class SteadyHttp
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromMinutes(4) }) { Timeout = Timeout.InfiniteTimeSpan };
    static readonly int[] After = [0, 350, 900, 1800];

    public static Task<string> GetAsync(string url, int seconds = 12) => FirstAsync((_, stop) => Http.GetStringAsync(url, stop), After, seconds);

    /// <summary>Starts the tries one after another and returns the first that works; throws the last error when none does.</summary>
    public static async Task<string> FirstAsync(Func<int, CancellationToken, Task<string>> ask, int[] after, int seconds)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var running = new List<Task<string>>();
        int next = 0;
        Exception? last = null;
        try
        {
            while (true)
            {
                if (next < after.Length && (running.Count == 0 || clock.ElapsedMilliseconds >= after[next])) { running.Add(ask(next, stop.Token)); next++; }
                var wait = next < after.Length ? Task.Delay((int)Math.Max(1, after[next] - clock.ElapsedMilliseconds), stop.Token) : Task.Delay(Timeout.Infinite, stop.Token);
                var done = await Task.WhenAny(running.Append(wait));
                if (done == wait) { if (stop.IsCancellationRequested) throw last ?? new TaskCanceledException("No answer in time"); continue; }
                var answer = (Task<string>)done;
                if (answer.IsCompletedSuccessfully)
                {
                    if (clock.ElapsedMilliseconds > 2500) Log.Information("Http: answered on try {N} after {Ms} ms", next, clock.ElapsedMilliseconds);
                    return answer.Result;
                }
                last = answer.Exception?.InnerException ?? new TaskCanceledException("No answer in time");
                running.Remove(answer);
                // the server itself said no: asking again changes nothing
                if (last is HttpRequestException { StatusCode: { } code } && (int)code is >= 400 and < 500) throw last;
                if (running.Count == 0 && next >= after.Length) throw last;
            }
        }
        finally
        {
            stop.Cancel();
            foreach (var t in running) _ = t.ContinueWith(x => x.Exception, TaskScheduler.Default);      // the losers' errors were seen
        }
    }
}
