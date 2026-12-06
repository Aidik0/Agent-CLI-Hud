using System.Net.Http;
using System.Text.Json;

namespace AgentCliHud;

/// <summary>Fetches IP, countryCode, and city via reused HttpClient (no child process).</summary>
public static class IpService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<IpInfo> FetchAsync(CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(12000);
            var json = await Http.GetStringAsync("http://ip-api.com/json/?lang=zh-CN", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("status", out var st) && st.GetString() == "success")
                return new IpInfo
                {
                    Ok = true,
                    CountryCode = r.GetProperty("countryCode").GetString() ?? "",
                    Ip = r.GetProperty("query").GetString() ?? "",
                    City = r.GetProperty("city").GetString() ?? ""
                };
        }
        catch { }
        return new IpInfo();
    }
}
