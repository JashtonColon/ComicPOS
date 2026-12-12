using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ComicPos.Data;

// Square Terminal API (2026-12-11): send the card amount to the paired Square
// Terminal, then ask until the customer has paid or it was cancelled.
// Paths and body from Square's OpenAPI spec (connect-api-specification,
// version 2026-11-18): POST /v2/terminals/checkouts, GET .../{id}, POST .../{id}/cancel.
// Statuses: PENDING, IN_PROGRESS, CANCEL_REQUESTED, CANCELED, COMPLETED.
public class SquareTerminal
{
    public const string Version = "2026-11-18";
    private readonly HttpClient _http;
    private readonly string _deviceId;

    public SquareTerminal(HttpClient http, string accessToken, string deviceId, bool sandbox)
    {
        _http = http;
        _deviceId = deviceId;
        _http.BaseAddress = new Uri(sandbox ? "https://connect.squareupsandbox.com/" : "https://connect.squareup.com/");
        _http.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        _http.DefaultRequestHeaders.Add("Square-Version", Version);
    }

    public record Checkout(string Id, string Status, List<string> PaymentIds);

    // amount in dollars; Square wants cents.
    public async Task<Checkout> StartAsync(decimal amount, string note, CancellationToken ct = default)
    {
        var body = new
        {
            idempotency_key = Guid.NewGuid().ToString("N"),
            checkout = new
            {
                amount_money = new { amount = (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero), currency = "USD" },
                device_options = new { device_id = _deviceId },
                note,
            },
        };
        return await Send(HttpMethod.Post, "v2/terminals/checkouts", body, ct);
    }

    public Task<Checkout> GetAsync(string id, CancellationToken ct = default) =>
        Send(HttpMethod.Get, $"v2/terminals/checkouts/{Uri.EscapeDataString(id)}", null, ct);

    public Task<Checkout> CancelAsync(string id, CancellationToken ct = default) =>
        Send(HttpMethod.Post, $"v2/terminals/checkouts/{Uri.EscapeDataString(id)}/cancel", null, ct);

    private async Task<Checkout> Send(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body != null) req.Content = JsonContent.Create(body);
        using var resp = await _http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        JsonNode? json;
        try { json = JsonNode.Parse(text); }
        catch (JsonException) { throw new InvalidOperationException($"Square answered {(int)resp.StatusCode} with something that isn't JSON."); }
        if (!resp.IsSuccessStatusCode)
        {
            var detail = json?["errors"]?[0]?["detail"]?.GetValue<string>() ?? resp.ReasonPhrase;
            throw new InvalidOperationException($"Square: {detail}");
        }
        var c = json?["checkout"] ?? throw new InvalidOperationException("Square's answer had no checkout in it.");
        return new Checkout(
            c["id"]!.GetValue<string>(),
            c["status"]!.GetValue<string>(),
            c["payment_ids"]?.AsArray().Select(p => p!.GetValue<string>()).ToList() ?? new());
    }
}
