using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using Vytrix.Core;

namespace Vytrix.Services;

/// <summary>Latency statistics for one target in one phase. Lost replies are counted, not averaged.</summary>
public sealed record LatencyStats(int Sent, int Received, double Median, double P95, double Jitter, int Spikes)
{
    public double LossPct => Sent == 0 ? 0 : (Sent - Received) * 100.0 / Sent;
    public bool Any => Received > 0;

    /// <summary>
    /// Median and 95th percentile of the replies; jitter as the mean difference between consecutive replies
    /// (the RFC 3550 idea, without its smoothing); spikes are replies far above the usual
    /// (more than 3× the jitter, and at least 20 ms, over the median).
    /// </summary>
    public static LatencyStats From(IReadOnlyList<double?> rtts)
    {
        var got = rtts.Where(r => r is not null).Select(r => r!.Value).ToList();
        if (got.Count == 0) return new(rtts.Count, 0, -1, -1, 0, 0);
        var sorted = got.OrderBy(x => x).ToList();
        double Pct(double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
        double median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
        double jitter = got.Count < 2 ? 0 : got.Zip(got.Skip(1), (a, b) => Math.Abs(a - b)).Average();
        double spikeAt = median + Math.Max(20, 3 * jitter);
        return new(rtts.Count, got.Count, median, Pct(0.95), jitter, got.Count(x => x > spikeAt));
    }
}

public enum BloatGrade { APlus, A, B, C, D, F }

public sealed record NetFinding(string Title, string Detail, string Fix, bool Problem);

public sealed record NetLabReport(
    DateTime At, string Connection, bool WiFi, string RouterHost, string TargetHost, string TargetLabel,
    LatencyStats Router, LatencyStats Idle, LatencyStats? Download, LatencyStats? Upload,
    double DownMbps, double UpMbps, BloatGrade? Grade, List<NetFinding> Findings)
{
    public static string GradeText(BloatGrade g) => g switch { BloatGrade.APlus => "A+", _ => g.ToString() };
}

/// <summary>
/// Network Lab: measures ping, jitter, packet loss and lag spikes to the router and the internet, then
/// measures again while the connection is busy downloading and uploading ("bufferbloat": lag that appears
/// when something else uses the connection). The load comes from Cloudflare's public speed-test server;
/// nothing about the user is sent. Only measures; nothing is changed.
/// </summary>
public static class NetworkLab
{
    private const string DownUrl = "https://speed.cloudflare.com/__down?bytes=";
    private const string UpUrl = "https://speed.cloudflare.com/__up";
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Phase lengths. Loaded phases skip their first 2 seconds while the transfer ramps up.</summary>
    public static TimeSpan IdleTime = TimeSpan.FromSeconds(15), LoadTime = TimeSpan.FromSeconds(12);

    /// <summary>Waveform-style grade from how much the median ping rises under load.</summary>
    public static BloatGrade Grade(double addedMs) => addedMs switch
    {
        < 5 => BloatGrade.APlus,
        < 30 => BloatGrade.A,
        < 60 => BloatGrade.B,
        < 200 => BloatGrade.C,
        < 400 => BloatGrade.D,
        _ => BloatGrade.F,
    };

