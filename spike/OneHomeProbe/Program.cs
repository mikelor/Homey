// R0 spike probe: read-only calls to OneHome using the buyers' magic link.
// Throwaway code. Never prints tokens or personal values; raw responses go to spike/raw/ (git-ignored).
//
// Usage (from repo root, after loading .env):  dotnet run --project spike/OneHomeProbe -- <stage> [--portal-headers]
//   stage 1: exchange the magic link for a session token (checkToken); print shape and lifetime only
//   stage 2: + read the saved search and its listings (few requests)
//   stage 3: + read detail for the first 2 listings
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length > 0 && args[0] == "client")
{
    // Smoke test of the real Homey.Connectors client (live, read-only, counts only).
    var link0 = Environment.GetEnvironmentVariable("OneHome__MagicLink") ?? "";
    using var h0 = new HttpClient();
    var c0 = new Homey.Connectors.OneHome.OneHomeClient(h0, new Homey.Connectors.OneHome.OneHomeOptions { MagicLink = link0 });
    var homes = await c0.GetFavoritesAsync();
    Console.WriteLine($"Favorites: {homes.Count} (distinct MLS: {homes.Select(x => x.MlsNumber).Distinct().Count()})");
    foreach (var g in homes.GroupBy(x => x.Availability)) Console.WriteLine($"  {g.Key}: {g.Count()}");
    var d0 = await c0.GetListingDetailAsync(homes[0].Id);
    Console.WriteLine($"Detail: hoaFees={d0.HoaFees.Count}, monthlyEquivalent={d0.HoaMonthlyEquivalent:F2}, oneHomeTotal={d0.OneHomeMonthlyHoaTotal}, tax={d0.TaxAnnualAmount}, year={d0.YearBuilt}");
    return 0;
}
var stage = args.Length > 0 && int.TryParse(args[0], out var s) ? s : 1;
var portalHeaders = args.Contains("--portal-headers");
var rawDir = Path.Combine(FindRoot(), "spike", "raw");
Directory.CreateDirectory(rawDir);
if (stage == 8)
{
    // Session-token lifetime check: reuse the saved session token (no new exchange), one cheap read.
    var sessPath = Path.Combine(rawDir, "session.txt");
    if (!File.Exists(sessPath)) { Console.WriteLine("No saved session. Run stage 1 first."); return 2; }
    var lines = File.ReadAllLines(sessPath);
    var savedAt = DateTimeOffset.Parse(lines[0]);
    var tok = lines[1];
    var gid = JsonNode.Parse(File.ReadAllText(Path.Combine(rawDir, "checktoken.json")))!["groupID"]!.ToString();
    using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    h.DefaultRequestHeaders.UserAgent.ParseAdd("Homey-R0-spike/0.1 (personal read-only)");
    using var rq = new HttpRequestMessage(HttpMethod.Post, "https://services.onehome.com/graphql") { Content = new StringContent(new JsonObject { ["operationName"] = "Age", ["query"] = "query Age($g: String!) { listingSentimentsSorted(groupId: $g, isFavorite: true, browseParameter: { pageInput: { pageNum: 0, size: 1 } }) { pageInfo { totalElements } } }", ["variables"] = new JsonObject { ["g"] = gid } }.ToJsonString(), Encoding.UTF8, "application/json") };
    rq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
    using var rs = await h.SendAsync(rq);
    var txt = await rs.Content.ReadAsStringAsync();
    var ok = rs.IsSuccessStatusCode && !txt.Contains("\"errors\"");
    var line = $"{DateTimeOffset.UtcNow:u} age={(DateTimeOffset.UtcNow - savedAt).TotalHours:F1}h HTTP {(int)rs.StatusCode} {(ok ? "OK" : "FAILED: " + (txt.Length > 120 ? txt[..120] : txt))}";
    Console.WriteLine(line);
    File.AppendAllText(Path.Combine(rawDir, "session-checks.log"), line + Environment.NewLine);
    return ok ? 0 : 1;
}

var link = Environment.GetEnvironmentVariable("OneHome__MagicLink");
if (string.IsNullOrWhiteSpace(link)) { Console.WriteLine("OneHome__MagicLink is not set. Run via local-env.ps1 (dot-sourced)."); return 2; }

