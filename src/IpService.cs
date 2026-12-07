using System.Net.Http;
using System.Text.Json;

namespace AgentCliHud;

/// <summary>Fetches IP, countryCode, and city via reused HttpClient with multi-provider fallback.</summary>
public static class IpService
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Agent-CLI-Hud/1.0");
        return c;
    }

    public static async Task<IpInfo> FetchAsync(CancellationToken ct = default)
    {
        var r = await TryIpApiAsync(ct);
        if (r.Ok) return r;
        r = await TryIpWhoIsAsync(ct);
        if (r.Ok) return r;
        return await TryIpInfoAsync(ct);
    }

    static async Task<IpInfo> TryIpApiAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(8000);
            var json = await Http.GetStringAsync("http://ip-api.com/json/?lang=zh-CN", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("status", out var st) && st.GetString() == "success")
                return new IpInfo
                {
                    Ok = true,
                    CountryCode = r.TryGetProperty("countryCode", out var cc) ? cc.GetString() ?? "" : "",
                    Ip = r.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "",
                    City = r.TryGetProperty("city", out var c) ? c.GetString() ?? "" : ""
                };
        }
        catch { }
        return new IpInfo();
    }

    static async Task<IpInfo> TryIpWhoIsAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(8000);
            var json = await Http.GetStringAsync("https://ipwho.is/?lang=zh-CN", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
                return new IpInfo
                {
                    Ok = true,
                    CountryCode = r.TryGetProperty("country_code", out var cc) ? cc.GetString() ?? "" : "",
                    Ip = r.TryGetProperty("ip", out var q) ? q.GetString() ?? "" : "",
                    City = r.TryGetProperty("city", out var c) ? c.GetString() ?? "" : ""
                };
        }
        catch { }
        return new IpInfo();
    }

    static async Task<IpInfo> TryIpInfoAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(8000);
            var json = await Http.GetStringAsync("https://ipinfo.io/json", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("ip", out var q) && !string.IsNullOrEmpty(q.GetString()))
                return new IpInfo
                {
                    Ok = true,
                    CountryCode = r.TryGetProperty("country", out var cc) ? cc.GetString() ?? "" : "",
                    Ip = q.GetString() ?? "",
                    City = r.TryGetProperty("city", out var c) ? c.GetString() ?? "" : ""
                };
        }
        catch { }
        return new IpInfo();
    }
}