    public static async Task<NetLabReport> RunAsync(string? customHost, bool loadTest, IProgress<(string Phase, double Fraction)>? progress, CancellationToken ct)
    {
        var adapter = NetworkService.Adapters().FirstOrDefault(a => a.Gateways.Any(g => !g.Contains(':')));
        string router = adapter?.Gateways.First(g => !g.Contains(':')) ?? "";
        bool wifi = adapter?.Type.Contains("Wi", StringComparison.OrdinalIgnoreCase) == true || adapter?.Type.Contains("Wireless", StringComparison.OrdinalIgnoreCase) == true;
        string target = string.IsNullOrWhiteSpace(customHost) ? "1.1.1.1" : customHost.Trim();
        string targetLabel = string.IsNullOrWhiteSpace(customHost) ? "Internet (Cloudflare)" : "Your server";

        var total = IdleTime + (loadTest ? LoadTime * 2 : TimeSpan.Zero);
        var clock = Stopwatch.StartNew();
        void Report(string phase) => progress?.Report((phase, Math.Min(1, clock.Elapsed / total)));

        // Idle: router and target side by side.
        Report("Measuring your connection at rest");
        var routerTask = router.Length > 0 ? PingFor(router, IdleTime, TimeSpan.Zero, () => Report("Measuring your connection at rest"), ct) : Task.FromResult(new List<double?>());
        var idleTask = PingFor(target, IdleTime, TimeSpan.Zero, () => Report("Measuring your connection at rest"), ct);
        var routerStats = LatencyStats.From(await routerTask);
        var idle = LatencyStats.From(await idleTask);

        LatencyStats? down = null, up = null;
        double downMbps = 0, upMbps = 0;
        if (loadTest && !ct.IsCancellationRequested)
        {
            (down, downMbps) = await Loaded(target, upload: false, () => Report("Measuring while downloading"), ct);
            if (!ct.IsCancellationRequested)
                (up, upMbps) = await Loaded(target, upload: true, () => Report("Measuring while uploading"), ct);
        }

        BloatGrade? grade = null;
        if (idle.Any && (down?.Any == true || up?.Any == true))
            grade = Grade(Math.Max(down?.Any == true ? down.Median - idle.Median : 0, up?.Any == true ? up.Median - idle.Median : 0));

        var findings = Findings(router.Length > 0, wifi, routerStats, idle, down, up, grade, downMbps, upMbps);
        var report = new NetLabReport(DateTime.Now, adapter is null ? "Unknown" : $"{adapter.Name} ({adapter.Type})", wifi, router, target, targetLabel,
            routerStats, idle, down, up, downMbps, upMbps, grade, findings);
        Log.Info("netlab", $"Idle {idle.Median:0} ms (jitter {idle.Jitter:0.0}, loss {idle.LossPct:0}%), grade {(grade is { } g ? NetLabReport.GradeText(g) : "n/a")}, down {downMbps:0} Mbps, up {upMbps:0} Mbps.");
        return report;
    }

