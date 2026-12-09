using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PremiumposIntegrationApi.Services;

public sealed class OdooClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<OdooClient> _logger;
    public OdooClient(IHttpClientFactory httpClientFactory, ILogger<OdooClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<int> AuthenticateAsync(string baseUrl, string database, string login, string apiKey, CancellationToken ct)
    {
        var uid = await CallAsync(baseUrl, "/web/session/authenticate", new
        {
            db = database,
            login,
            password = apiKey
        }, ct);

        uid.TryGetProperty("uid", out var uidValue);
        var id = uidValue.GetInt32();
        if (id <= 0) throw new InvalidOperationException("Odoo authentication failed.");
        return id;
    }

    public async Task<JsonElement> ExecuteAsync(string baseUrl, int uid, string database, string apiKey,
        string model, string method, object[] args, Dictionary<string, object?>? kwargs = null, CancellationToken ct = default)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["method"] = method,
            ["args"] = args,
            ["kwargs"] = kwargs ?? new Dictionary<string, object?>()
        };

        var result = await CallAsync(baseUrl, "/web/dataset/call_kw", parameters, ct);
        return result;
    }

    private async Task<JsonElement> CallAsync(string baseUrl, string path, object parameters, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("odoo");
        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        using var request = new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/'))
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method = "call",
                id = Guid.NewGuid(),
                @params = parameters
            }), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Odoo returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out var error))
            throw new InvalidOperationException(error.GetRawText());
        var result = root.GetProperty("result").Clone();
        return result;
    }
}
