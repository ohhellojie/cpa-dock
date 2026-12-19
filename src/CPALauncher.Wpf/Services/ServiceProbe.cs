using System.Net.Http;

namespace CPALauncher.Services;

public readonly record struct ServiceProbe(bool Ready, string Description, int? StatusCode = null)
{
    public bool HasResponse => StatusCode.HasValue;
    public static readonly ServiceProbe Pending = new(false, "未检查");

    public static async Task<ServiceProbe> CheckAsync(HttpClient client, string? url, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(url)) return Pending;
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            return new(response.IsSuccessStatusCode,
                $"{(int)response.StatusCode} · {(response.IsSuccessStatusCode ? "响应正常" : "检查未通过")}", (int)response.StatusCode);
        }
        catch (OperationCanceledException) { return new(false, token.IsCancellationRequested ? "已取消" : "连接超时"); }
        catch (HttpRequestException error)
        {
            return new(false, error.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "域名解析失败",
                HttpRequestError.SecureConnectionError => "TLS 连接失败",
                HttpRequestError.ConnectionError => "未能连接",
                _ => "请求失败"
            });
        }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException or ArgumentException)
        {
            return new(false, "地址无效");
        }
    }
}