    /// <summary>Pings 5 times a second for the given time. Null = no reply within a second.</summary>
    private static async Task<List<double?>> PingFor(string host, TimeSpan length, TimeSpan skip, Action tick, CancellationToken ct)
    {
        var results = new List<double?>();
        using var ping = new Ping();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < length && !ct.IsCancellationRequested)
        {
            var at = sw.Elapsed;
            double? rtt = null;
            try
            {
                var reply = await ping.SendPingAsync(host, 1000);
                if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
            }
            catch (PingException) { }
            if (at >= skip) results.Add(rtt);
            tick();
            var wait = TimeSpan.FromMilliseconds(200) - (sw.Elapsed - at);
            if (wait > TimeSpan.Zero) { try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; } }
        }
        return results;
    }

    /// <summary>Saturates the connection (4 download or 3 upload streams) while pinging, and reports the throughput.</summary>
    private static async Task<(LatencyStats, double Mbps)> Loaded(string target, bool upload, Action tick, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        var payload = new byte[4 * 1024 * 1024];
        Random.Shared.NextBytes(payload);
        async Task Stream()
        {
            var buf = new byte[81920];
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (upload)
                    {
                        using var content = new ByteArrayContent(payload);
                        using var resp = await Http.PostAsync(UpUrl, content, stop.Token);
                        Interlocked.Add(ref bytes, payload.Length);
                    }
                    else
                    {
                        using var resp = await Http.GetAsync(DownUrl + (50 * 1024 * 1024), HttpCompletionOption.ResponseHeadersRead, stop.Token);
                        resp.EnsureSuccessStatusCode();
                        await using var s = await resp.Content.ReadAsStreamAsync(stop.Token);
                        int n;
                        while ((n = await s.ReadAsync(buf, stop.Token)) > 0) Interlocked.Add(ref bytes, n);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Log.Info("netlab", $"{(upload ? "Upload" : "Download")} stream failed: {ex.GetType().Name}");
                    try { await Task.Delay(500, stop.Token); } catch { break; }
                }
            }
        }
        var streams = Enumerable.Range(0, upload ? 3 : 4).Select(_ => Task.Run(Stream)).ToList();
        var rtts = await PingFor(target, LoadTime, TimeSpan.FromSeconds(2), tick, ct);
        double seconds = sw.Elapsed.TotalSeconds;
        stop.Cancel();
        try { await Task.WhenAll(streams); } catch { }
        double mbps = seconds <= 0 ? 0 : Interlocked.Read(ref bytes) * 8 / seconds / 1_000_000;
        return (LatencyStats.From(rtts), mbps);
    }

    /// <summary>What the numbers mean, most important first. Separate from the measuring so it can be tested.</summary>
    public static List<NetFinding> Findings(bool hasRouter, bool wifi, LatencyStats router, LatencyStats idle, LatencyStats? down, LatencyStats? up, BloatGrade? grade, double downMbps, double upMbps)
    {
        var list = new List<NetFinding>();
        bool routerBad = hasRouter && router.Any && (router.LossPct > 1 || router.Jitter > 5 || router.Spikes > 2 || router.Median > 10);
        if (hasRouter && !router.Any)
            list.Add(new("Your router didn't answer pings", "Many routers ignore ping, so the link to it couldn't be measured on its own.", "Nothing to fix if web pages load normally.", false));
        if (!idle.Any)
            list.Add(new("No replies from the internet", "The test server didn't answer any pings. Either the connection is down or something on the way blocks ping.", "Check you're online. If you typed your own server, it may ignore ping; try without it.", true));

        if (routerBad)
            list.Add(new(wifi ? "Your Wi-Fi link is unstable" : "The link to your router is unstable",
                $"Even the hop to your own router has {router.LossPct:0.#}% loss, {router.Jitter:0.0} ms jitter and {router.Spikes} spike(s) (usual {router.Median:0} ms). Everything after it inherits this.",
                wifi ? "Use an Ethernet cable if you can. Otherwise move closer to the router, use the 5 GHz or 6 GHz network, and keep other devices from streaming during games." : "Try another cable and router port. A damaged cable or a failing port often shows up exactly like this.", true));
        else if (idle.Any && (idle.LossPct > 1 || idle.Spikes > 3))
            list.Add(new("Loss or lag spikes beyond your home network",
                $"Your router link is clean, but the internet path has {idle.LossPct:0.#}% loss and {idle.Spikes} spike(s). That part is your internet provider or the route to the server.",
                "If it keeps happening, restart the modem and tell your internet provider what you see (the times and loss percentage help).", true));
        else if (wifi && idle.Any && idle.Jitter > 5)
            list.Add(new("Wi-Fi jitter", $"Ping varies by {idle.Jitter:0.0} ms on average between replies. Wi-Fi adds jitter even with a good signal.",
                "A cable removes it. On Wi-Fi, 5 GHz or 6 GHz close to the router gives the steadiest ping.", false));

        if (grade is { } g)
        {
            double added = Math.Max(down?.Any == true ? down.Median - idle.Median : 0, up?.Any == true ? up.Median - idle.Median : 0);
            string which = (down?.Median ?? 0) - idle.Median >= (up?.Median ?? 0) - idle.Median ? "downloading" : "uploading";
            if (g >= BloatGrade.C)
                list.Add(new($"Bufferbloat: grade {NetLabReport.GradeText(g)}",
                    $"Your ping rose by {added:0} ms while {which}. Whenever anyone on your network downloads, streams or uploads, games will lag like this.",
                    "Turn on Smart Queue Management (SQM), \"Smart QoS\" or \"Adaptive QoS\" in your router's settings, set to about 90% of the speeds measured here. That usually brings the grade to A. Meanwhile, pause Steam, Windows Update and cloud backups while playing.", true));
            else if (g == BloatGrade.B)
                list.Add(new("Some bufferbloat: grade B", $"Your ping rose by {added:0} ms while {which}. You'll notice a little lag when someone downloads during a game.",
                    "Router SQM / Smart QoS would remove it. Otherwise it's fine.", false));
        }

        if (list.Count == 0 && idle.Any)
            list.Add(new("Your connection is healthy", $"Steady ping ({idle.Median:0} ms, {idle.Jitter:0.0} ms jitter), no loss" + (grade is { } gg ? $", and bufferbloat grade {NetLabReport.GradeText(gg)}" : "") + ".",
                "If a game still lags, the problem is the game's server or the route to it; Windows settings can't change that.", false));
        return list;
    }
}
