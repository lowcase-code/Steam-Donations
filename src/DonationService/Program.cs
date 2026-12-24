using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true).AddEnvironmentVariables();
// Telegram puts the bot token in the URL; suppress HttpClient URL logging.
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
var section = builder.Configuration.GetSection("Donation");
var options = new ServiceOptions(section["TelegramToken"] ?? "", section.GetValue<long>("AdminUserId"),
    section.GetValue<long>("AdminChatId"),
    Path.GetFullPath(section["StatePath"] ?? "../../data/service-state.json", builder.Environment.ContentRootPath),
    Path.GetFullPath(section["JournalPath"] ?? "../../data/donations.jsonl", builder.Environment.ContentRootPath));
if (!Regex.IsMatch(options.Token, @"^[0-9]+:[A-Za-z0-9_-]+$") || options.AdminUserId <= 0 || options.AdminChatId != options.AdminUserId)
    throw new InvalidOperationException("Set TelegramToken and positive AdminUserId; AdminChatId must equal AdminUserId (private chat).");
var api = section["TelegramBaseUrl"] ?? "https://api.telegram.org/";
var apiUri = new Uri(api);
if (api != "https://api.telegram.org/" && !(builder.Environment.IsEnvironment("IntegrationTest") && apiUri.IsLoopback && apiUri.Scheme == "http"))
    throw new InvalidOperationException("Custom Telegram API is allowed only on loopback in IntegrationTest.");
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<Store>();
builder.Services.AddHttpClient<Telegram>(http => {
    http.BaseAddress = apiUri;
    http.Timeout = TimeSpan.FromSeconds(40);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !apiUri.IsLoopback });
