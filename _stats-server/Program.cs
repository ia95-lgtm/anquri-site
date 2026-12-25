// ANQURI — collecte des statistiques du site (anquri.net).
//
//   POST /event          reçoit un événement du site (analytics.js)
//   GET  /               tableau de bord (demande le mot de passe STATS_TOKEN)
//   GET  /api/summary    agrégats sur N jours           (Authorization: Bearer <STATS_TOKEN>)
//   GET  /api/export     événements bruts d'une journée (idem)
//   GET  /health         sonde
//
// Aucune base de données : un fichier events-AAAA-MM-JJ.jsonl par jour dans STATS_DATA.
// Aucune adresse IP n'est écrite. Un visiteur est compté grâce à une empreinte
// SHA-256(sel du jour + IP + navigateur) ; le sel change chaque jour et est alors détruit,
// si bien qu'on ne peut ni retrouver l'IP ni relier deux journées entre elles.
//
// Réglages (variables d'environnement) :
//   STATS_TOKEN            mot de passe du tableau de bord (obligatoire pour le consulter)
//   STATS_DATA             dossier des données                 (défaut : ./data)
//   STATS_ORIGINS          sites autorisés à envoyer           (défaut : https://anquri.net,https://www.anquri.net)
//   STATS_RETENTION_DAYS   durée de conservation en jours      (défaut : 400)
//   ASPNETCORE_URLS        adresse d'écoute                    (conseillé : http://127.0.0.1:5080)

using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 8 * 1024);
var app = builder.Build();

var cfg = app.Configuration;
string dataDir = Path.GetFullPath(cfg["STATS_DATA"] ?? "data");
string token = cfg["STATS_TOKEN"] ?? "";
var origins = (cfg["STATS_ORIGINS"] ?? "https://anquri.net,https://www.anquri.net")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(o => o.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
var ownHosts = origins.Select(o => Uri.TryCreate(o, UriKind.Absolute, out var u) ? u.Host : o).ToHashSet(StringComparer.OrdinalIgnoreCase);
int retention = int.TryParse(cfg["STATS_RETENTION_DAYS"], out var rd) && rd > 0 ? rd : 400;
Directory.CreateDirectory(dataDir);

string dashboard;
using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("dashboard.html")!)
using (var sr = new StreamReader(s, Encoding.UTF8)) dashboard = sr.ReadToEnd();

var nameRx = new Regex("^[a-z0-9_]{1,50}$", RegexOptions.Compiled);
var keyRx = new Regex("^[a-zA-Z_]{1,24}$", RegexOptions.Compiled);
var botRx = new Regex("bot|crawl|spider|slurp|headless|lighthouse|pingdom|uptime|monitor|preview|curl|wget|python|scrapy|httpclient|facebookexternalhit|whatsapp|telegram|discord",
    RegexOptions.Compiled | RegexOptions.IgnoreCase);
var jsonOut = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

var utf8 = new UTF8Encoding(false);   // sans BOM : chaque ligne reste du JSON pur
var writeLock = new object();
var saltLock = new object();
string saltDay = ""; byte[] salt = [];
var hits = new ConcurrentDictionary<string, (long Minute, int Count)>();

// ── outils ────────────────────────────────────────────────────────────────────
string ClientIp(HttpContext ctx)
{
    var remote = ctx.Connection.RemoteIpAddress;
    // l'en-tête X-Forwarded-For n'est cru que s'il vient du proxy local (Caddy)
    if (remote is not null && IPAddress.IsLoopback(remote))
    {
        var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (xff.Length > 0) return xff.Split(',')[0].Trim();
    }
    return remote?.ToString() ?? "?";
}