string? emailToken = null;
if (Uri.TryCreate(link, UriKind.Absolute, out var uri))
{
    foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
        var kv = part.Split('=', 2);
        if (kv[0] == "token" && kv.Length == 2) emailToken = Uri.UnescapeDataString(kv[1]);
    }
    Console.WriteLine($"Link host: {uri.Host}; has token param: {emailToken is not null}");
}
else emailToken = link.Trim();
if (string.IsNullOrEmpty(emailToken)) { Console.WriteLine("No token found in the link."); return 2; }
Console.WriteLine($"Token segments: {emailToken.Split('.').Length}, length: {emailToken.Length}");

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("Homey-R0-spike/0.1 (personal read-only)");
http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
if (portalHeaders)
{
    http.DefaultRequestHeaders.Add("Origin", "https://portal.onehome.com");
    http.DefaultRequestHeaders.Add("Referer", "https://portal.onehome.com/");
}
Console.WriteLine($"Headers: honest User-Agent; portal Origin/Referer: {portalHeaders}");

// ---- Stage 1: exchange ----
var (status, body) = await Post("https://services.onehome.com/api/authentication/checkToken", new JsonObject { ["emailToken"] = emailToken }, null);
Console.WriteLine($"checkToken -> HTTP {status}");
if (status is < 200 or >= 300) { Console.WriteLine(Truncate(body)); Save("checktoken-error.txt", Redact(body)); return 1; }