builder.Services.AddHostedService<Commands>();
builder.Services.AddHostedService<Notifications>();
var app = builder.Build();
// Eager load: corrupt state must fail startup rather than quietly lose settings or receipts.
_ = app.Services.GetRequiredService<Store>();
app.Use(async (context, next) => {
    context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
    context.Response.Headers.Pragma = "no-cache";
    context.Response.Headers.Expires = "0";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
IResult Redirect(Store store) {
    var target = store.Read(s => s.Paused ? null : s.TradeUrl);
    return target is not null && TradeLinks.Valid(target)
        ? Results.Redirect(target, permanent: false)
        : Results.Text("Приём пожертвований временно приостановлен. Попробуйте позже.", "text/plain; charset=utf-8", statusCode: 503);
}
app.MapGet("/", Redirect);
app.MapGet("/donate", Redirect);
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.Run();

record ServiceOptions(string Token, long AdminUserId, long AdminChatId, string StatePath, string JournalPath);
static class TradeLinks {
    public static bool Valid(string value) => Regex.IsMatch(value,
        @"\Ahttps://steamcommunity\.com/tradeoffer/new/\?partner=[1-9][0-9]{0,9}&token=[A-Za-z0-9_-]{8}\z") &&
        uint.TryParse(Regex.Match(value, @"partner=([0-9]+)").Groups[1].Value, out _);
}
sealed class State {
    public string? TradeUrl { get; set; }
    public bool Paused { get; set; } = true;
    public long NextUpdateId { get; set; }
    public HashSet<string> Notified { get; set; } = [];
}
sealed class Store : IDisposable {
    private readonly object gate = new();
    private readonly string path;
    private State state;
    public Store(ServiceOptions options) {
        path = options.StatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Enforce one service instance for this state file.
        InstanceLock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        state = File.Exists(path) ? JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? throw new InvalidDataException("Empty state") : new();
        if (state.Notified == null || (state.TradeUrl != null && !TradeLinks.Valid(state.TradeUrl))) throw new InvalidDataException("Invalid state");
    }
    private FileStream InstanceLock { get; }
    public void Dispose() => InstanceLock.Dispose();
    public T Read<T>(Func<State, T> read) { lock (gate) return read(state); }
    public void Write(Action<State> change) {
        lock (gate) {
            // Commit in-memory changes only once the atomic disk replacement succeeds.
            var next = JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(state))!;
            change(next);
            using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None)) {
                JsonSerializer.Serialize(stream, next);
                stream.Flush(flushToDisk: true);
            }
            File.Move(path + ".tmp", path, overwrite: true);
            state = next;
        }
    }
}
sealed class Telegram(HttpClient http, ServiceOptions options) {
    public async Task<JsonElement> Call(string method, object body, CancellationToken ct) {
        using var response = await http.PostAsJsonAsync($"./bot{options.Token}/{method}", body, ct);
        // Do not include response bodies or request URLs in exceptions/logs.
        if (!response.IsSuccessStatusCode) throw new IOException("Telegram HTTP request failed");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.GetProperty("ok").GetBoolean()) throw new IOException("Telegram API rejected request");
        return json.RootElement.GetProperty("result").Clone();
    }
    public Task<JsonElement> Send(string text, CancellationToken ct) => Call("sendMessage", new {
        chat_id = options.AdminChatId, text, link_preview_options = new { is_disabled = true }
    }, ct);
}
sealed class Commands(Telegram telegram, Store store, ServiceOptions options, ILogger<Commands> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        while (!ct.IsCancellationRequested) {
            try {
                var updates = await telegram.Call("getUpdates", new {
                    offset = store.Read(s => s.NextUpdateId), timeout = 25, allowed_updates = new[] { "message" }
                }, ct);
                foreach (var update in updates.EnumerateArray()) {
                    var id = update.GetProperty("update_id").GetInt64();
                    if (update.TryGetProperty("message", out var message) && Authorized(message) &&
                        !message.TryGetProperty("forward_origin", out _) && !message.TryGetProperty("via_bot", out _)) {
                        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - message.GetProperty("date").GetInt64();
                        if (age is >= -30 and <= 300 && message.TryGetProperty("text", out var text))
                            await Handle(text.GetString() ?? "", ct);
                    }
                    store.Write(s => s.NextUpdateId = id + 1);
                }
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning("Telegram commands unavailable ({FailureType}); retrying in 5 seconds.", error.GetType().Name); await Task.Delay(5000, ct); }
        }
    }
    private bool Authorized(JsonElement m) => m.TryGetProperty("from", out var from) &&
        from.GetProperty("id").GetInt64() == options.AdminUserId &&
        m.GetProperty("chat").GetProperty("id").GetInt64() == options.AdminChatId &&
        m.GetProperty("chat").GetProperty("type").GetString() == "private";
    private async Task Handle(string text, CancellationToken ct) {
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var command = parts.FirstOrDefault()?.ToLowerInvariant();
        string reply;
        switch (command) {
            case "/setlink":
                if (parts.Length != 2 || !TradeLinks.Valid(parts[1].Trim())) {
                    reply = "Используйте /setlink https://steamcommunity.com/tradeoffer/new/?partner=123&token=abcdefgh"; break;
                }
                var url = parts[1].Trim();
                store.Write(s => { s.TradeUrl = url; s.Paused = false; });
                reply = "Ссылка обновлена, редирект включён:\n" + url; break;
            case "/pause":
                store.Write(s => s.Paused = true);
                reply = "Редирект приостановлен. ASF продолжает обрабатывать входящие обмены; /pause отключает только публичную ссылку."; break;
            case "/resume":
                if (store.Read(s => s.TradeUrl) == null) { reply = "Сначала задайте адрес через /setlink."; break; }
                store.Write(s => s.Paused = false);
                reply = "Редирект включён."; break;
            case "/link":
            case "/status":
                reply = store.Read(s => (s.Paused ? "Редирект выключен" : "Редирект включён") + "\n" + (s.TradeUrl ?? "Адрес не задан") + "\nЭто состояние ссылки, а не проверка Steam-аккаунта."); break;
            default:
                reply = "/setlink URL — новый адрес и включение\n/link — текущий адрес\n/pause — отключить редирект\n/resume — включить\n/status — состояние ссылки"; break;
        }
        await telegram.Send(reply, ct);
    }
}
sealed class Notifications(Telegram telegram, Store store, ServiceOptions options, ILogger<Notifications> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken ct) {
        while (!ct.IsCancellationRequested) {
            try {
                if (File.Exists(options.JournalPath)) {
                    using var stream = new FileStream(options.JournalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    string? line;
                    while ((line = await reader.ReadLineAsync(ct)) != null) {
                        Receipt? receipt;
                        try { receipt = JsonSerializer.Deserialize<Receipt>(line); }
                        catch (JsonException) { continue; }
                        if (receipt is not { Status: "accepted_by_asf", ItemCount: > 0 } ||
                            string.IsNullOrWhiteSpace(receipt.BotName) || !ulong.TryParse(receipt.TradeOfferId, NumberStyles.None, CultureInfo.InvariantCulture, out var trade) || trade == 0) continue;
                        var key = receipt.BotName + ":" + receipt.TradeOfferId;
                        if (store.Read(s => s.Notified.Contains(key))) continue;
                        await telegram.Send($"Пожертвование принято ASF\nБот: {receipt.BotName}\nПредметов: {receipt.ItemCount}\nОбмен: {receipt.TradeOfferId}\nhttps://steamcommunity.com/tradeoffer/{receipt.TradeOfferId}/\nВремя: {receipt.ObservedAt:O}\nОкончательное поступление и удержания проверьте в Steam.", ct);
                        store.Write(s => s.Notified.Add(key));
                        await Task.Delay(1100, ct);
                    }
                }
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { log.LogWarning("Donation notifications unavailable; unsent records remain queued in the journal."); }
            await Task.Delay(3000, ct);
        }
    }
}
record Receipt(string BotName, string TradeOfferId, DateTimeOffset ObservedAt, long ItemCount, string Status);
