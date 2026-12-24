using System.Reflection;
using System.Text.Json;
using ArchiSteamFarm.Steam.Data;
using ArchiSteamFarm.Steam.Exchange;

// Real pinned ASF data types; no ASF process, Steam session or external calls.
var asset = new Asset(570, 2, 1, 3);
var constructor = typeof(ParseTradeResult).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
ParseTradeResult Trade(ulong id, ParseTradeResult.EResult result, Asset[]? give, Asset[]? receive) =>
    (ParseTradeResult)constructor.Invoke([id, result, false, give, receive]);
var records = DonationJournalPlugin.BuildRecords("DonationBot", [
    Trade(1, ParseTradeResult.EResult.Accepted, [], [asset]),
    Trade(2, ParseTradeResult.EResult.Accepted, [asset], [asset]),
    Trade(3, ParseTradeResult.EResult.Accepted, [], []),
    Trade(4, ParseTradeResult.EResult.Rejected, [], [asset]),
    Trade(5, ParseTradeResult.EResult.TryAgain, [], [asset]),
    Trade(6, ParseTradeResult.EResult.Accepted, null, [asset]),
    Trade(7, ParseTradeResult.EResult.Accepted, [], null)
]);
if (records.Length != 1) throw new Exception("Only accepted, nonempty, give-nothing donations may be recorded");
using var json = JsonDocument.Parse(records[0]);
if (json.RootElement.GetProperty("TradeOfferId").GetString() != "1" ||
    json.RootElement.GetProperty("ItemCount").GetInt64() != 3 ||
    json.RootElement.GetProperty("Status").GetString() != "accepted_by_asf") throw new Exception("Incorrect receipt");
Console.WriteLine("PASS donation receipts: accepted only, bot gives zero, receives > 0; outgoing, empty, rejected, retried and unknown payloads excluded (real ASF types)");
