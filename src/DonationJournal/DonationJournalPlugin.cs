using System.Composition;
using System.Text;
using System.Text.Json;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Exchange;

[Export(typeof(IPlugin))]
public sealed class DonationJournalPlugin : IBotTradeOfferResults {
    public string Name => "DonationJournal";
    public Version Version => new(0, 2, 0);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private string JournalPath => Environment.GetEnvironmentVariable("DONATIONS_JOURNAL_PATH")
        ?? Path.Combine(AppContext.BaseDirectory, "donations.jsonl");
    public Task OnLoaded() => Task.CompletedTask;
    public static string[] BuildRecords(string botName, IReadOnlyCollection<ParseTradeResult> tradeResults) =>
        tradeResults.Where(t => t.Result == ParseTradeResult.EResult.Accepted &&
            t.ItemsToGive is { Count: 0 } && t.ItemsToReceive is { Count: > 0 })
            .Select(t => JsonSerializer.Serialize(new {
                BotName = botName, TradeOfferId = t.TradeOfferID.ToString(),
                ObservedAt = DateTimeOffset.UtcNow,
                ItemCount = t.ItemsToReceive!.Sum(i => (long)i.Amount),
                Status = "accepted_by_asf"
            })).ToArray();
    public async Task OnBotTradeOfferResults(Bot bot, IReadOnlyCollection<ParseTradeResult> tradeResults) {
        var records = BuildRecords(bot.BotName, tradeResults);
        if (records.Length == 0) return;
        await Gate.WaitAsync();
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(JournalPath))!);
            // Flush to disk; the notification worker deduplicates by bot + trade offer.
            await using var stream = new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
            foreach (var record in records) await stream.WriteAsync(Encoding.UTF8.GetBytes(record + "\n"));
            await stream.FlushAsync();
            stream.Flush(flushToDisk: true);
        } finally { Gate.Release(); }
    }
}