var tokenJson = JsonNode.Parse(body)!.AsObject();
Console.WriteLine("checkToken response keys: " + string.Join(", ", tokenJson.Select(k => k.Key)));
var session = tokenJson["sessionToken"]?.GetValue<string>();
var groupId = tokenJson["groupID"]?.ToString();
var savedSearchId = tokenJson["savedSearchID"]?.ToString();
Console.WriteLine($"Has sessionToken: {session is not null}; groupID: {groupId is not null}; savedSearchID: {savedSearchId is not null}");
foreach (var k in new[] { "sessionToken", "rumToken", "email" }) if (tokenJson.ContainsKey(k)) tokenJson[k] = "<redacted>";
Save("checktoken.json", tokenJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
if (session is null) return 1;
File.WriteAllLines(Path.Combine(rawDir, "session.txt"), new[] { DateTimeOffset.UtcNow.ToString("o"), session });
DescribeJwt(session);
if (stage == 9)
{
    // Look up unmatched spreadsheet homes by address, then read their status. Prints nicknames, not addresses.
    var input = JsonNode.Parse(File.ReadAllText(Path.Combine(rawDir, "lookup-input.json")))!.AsArray();
    var results = new JsonArray();
    foreach (var row in input)
    {
        await Task.Delay(1000);
        var addr = row!["address"]!.ToString(); var mls = row["mls"]!.ToString(); var nick = row["name"]!.ToString();
        var sug = await Gql(("ListingSuggestionsSearch", "query ListingSuggestionsSearch($browseParameter: String!, $groupId: String) { listingSuggestionsSearch(browseParameter: $browseParameter, groupId: $groupId) { id listingId streetNumber streetName city listPrice } }"),
            new JsonObject { ["browseParameter"] = addr, ["groupId"] = groupId });
        var hits = sug?["data"]?["listingSuggestionsSearch"]?.AsArray() ?? new JsonArray();
        var hit = hits.FirstOrDefault(h => h?["listingId"]?.ToString() == mls) ?? hits.FirstOrDefault();
        var mlsMatch = hit is not null && hit["listingId"]?.ToString() == mls;
        string st = "-", change = "-";
        if (hit is not null)
        {
            await Task.Delay(1000);
            var d = await Gql(Queries.ListingById, new JsonObject { ["listingId"] = hit["id"]!.ToString(), ["groupId"] = groupId, ["savedSearchId"] = savedSearchId, ["suppressEvent"] = true });
            var p = d?["data"]?["listingDetail"]?["property"];
            st = p?["StandardStatus"]?.ToString() ?? "-"; change = $"{p?["MajorChangeType"]} @ {p?["MajorChangeTimestamp"]}";
        }
        Console.WriteLine($"{row["sheet"],-9} {nick,-26} suggestions={hits.Count} found={(hit is not null)} mlsMatch={mlsMatch} status={st} change={change}");
        results.Add(new JsonObject { ["nick"] = nick, ["found"] = hit is not null, ["mlsMatch"] = mlsMatch, ["status"] = st });
    }
    Save("lookup-results.json", results.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}
if (stage == 7)
{
    // Paging check (pages of 10) and a full detail pass over the favorites with multi-HOA fields.
    var allIds = new List<string>();
    var totalPages = 1;
    for (var page = 0; page < Math.Min(totalPages, 6); page++)
    {
        await Task.Delay(1000);
        var pg = await Gql(("FavPage", "query FavPage($groupId: String!, $isFavorite: Boolean, $browseParameter: BrowseParameter) { listingSentimentsSorted(groupId: $groupId, isFavorite: $isFavorite, browseParameter: $browseParameter) { pageInfo { totalElements totalPages pageNumber pageSize } listings { id } } }"),
            new JsonObject { ["groupId"] = groupId, ["isFavorite"] = true, ["browseParameter"] = new JsonObject { ["pageInput"] = new JsonObject { ["pageNum"] = page, ["size"] = 10 } } });
        if (pg is null) return 1;
        var set = pg["data"]?["listingSentimentsSorted"];
        var got = set?["listings"]?.AsArray().Select(x => x!["id"]!.ToString()).ToList() ?? new();
        Console.WriteLine($"page {page}: returned {got.Count}; pageInfo total={set?["pageInfo"]?["totalElements"]} pages={set?["pageInfo"]?["totalPages"]}");
        allIds.AddRange(got);
        totalPages = int.TryParse(set?["pageInfo"]?["totalPages"]?.ToString(), out var tp) ? tp : 1;
    }
    Console.WriteLine($"Paged ids: {allIds.Count}, distinct: {allIds.Distinct().Count()}");
    if (args.Contains("--no-details")) return 0;

    const string detailQuery = "query ListingFull($listingId: String!, $groupId: String!, $savedSearchId: String, $suppressEvent: Boolean = true) { listingDetail(listingId: $listingId, groupId: $groupId, savedSearchId: $savedSearchId, suppressEvent: $suppressEvent) { id property { ListingId StandardStatus ListPrice PreviousListPrice MajorChangeType MajorChangeTimestamp YearBuilt AssociationYN AssociationName AssociationFee AssociationFeeFrequency AssociationName2 AssociationFee2 AssociationFee2Frequency AssociationFee3 AssociationFee3Frequency TaxAnnualAmount TaxYear TaxAssessedValue } customProperty { AssociationFeeTotal AssociationFeeTotalFrequency AdditionalFee AdditionalFeeFrequency AdditionalFeeDescription MembershipFee MembershipFeeFrequency } } }";
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var details = new JsonArray();
    int h1 = 0, h2 = 0, h3 = 0, total = 0, tax = 0, taxYear = 0, addl = 0, mem = 0, feeTot = 0, yn = 0;
    foreach (var id in allIds.Distinct())
    {
        await Task.Delay(1000);
        var d = await Gql(("ListingFull", detailQuery), new JsonObject { ["listingId"] = id, ["groupId"] = groupId, ["savedSearchId"] = savedSearchId, ["suppressEvent"] = true });
        if (d is null) return 1;
        var ld = d["data"]?["listingDetail"]; if (ld is null) { Console.WriteLine("  (no detail)"); continue; }
        details.Add(JsonNode.Parse(ld.ToJsonString()));
        var p = ld["property"]; var c = ld["customProperty"];
        bool Has(JsonNode? n) => n is not null && n.ToString() != "" && n.ToString() != "0" && n.ToString() != "0.0";
        total++; if (Has(p?["AssociationFee"])) h1++; if (Has(p?["AssociationFee2"])) h2++; if (Has(p?["AssociationFee3"])) h3++;
        if (Has(p?["TaxAnnualAmount"])) tax++; if (Has(p?["TaxYear"])) taxYear++; if (Has(c?["AdditionalFee"])) addl++; if (Has(c?["MembershipFee"])) mem++; if (Has(c?["AssociationFeeTotal"])) feeTot++; if (p?["AssociationYN"]?.ToString() == "true") yn++;
        Console.WriteLine($"  hoa1={p?["AssociationFee"]}/{p?["AssociationFeeFrequency"]} hoa2={p?["AssociationFee2"]}/{p?["AssociationFee2Frequency"]} hoa3={p?["AssociationFee3"]}/{p?["AssociationFee3Frequency"]} total={c?["AssociationFeeTotal"]}/{c?["AssociationFeeTotalFrequency"]} addl={c?["AdditionalFee"]}/{c?["AdditionalFeeFrequency"]} member={c?["MembershipFee"]} tax={p?["TaxAnnualAmount"]}/{p?["TaxYear"]} yn={p?["AssociationYN"]}");
    }
    sw.Stop();
    Save("favorites-detail.json", details.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Details: {total}; hoa1={h1} hoa2={h2} hoa3={h3} assocYN={yn} feeTotal={feeTot} additionalFee={addl} membership={mem} tax={tax} taxYear={taxYear}; elapsed {sw.Elapsed.TotalSeconds:F0}s (includes 1s pacing per call)");
    return 0;
}
if (stage == 6)
{
    // Favorites probe: listings the buyers liked ("sentiments"), read-only.
    foreach (var like in new[] { true, false })
    {
        await Task.Delay(1000);
        var sent = await Gql(("Sentiments", "query Sentiments($groupId: String!, $type: Boolean, $pageInput: PageInput) { listingSentiments(groupId: $groupId, type: $type, pageInput: $pageInput) { id pageInfo { totalElements totalPages pageNumber pageSize } listing { listingId affinity agentRecommendation agentExclude timestamp createdBy { id } updatedBy { id } } } }"),
            new JsonObject { ["groupId"] = groupId, ["type"] = like, ["pageInput"] = new JsonObject { ["pageNum"] = 0, ["size"] = 50 } });
        if (sent is null) return 1;
        Save($"sentiments-{(like ? "true" : "false")}.json", sent.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var node = sent["data"]?["listingSentiments"];
        var items = node?["listing"]?.AsArray() ?? new JsonArray();
        Console.WriteLine($"type={like}: total={node?["pageInfo"]?["totalElements"]}, returned={items.Count}, affinity values: {string.Join("/", items.Select(i => i?["affinity"]?.ToString()).Distinct())}, agentRecommendation true: {items.Count(i => i?["agentRecommendation"]?.ToString() == "true")}, agentExclude true: {items.Count(i => i?["agentExclude"]?.ToString() == "true")}, distinct creators: {items.Select(i => i?["createdBy"]?["id"]?.ToString()).Distinct().Count()}");
        var ts = items.Select(i => i?["timestamp"]?.ToString()).Where(x => x is not null).OrderBy(x => x).ToList();
        if (ts.Count > 0) Console.WriteLine($"  timestamps {ts.First()} .. {ts.Last()}");
    }
    await Task.Delay(1000);
    var fav = await Gql(("FavSorted", "query FavSorted($groupId: String!, $isFavorite: Boolean, $browseParameter: BrowseParameter) { listingSentimentsSorted(groupId: $groupId, isFavorite: $isFavorite, browseParameter: $browseParameter) { pageInfo { totalElements totalPages pageNumber pageSize } listings { id property { ListingId StandardStatus ListPrice PreviousListPrice MajorChangeType MajorChangeTimestamp StreetNumber StreetName City } } } }"),
        new JsonObject { ["groupId"] = groupId, ["isFavorite"] = true, ["browseParameter"] = new JsonObject { ["pageInput"] = new JsonObject { ["pageNum"] = 0, ["size"] = 50 } } });
    if (fav is null) return 1;
    Save("favorites-sorted.json", fav.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    var fl = fav["data"]?["listingSentimentsSorted"]?["listings"]?.AsArray() ?? new JsonArray();
    Console.WriteLine($"listingSentimentsSorted(isFavorite=true): total={fav["data"]?["listingSentimentsSorted"]?["pageInfo"]?["totalElements"]}, returned={fl.Count}");
    foreach (var c in fl) { var p = c?["property"]; Console.WriteLine($"  {p?["StandardStatus"],-12} price={p?["ListPrice"]} prev={p?["PreviousListPrice"]} change={p?["MajorChangeType"]} @ {p?["MajorChangeTimestamp"]}"); }
    return 0;
}
if (stage == 5)
{
    // Targeted type introspection for the sentiment (like/favorite) operations.
    string Ref(JsonNode? t) => t is null ? "?" : t["kind"]?.GetValue<string>() switch
    {
        "NON_NULL" => Ref(t["ofType"]) + "!", "LIST" => "[" + Ref(t["ofType"]) + "]", _ => t["name"]?.GetValue<string>() ?? "?"
    };
    const string tr = "kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name } } } }";
    foreach (var name in new[] { "Query", "ListingSentiments", "ListingSentimentDetail", "BrowseParameter", "PageInput" })
    {
        await Task.Delay(1000);
        var r = await Gql(("TypeProbe", $"query TypeProbe {{ __type(name: \"{name}\") {{ name kind fields {{ name args {{ name type {{ {tr} }} }} type {{ {tr} }} }} inputFields {{ name type {{ {tr} }} }} }} }}"), new JsonObject());
        if (r is null) return 1;
        Save($"type-{name}.json", r.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var t = r["data"]?["__type"];
        foreach (var f in t?["fields"]?.AsArray() ?? new JsonArray())
        {
            var fname = f!["name"]!.GetValue<string>();
            if (name == "Query" && !fname.StartsWith("listingSentiment") && !fname.StartsWith("listingsSentiment") && fname != "listingNotes") continue;
            var a = string.Join(", ", f["args"]!.AsArray().Select(x => x!["name"] + ": " + Ref(x["type"])));
            Console.WriteLine($"{name}.{fname}({a}): {Ref(f["type"])}");
        }
        foreach (var f in t?["inputFields"]?.AsArray() ?? new JsonArray())
            Console.WriteLine($"{name}.{f!["name"]}: {Ref(f["type"])}");
    }
    return 0;
}
if (stage == 4)
{
    // Schema probe: one standard introspection query, then list names that look favorites-related.
    await Task.Delay(1000);
    var intro = await Gql(("IntrospectionQuery", "query IntrospectionQuery { __schema { queryType { name } mutationType { name } types { name kind fields { name args { name } } enumValues { name } } } }"), new JsonObject());
    if (intro is null) return 1;
    Save("schema-introspection.json", intro.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    var schema = intro["data"]?["__schema"];
    if (schema is null) { Console.WriteLine("Introspection returned no schema."); return 0; }
    var types = schema["types"]!.AsArray().Where(t => !t!["name"]!.GetValue<string>().StartsWith("__")).ToList();
    Console.WriteLine($"Types: {types.Count}; query root: {schema["queryType"]?["name"]}; mutation root: {schema["mutationType"]?["name"]}");
    var qname = schema["queryType"]?["name"]?.GetValue<string>();
    var qfields = types.First(t => t!["name"]!.GetValue<string>() == qname)!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToList();
    Console.WriteLine("Query fields: " + string.Join(", ", qfields));
    var rx = new System.Text.RegularExpressions.Regex("fav|like|heart|dislike|saved|collection|bookmark|star", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    foreach (var t in types)
    {
        var tn = t!["name"]!.GetValue<string>();
        if (rx.IsMatch(tn)) Console.WriteLine($"TYPE {tn} ({t["kind"]})");
        foreach (var f in t["fields"]?.AsArray() ?? new JsonArray())
        {
            var fn = f!["name"]!.GetValue<string>();
            if (rx.IsMatch(fn)) Console.WriteLine($"  FIELD {tn}.{fn}");
        }
    }
    return 0;
}
if (stage < 2) return 0;

// ---- Stage 2: saved search and listings ----
await Task.Delay(1000);
var ss = await Gql(Queries.GetSavedSearch, new JsonObject { ["searchId"] = savedSearchId });
if (ss is null) return 1;
Save("saved-search.json", ss.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
var ssNode = ss["data"]?["savedSearch"];
var ids = ssNode?["listingIds"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? new();
Console.WriteLine($"Saved search: setType={ssNode?["setType"]}, isActive={ssNode?["isActive"]}, listingIds={ids.Count}");
if (ids.Count == 0) { Console.WriteLine("No listing ids in the saved search."); return 0; }

await Task.Delay(1000);
var listings = await Gql(Queries.GetSavedListings, new JsonObject
{
    ["groupId"] = groupId, ["savedSearchId"] = savedSearchId,
    ["listingIds"] = new JsonArray(ids.Take(50).Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
    ["sort"] = new JsonObject { ["name"] = "property.MajorChangeTimestamp", ["order"] = "DESC" },
    ["pageInput"] = new JsonObject { ["pageNum"] = 0, ["size"] = 50 },
    ["includeDislikes"] = false, ["suppressEvent"] = true
});
if (listings is null) return 1;
Save("saved-listings.json", listings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
var cards = listings["data"]?["listingsBySavedSearchId"]?["listings"]?.AsArray();
Console.WriteLine($"Listings returned: {cards?.Count ?? 0}");
if (cards is not null)
{
    foreach (var c in cards)
    {
        var p = c?["property"];
        Console.WriteLine($"  {p?["StandardStatus"],-12} price={p?["ListPrice"]} prev={p?["PreviousListPrice"]} change={p?["MajorChangeType"]} @ {p?["MajorChangeTimestamp"]}");
    }
}
if (stage < 3 || cards is null) return 0;

// ---- Stage 3: detail for the first 2 ----
var n = 0;
foreach (var c in cards.Take(2))
{
    await Task.Delay(1000);
    var id = c?["id"]?.ToString();
    var d = await Gql(Queries.ListingById, new JsonObject { ["listingId"] = id, ["groupId"] = groupId, ["savedSearchId"] = savedSearchId, ["suppressEvent"] = true });
    if (d is null) return 1;
    Save($"listing-detail-{++n}.json", d.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    var p = d["data"]?["listingDetail"]?["property"];
    Console.WriteLine($"Detail {n}: HOA fee={p?["AssociationFee"]} freq={p?["AssociationFeeFrequency"]} tax={p?["TaxAnnualAmount"]}/{p?["TaxYear"]} year={p?["YearBuilt"]}");
}
return 0;

// ---------------- helpers ----------------
async Task<(int, string)> Post(string url, JsonObject payload, string? bearer)
{
    using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") };
    if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    using var resp = await http.SendAsync(req);
    return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
}

async Task<JsonNode?> Gql((string Op, string Query) q, JsonObject vars)
{
    var (st, txt) = await Post("https://services.onehome.com/graphql", new JsonObject { ["operationName"] = q.Op, ["query"] = q.Query, ["variables"] = vars }, session);
    Console.WriteLine($"{q.Op} -> HTTP {st}");
    if (st is < 200 or >= 300) { Console.WriteLine(Truncate(txt)); return null; }
    var node = JsonNode.Parse(txt);
    if (node?["errors"] is JsonArray errs) Console.WriteLine("GraphQL errors: " + Truncate(errs.ToJsonString()));
    return node;
}

void DescribeJwt(string jwt)
{
    var parts = jwt.Split('.');
    if (parts.Length != 3) { Console.WriteLine("Session token is not a 3-part JWT."); return; }
    var b64 = parts[1].Replace('-', '+').Replace('_', '/');
    b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
    var payload = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64)))!.AsObject();
    Console.WriteLine("JWT claim names: " + string.Join(", ", payload.Select(k => k.Key)));
    long? exp = payload["exp"]?.GetValue<long>(), iat = payload["iat"]?.GetValue<long>();
    if (exp is not null)
    {
        var e = DateTimeOffset.FromUnixTimeSeconds(exp.Value);
        Console.WriteLine($"JWT exp: {e:u} (in {(e - DateTimeOffset.UtcNow).TotalMinutes:F0} min)");
        if (iat is not null) Console.WriteLine($"JWT lifetime (exp-iat): {TimeSpan.FromSeconds(exp.Value - iat.Value)}");
    }
}

void Save(string name, string text) => File.WriteAllText(Path.Combine(rawDir, name), text);
string Truncate(string t) => t.Length > 400 ? t[..400] + "..." : t;
string Redact(string t) => t.Length > 400 ? t[..400] : t;
static string FindRoot() { var d = AppContext.BaseDirectory; while (d is not null && !File.Exists(Path.Combine(d, "README.md"))) d = Path.GetDirectoryName(d); return d ?? "."; }