bool Allow(string key, int perMinute)
{
    long minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
    if (hits.Count > 20000) hits.Clear();
    var v = hits.AddOrUpdate(key, _ => (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
    return v.Count <= perMinute;
}

byte[] SaltFor(string day)
{
    lock (saltLock)
    {
        if (saltDay == day) return salt;
        var file = Path.Combine(dataDir, ".salt-" + day);
        foreach (var old in Directory.GetFiles(dataDir, ".salt-*"))
            if (!string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
        if (File.Exists(file) && File.ReadAllBytes(file) is { Length: 32 } saved) salt = saved;
        else { salt = RandomNumberGenerator.GetBytes(32); File.WriteAllBytes(file, salt); }
        saltDay = day;
        return salt;
    }
}

static string Clip(string? s, int max)
{
    s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
    return s.Length <= max ? s : s[..max];
}

static string Browser(string ua) =>
    ua.Contains("Edg/") ? "Edge" : ua.Contains("OPR/") ? "Opera" : ua.Contains("Firefox/") ? "Firefox" :
    ua.Contains("SamsungBrowser/") ? "Samsung Internet" : ua.Contains("Chrome/") || ua.Contains("CriOS/") ? "Chrome" :
    ua.Contains("Safari/") ? "Safari" : "Autre";

static string Os(string ua) =>
    ua.Contains("Windows") ? "Windows" : ua.Contains("Android") ? "Android" :
    ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" : ua.Contains("Mac OS X") ? "macOS" :
    ua.Contains("CrOS") ? "ChromeOS" : ua.Contains("Linux") ? "Linux" : "Autre";

bool Authorized(HttpContext ctx)
{
    if (token.Length == 0) return false;
    var h = ctx.Request.Headers.Authorization.ToString();
    if (!h.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
    return CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(h[7..])), SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

IResult? Guard(HttpContext ctx)
{
    ctx.Response.Headers.CacheControl = "no-store";
    if (token.Length == 0) return Results.Text("STATS_TOKEN n'est pas défini sur le serveur.", statusCode: 503);
    if (Authorized(ctx)) return null;
    // freine les essais de mot de passe
    return Allow("auth:" + ClientIp(ctx), 10) ? Results.StatusCode(401) : Results.StatusCode(429);
}

// ── réception d'un événement ──────────────────────────────────────────────────
app.MapPost("/event", async (HttpContext ctx) =>
{
    var origin = ctx.Request.Headers.Origin.ToString().TrimEnd('/');
    if (origin.Length == 0 && Uri.TryCreate(ctx.Request.Headers.Referer.ToString(), UriKind.Absolute, out var refUri))
        origin = refUri.GetLeftPart(UriPartial.Authority);
    if (!origins.Contains(origin)) return Results.StatusCode(403);
    ctx.Response.Headers.AccessControlAllowOrigin = origin;
    ctx.Response.Headers.Vary = "Origin";

    var ua = ctx.Request.Headers.UserAgent.ToString();
    if (ua.Length == 0 || botRx.IsMatch(ua)) return Results.NoContent();
    var ip = ClientIp(ctx);
    if (!Allow("ev:" + ip, 240)) return Results.StatusCode(429);

    JsonNode? body;
    try
    {
        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var buf = new char[8 * 1024 + 1];
        int n = await reader.ReadBlockAsync(buf, 0, buf.Length);
        if (n > 8 * 1024) return Results.StatusCode(413);
        body = JsonNode.Parse(new string(buf, 0, n));
    }
    catch { return Results.BadRequest(); }
    if (body is not JsonObject o) return Results.BadRequest();

    string name = o["name"] is JsonValue nv && nv.TryGetValue<string>(out var ns) ? ns : "";
    if (!nameRx.IsMatch(name)) return Results.BadRequest();

    string page = "/";
    var props = new JsonObject();
    if (o["props"] is JsonObject po)
    {
        foreach (var kv in po)
        {
            if (props.Count >= 16 || !keyRx.IsMatch(kv.Key) || kv.Value is not JsonValue v) continue;
            string val = v.TryGetValue<string>(out var sv) ? sv : v.ToJsonString();
            val = Clip(val, 160);
            if (val.Length == 0) continue;
            if (kv.Key == "page") { if (val.StartsWith('/')) page = val; }
            else props[kv.Key] = val;
        }
    }

    string referrer = "";
    if (o["ref"] is JsonValue rv && rv.TryGetValue<string>(out var rs) && Uri.TryCreate(rs, UriKind.Absolute, out var ru)
        && !ownHosts.Contains(ru.Host))
        referrer = Clip(ru.Host.StartsWith("www.") ? ru.Host[4..] : ru.Host, 80);

    int width = o["w"] is JsonValue wv && wv.TryGetValue<int>(out var wi) ? wi : 0;
    string device = width <= 0 ? "?" : width < 768 ? "mobile" : width < 1100 ? "tablette" : "ordinateur";
    string lang = Clip(ctx.Request.Headers.AcceptLanguage.ToString().Split(',', ';')[0], 5).ToLowerInvariant();
    if (lang.Length > 2) lang = lang[..2];

    var now = DateTime.UtcNow;
    string day = now.ToString("yyyy-MM-dd");
    string visitor = Convert.ToHexString(SHA256.HashData([.. SaltFor(day), .. Encoding.UTF8.GetBytes(ip + "|" + ua)]))[..12].ToLowerInvariant();

    var rec = new JsonObject
    {
        ["ts"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        ["n"] = name,
        ["pg"] = Clip(page, 200),
        ["v"] = visitor,
        ["dev"] = device,
        ["br"] = Browser(ua),
        ["os"] = Os(ua),
    };
    if (lang.Length > 0) rec["lang"] = lang;
    if (referrer.Length > 0) rec["ref"] = referrer;
    if (props.Count > 0) rec["p"] = props;

    string line = rec.ToJsonString(jsonOut) + "\n";
    lock (writeLock) File.AppendAllText(Path.Combine(dataDir, $"events-{day}.jsonl"), line, utf8);
    return Results.NoContent();
});

// ── agrégats pour le tableau de bord ──────────────────────────────────────────
app.MapGet("/api/summary", (HttpContext ctx, int? days) =>
{
    if (Guard(ctx) is { } refused) return refused;
    int n = Math.Clamp(days ?? 30, 1, 730);
    var today = DateTime.UtcNow.Date;

    var byDay = new List<object>();
    var pages = new Dictionary<string, (int Views, HashSet<string> Visitors)>();
    var refs = new Dictionary<string, int>(); var devs = new Dictionary<string, int>(); var brs = new Dictionary<string, int>();
    var oss = new Dictionary<string, int>(); var langs = new Dictionary<string, int>();
    var events = new Dictionary<string, int>(); var notFound = new Dictionary<string, int>();
    var detail = new Dictionary<(string Name, string Page, string Zone, string What), int>();
    var steam = new Dictionary<(string Game, string Kind, string Label, string Zone, string Page), int>();
    var scroll = new Dictionary<string, int[]>();
    var sections = new Dictionary<(string Page, string Section), int>();
    int totalViews = 0, totalVisitors = 0, totalEvents = 0;

    static void Inc<TKey>(Dictionary<TKey, int> d, TKey k) where TKey : notnull => d[k] = d.GetValueOrDefault(k) + 1;
    static string P(JsonElement props, string k) =>
        props.ValueKind == JsonValueKind.Object && props.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static string S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    for (int i = n - 1; i >= 0; i--)
    {
        string day = today.AddDays(-i).ToString("yyyy-MM-dd");
        string file = Path.Combine(dataDir, $"events-{day}.jsonl");
        int views = 0; var visitors = new HashSet<string>();
        if (File.Exists(file))
        {
            string[] lines;
            lock (writeLock) lines = File.ReadAllLines(file, utf8);
            foreach (var line in lines)
            {
                if (line.Length < 2) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line.TrimStart('﻿')); } catch { continue; }
                using (doc)
                {
                    var e = doc.RootElement;
                    string name = S(e, "n"), page = S(e, "pg"), v = S(e, "v");
                    var props = e.TryGetProperty("p", out var pe) ? pe : default;
                    if (v.Length > 0) visitors.Add(v);

                    if (name == "pageview")
                    {
                        views++;
                        var cur = pages.GetValueOrDefault(page);
                        cur.Visitors ??= [];
                        cur.Visitors.Add(v); cur.Views++; pages[page] = cur;
                        Inc(refs, S(e, "ref") is { Length: > 0 } r ? r : "(accès direct)");
                        Inc(devs, S(e, "dev")); Inc(brs, S(e, "br")); Inc(oss, S(e, "os"));
                        Inc(langs, S(e, "lang") is { Length: > 0 } l ? l : "?");
                        continue;
                    }

                    totalEvents++;
                    Inc(events, name);
                    switch (name)
                    {
                        case "scroll_depth":
                            if (int.TryParse(P(props, "percent"), out var pc) && pc is 25 or 50 or 75 or 100)
                            {
                                if (!scroll.TryGetValue(page, out var arr)) scroll[page] = arr = new int[4];
                                arr[pc / 25 - 1]++;
                            }
                            break;
                        case "section_view": Inc(sections, (page, P(props, "section"))); break;
                        case "not_found": Inc(notFound, P(props, "path") is { Length: > 0 } nf ? nf : page); break;
                        default:
                            if (name == "steam_click")
                                Inc(steam, (P(props, "game"), P(props, "kind"), P(props, "label"), P(props, "zone"), page));
                            string what = "";
                            foreach (var k in (string[])["label", "game", "network", "value", "file", "image", "video", "menu", "subject", "host", "to"])
                                if ((what = P(props, k)).Length > 0) break;
                            Inc(detail, (name, page, P(props, "zone"), what));
                            break;
                    }
                }
            }
        }
        totalViews += views; totalVisitors += visitors.Count;
        byDay.Add(new { day, views, visitors = visitors.Count });
    }

    static IEnumerable<object> Top(Dictionary<string, int> d, int take = 30) =>
        d.OrderByDescending(x => x.Value).Take(take).Select(x => (object)new { key = x.Key, count = x.Value });

    return Results.Json(new
    {
        from = today.AddDays(-(n - 1)).ToString("yyyy-MM-dd"),
        to = today.ToString("yyyy-MM-dd"),
        days = n,
        totals = new { views = totalViews, visitors = totalVisitors, events = totalEvents, steam = events.GetValueOrDefault("steam_click") },
        byDay,
        pages = pages.OrderByDescending(x => x.Value.Views).Take(50).Select(x => new { key = x.Key, count = x.Value.Views, visitors = x.Value.Visitors.Count }),
        referrers = Top(refs), devices = Top(devs), browsers = Top(brs), systems = Top(oss), languages = Top(langs),
        events = Top(events, 60),
        notFound = Top(notFound),
        steam = steam.OrderByDescending(x => x.Value).Take(100).Select(x => new { game = x.Key.Game, kind = x.Key.Kind, label = x.Key.Label, zone = x.Key.Zone, page = x.Key.Page, count = x.Value }),
        detail = detail.OrderByDescending(x => x.Value).Take(400).Select(x => new { name = x.Key.Name, page = x.Key.Page, zone = x.Key.Zone, what = x.Key.What, count = x.Value }),
        scroll = scroll.OrderByDescending(x => x.Value[0]).Take(50).Select(x => new { page = x.Key, views = pages.GetValueOrDefault(x.Key).Views, p25 = x.Value[0], p50 = x.Value[1], p75 = x.Value[2], p100 = x.Value[3] }),
        sections = sections.OrderByDescending(x => x.Value).Take(100).Select(x => new { page = x.Key.Page, section = x.Key.Section, count = x.Value }),
    }, jsonOut);
});

app.MapGet("/api/export", (HttpContext ctx, string? day) =>
{
    if (Guard(ctx) is { } refused) return refused;
    if (day is null || !Regex.IsMatch(day, @"^\d{4}-\d{2}-\d{2}$")) return Results.BadRequest();
    string file = Path.Combine(dataDir, $"events-{day}.jsonl");
    if (!File.Exists(file)) return Results.NotFound();
    byte[] bytes;
    lock (writeLock) bytes = File.ReadAllBytes(file);
    return Results.File(bytes, "application/x-ndjson", $"events-{day}.jsonl");
});

app.MapGet("/health", () => Results.Text("ok"));

app.MapGet("/", (HttpContext ctx) =>
{
    var h = ctx.Response.Headers;
    h.CacheControl = "no-store";
    h.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    h.XFrameOptions = "DENY";
    h.XContentTypeOptions = "nosniff";
    h["X-Robots-Tag"] = "noindex, nofollow";
    h["Referrer-Policy"] = "no-referrer";
    return Results.Content(dashboard, "text/html; charset=utf-8");
});

// ── conservation : les fichiers trop anciens sont supprimés une fois par jour ─
var purge = new Timer(_ =>
{
    try
    {
        var limit = DateTime.UtcNow.Date.AddDays(-retention);
        foreach (var f in Directory.GetFiles(dataDir, "events-*.jsonl"))
        {
            var d = Path.GetFileNameWithoutExtension(f)[7..];
            if (DateTime.TryParseExact(d, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var date) && date < limit) File.Delete(f);
        }
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "purge impossible"); }
}, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));

if (token.Length == 0) app.Logger.LogWarning("STATS_TOKEN n'est pas défini : la collecte fonctionne, le tableau de bord est fermé.");
app.Logger.LogInformation("Données : {dir} · sites autorisés : {origins} · conservation : {days} jours", dataDir, string.Join(", ", origins), retention);
app.Run();
GC.KeepAlive(purge);
