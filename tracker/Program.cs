using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using FortniteReplayReader;
using FortniteReplayReader.Models;
using Unreal.Core.Models.Enums;

// Reads finished Fortnite replays from disk. Never opens, reads or talks to the game itself.
Console.OutputEncoding = Encoding.UTF8;
var demos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Demos");
demos = Opt("--demos") ?? demos;
var home = Opt("--data") ?? FindHome();
var historyPath = Path.Combine(home, "history.json");
var reportPath = Path.Combine(home, "report.html");
var json = new JsonSerializerOptions { WriteIndented = true };

var history = File.Exists(historyPath)
    ? JsonSerializer.Deserialize<SortedDictionary<string, Match>>(File.ReadAllText(historyPath))!
    : new SortedDictionary<string, Match>();

if (!Directory.Exists(demos)) { Console.WriteLine($"No replay folder at {demos}. Turn on replay recording in Fortnite's settings."); return 1; }

var watch = args.Contains("--watch");
var seenSizes = new Dictionary<string, long>();
var failed = new Dictionary<string, long>();
Scan(first: true);
PrintSummary();
Console.WriteLine($"\nReport: {reportPath}");
if (args.Contains("--open"))
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(reportPath) { UseShellExecute = true });
if (!watch) return 0;

Console.WriteLine("\nWatching for finished matches. Leave this open while you play; Ctrl+C to stop.");
while (true) { Thread.Sleep(10_000); Scan(first: false); }

string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

void Scan(bool first)
{
    var todo = new List<(string File, string Name, long Size)>();
    foreach (var file in Directory.GetFiles(demos, "*.replay").OrderBy(f => f))
    {
        var name = Path.GetFileName(file);
        var size = new FileInfo(file).Length;
        if (history.TryGetValue(name, out var old) && old.FileSize == size && old.Version == Match.CurrentVersion) continue;
        if (failed.TryGetValue(name, out var badSize) && badSize == size) continue;

        // Skip a match still being recorded: recently written, and not the same size on two checks in a row.
        var recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromSeconds(60);
        var stable = seenSizes.TryGetValue(name, out var last) && last == size;
        seenSizes[name] = size;
        if (recent && !stable && !args.Contains("--now")) continue; // --now: the live tracker already checked
        if (InUse(file)) continue;

        todo.Add((file, name, size));
    }

    // Replays that do not say who recorded them wait until your ID is known from the others.
    var needId = Run(todo, null);
    var myId = history.Values.Where(m => m.MyId != null).GroupBy(m => m.MyId).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
    if (myId != null) Run(needId, myId);
    var changed = todo.Any(t => history.TryGetValue(t.Name, out var m) && m.FileSize == t.Size);

    List<(string File, string Name, long Size)> Run(List<(string File, string Name, long Size)> items, string? knownId)
    {
        var again = new List<(string, string, long)>();
        var gate = new object();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
        Parallel.ForEach(items, options, t =>
        {
            try
            {
                var m = Analyze(t.File, t.Size, knownId);
                lock (gate)
                {
                    if (m == null) { again.Add(t); return; }
                    history[t.Name] = m;
                    if (!first && m.Skipped == null) PrintMatch(m);
                }
            }
            catch (Exception e)
            {
                lock (gate) { failed[t.Name] = t.Size; Console.WriteLine($"Could not read {t.Name}: {e.Message}"); }
            }
        });
        return again;
    }

    if (changed)
    {
        var tmp = historyPath + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(history, json));
        File.Move(tmp, historyPath, true);
    }
    if (changed || first)
    {
        File.WriteAllText(reportPath, Report.Build(history.Values));
        ExportForLive();
    }
}

// Plain text files the live tracker reads: every name seen so far, and the final result of recent matches.
void ExportForLive()
{
    var ms = history.Values.Where(m => m.Skipped == null).OrderBy(m => m.When).ToList();
    var lines = new List<string>();
    if (ms.LastOrDefault(m => m.MyId != null && m.Me != "You") is { } latest) lines.Add("M\t" + latest.Me);
    lines.AddRange(ms.SelectMany(m => m.BotNames).Distinct().Select(n => "B\t" + n));
    WriteAtomic(Path.Combine(home, "names.txt"), lines);
    // All-time counts: bots killed, humans killed, times killed by a human.
    int Kills(string v) => ms.Sum(m => m.Kills.Count(k => k.Verdict == v));
    var total = $"TOTAL\t{Kills("bot")}\t{Kills("real")}\t{ms.Sum(m => m.Deaths.Count(d => d.Verdict == "real"))}\t{ms.FirstOrDefault()?.When:s}";
    WriteAtomic(Path.Combine(home, "results.txt"), new[] { total }.Concat(ms.TakeLast(5).SelectMany(m =>
        new[] { $"MATCH\t{m.File}\t{m.When:s}\t{m.When.AddMilliseconds(m.LengthMs):s}" }
            .Concat(m.Kills.Select(k => $"K\t{k.Name}\t{k.Verdict}\t{k.Time}"))
            .Concat(m.Deaths.Select(k => $"D\t{k.Name}\t{k.Verdict}\t{k.Time}")))));
}

static void WriteAtomic(string path, IEnumerable<string> lines)
{
    var tmp = path + $".{Environment.ProcessId}.tmp";
    File.WriteAllLines(tmp, lines);
    File.Move(tmp, path, true);
}

static bool InUse(string file)
{
    try { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
    catch (IOException) { return true; }
}

static Match? Analyze(string file, long size, string? knownId)
{
    var replay = new ReplayReader(parseMode: ParseMode.Full).ReadReplay(file);
    if (replay.Info?.IsLive == true) throw new Exception("the match is still being recorded");
    var players = (replay.PlayerData ?? []).ToList();
    var byId = new Dictionary<string, PlayerData>(StringComparer.OrdinalIgnoreCase);
    foreach (var p in players)
        foreach (var id in new[] { p.EpicId, p.BotId })
            if (!string.IsNullOrEmpty(id)) byId[id] = p;

    var me = players.FirstOrDefault(p => p.IsReplayOwner);
    var myId = string.IsNullOrEmpty(me?.EpicId) ? knownId : me.EpicId;
    if (myId == null) return null;
    bool IsMe(string? id) => string.Equals(id, myId, StringComparison.OrdinalIgnoreCase);

    // Fortnite credits an elimination to whoever knocked the player, even if someone else finishes them.
    // A knock older than 45 seconds is ignored: the player must have been revived since.
    var kills = new List<Encounter>();
    var deaths = new List<Encounter>();
    var knocks = new Dictionary<string, (string? By, uint At)>(StringComparer.OrdinalIgnoreCase);
    foreach (var e in (replay.Eliminations ?? []).OrderBy(e => e.Info.StartTime))
    {
        if (string.IsNullOrEmpty(e.Eliminated)) continue;
        if (e.Knocked) { knocks[e.Eliminated] = (e.Eliminator, e.Info.StartTime); continue; }
        var credit = e.Eliminator;
        if (knocks.Remove(e.Eliminated, out var k) && e.Info.StartTime - k.At < 45_000) credit = k.By;
        if (string.Equals(e.Eliminated, credit, StringComparison.OrdinalIgnoreCase)) continue;
        if (IsMe(credit)) kills.Add(Classify(e.Eliminated, e.Time, byId));
        else if (IsMe(e.Eliminated)) deaths.Add(Classify(credit, e.Time, byId));
    }

    var stamp = Path.GetFileNameWithoutExtension(file).Replace("UnsavedReplay-", "");
    var when = DateTime.TryParseExact(stamp, "yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        ? d : File.GetLastWriteTime(file);
    // Entries without an account ID are map characters (bosses, guards), not match participants.
    var lobby = players.Where(p => !string.IsNullOrEmpty(p.EpicId) || !string.IsNullOrEmpty(p.BotId)).ToList();
    return new Match
    {
        File = Path.GetFileName(file), FileSize = size, When = when, MyId = me?.EpicId, Me = me?.PlayerName ?? "You",
        Version = Match.CurrentVersion, LengthMs = replay.Info?.LengthInMs ?? 0,
        BotNames = lobby.Where(p => p.IsBot && !string.IsNullOrWhiteSpace(p.PlayerName)).Select(p => p.PlayerName!).Distinct().ToList(),
        // No recorder and only a handful of players: a lobby, creative or custom session, not a normal match.
        Skipped = me == null && players.Count is > 0 and < 20 ? "not a battle royale match" : null,
        Mode = (replay.GameData?.CurrentPlaylist ?? "unknown").Replace("Playlist_", ""), Placement = me?.Placement is { } pl ? (int)pl : null,
        OfficialKills = replay.Stats is { } s ? (int)s.Eliminations : null,
        LobbyBots = lobby.Count(p => p.IsBot), LobbyReal = lobby.Count(p => !p.IsBot),
        Kills = kills, Deaths = deaths,
    };
}

static Encounter Classify(string? id, string? time, Dictionary<string, PlayerData> byId)
{
    if (string.IsNullOrEmpty(id) || !byId.TryGetValue(id, out var p))
        return string.Equals(id, "Bot", StringComparison.OrdinalIgnoreCase)
            ? new Encounter { Name = "(map character)", Verdict = "npc", Time = time }
            : new Encounter { Name = "(not in replay data)", Id = id, Verdict = "unknown", Time = time };

    // Fortnite's bot flag decides; the bot ID and the platform field must agree with it, or it is "unknown": the bot flag, the bot ID, and the platform a human plays on.
    var hasBotId = !string.IsNullOrEmpty(p.BotId);
    var hasPlatform = !string.IsNullOrEmpty(p.Platform);
    var verdict = (p.IsBot, hasBotId, hasPlatform) switch
    {
        (true, true, false) => "bot",
        (false, false, true) => "real",
        _ => "unknown",
    };
    return new Encounter { Name = p.PlayerName ?? p.PlayerNameCustomOverride ?? id, Id = id, Verdict = verdict, Platform = p.Platform, Time = time };
}

void PrintMatch(Match m)
{
    Console.WriteLine($"\n{m.When:MMM d HH:mm}  {m.Mode}  lobby: {m.LobbyReal} real / {m.LobbyBots} bots");
    foreach (var k in m.Kills) Console.WriteLine($"  You eliminated  {k.Name,-24} {Label(k)}");
    foreach (var k in m.Deaths) Console.WriteLine($"  Eliminated by   {k.Name,-24} {Label(k)}");
}

static string Label(Encounter e) => e.Verdict switch { "bot" => "BOT", "real" => $"REAL ({e.Platform})", "npc" => "MAP CHARACTER", _ => "UNKNOWN" };

void PrintSummary()
{
    var ms = history.Values.Where(m => m.Skipped == null).ToList();
    string Line(IEnumerable<Encounter> es)
    {
        var l = es.ToList();
        int C(string v) => l.Count(e => e.Verdict == v);
        return $"{l.Count} total: {C("real")} real, {C("bot")} bots, {C("npc")} map characters, {C("unknown")} unknown";
    }
    Console.WriteLine($"{ms.Count} matches ({history.Count - ms.Count} lobby or creative recordings left out)");
    Console.WriteLine($"Your kills      {Line(ms.SelectMany(m => m.Kills))}");
    Console.WriteLine($"Who killed you  {Line(ms.SelectMany(m => m.Deaths))}");
    var checkable = ms.Where(m => m.OfficialKills != null).ToList();
    Console.WriteLine($"Kill count matches Fortnite's own total in {checkable.Count(m => m.OfficialKills == m.Kills.Count)} of {checkable.Count} matches that recorded one");
    if (args.Contains("--check"))
        foreach (var m in checkable.Where(m => m.OfficialKills != m.Kills.Count))
            Console.WriteLine($"  {m.File} {m.Mode}: found {m.Kills.Count}, Fortnite says {m.OfficialKills}");
}

static string FindHome()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "BotTracker.csproj"))) return d.FullName;
    return AppContext.BaseDirectory;
}

class Match
{
    public string File { get; set; } = "";
    public long FileSize { get; set; }
    public DateTime When { get; set; }
    public const int CurrentVersion = 2;
    public int Version { get; set; }
    public uint LengthMs { get; set; }
    public string Me { get; set; } = "You";
    public List<string> BotNames { get; set; } = [];
    public string? MyId { get; set; }
    public string? Skipped { get; set; }
    public string Mode { get; set; } = "";
    public int? Placement { get; set; }
    public int? OfficialKills { get; set; }
    public int LobbyBots { get; set; }
    public int LobbyReal { get; set; }
    public List<Encounter> Kills { get; set; } = [];
    public List<Encounter> Deaths { get; set; } = [];
}

class Encounter
{
    public string Name { get; set; } = "";
    public string? Id { get; set; }
    public string Verdict { get; set; } = "unknown";
    public string? Platform { get; set; }
    public string? Time { get; set; }
}

static class Report
{
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Build(IEnumerable<Match> matches)
    {
        var ms = matches.Where(m => m.Skipped == null).OrderByDescending(m => m.When).ToList();
        var sb = new StringBuilder("""
<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Fortnite bot tracker</title><style>
:root{color-scheme:light dark;--bg:#f6f7f9;--fg:#1b1f27;--mut:#5d6675;--card:#fff;--line:#dce0e7;--real:#0b6bcb;--bot:#a34b00}
@media(prefers-color-scheme:dark){:root{--bg:#14171c;--fg:#e8ebf0;--mut:#9aa4b3;--card:#1d2128;--line:#313743;--real:#6db3ff;--bot:#ffab66}}
body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.5 system-ui,sans-serif}main{max-width:900px;margin:auto;padding:32px 16px}
h1{font-size:26px;margin:0 0 20px}.sum{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:16px;margin-bottom:28px}
.box,details{background:var(--card);border:1px solid var(--line);border-radius:8px}.box{padding:16px}.box h2{font-size:16px;margin:0}
.big{font-size:32px;font-weight:650}.mut{color:var(--mut);font-size:14px}.bar{display:flex;height:10px;border-radius:5px;overflow:hidden;background:var(--line);margin:8px 0}
.bar i{background:var(--real)}.bar b{background:var(--bot)}details{margin-bottom:8px}summary{cursor:pointer;padding:12px 16px}
table{width:100%;border-collapse:collapse}td{padding:6px 16px;border-top:1px solid var(--line);overflow-wrap:anywhere}.real{color:var(--real);font-weight:600}.bot{color:var(--bot);font-weight:600}
input{font:inherit;width:100%;box-sizing:border-box;padding:10px 12px;margin-bottom:16px;border:1px solid var(--line);border-radius:8px;background:var(--card);color:var(--fg)}
</style></head><body><main><h1>Fortnite bot tracker</h1><div class="sum">
""");
        Box(sb, "Your kills", ms.SelectMany(m => m.Kills));
        Box(sb, "Who killed you", ms.SelectMany(m => m.Deaths));
        sb.Append("</div><input id=\"q\" aria-label=\"Search usernames\" placeholder=\"Search a username\">");
        foreach (var m in ms)
        {
            int real = m.Kills.Count(k => k.Verdict == "real"), bots = m.Kills.Count(k => k.Verdict == "bot");
            sb.Append($"<details><summary>{H(m.When.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture))} · {H(m.Mode)} · {m.Kills.Count} kills ({real} real, {bots} bots)<div class=\"mut\">Lobby: {m.LobbyReal} real, {m.LobbyBots} bots{(m.Placement is { } p ? $" · placed #{p}" : "")}</div></summary><table>");
            foreach (var k in m.Kills) Row(sb, "You eliminated", k);
            foreach (var k in m.Deaths) Row(sb, "Eliminated by", k);
            if (m.Kills.Count + m.Deaths.Count == 0) sb.Append("<tr><td class=\"mut\">No kills or deaths recorded</td></tr>");
            sb.Append("</table></details>");
        }
        sb.Append("""
<script>q.oninput=()=>{const s=q.value.trim().toLowerCase();document.querySelectorAll('details').forEach(d=>{const hit=!s||[...d.querySelectorAll('[data-n]')].some(e=>e.dataset.n.toLowerCase().includes(s));d.hidden=!hit;d.open=!!s&&hit})}</script></main></body></html>
""");
        return sb.ToString();
    }

    static void Box(StringBuilder sb, string title, IEnumerable<Encounter> es)
    {
        var l = es.ToList();
        int r = l.Count(e => e.Verdict == "real"), b = l.Count(e => e.Verdict == "bot"), other = l.Count - r - b;
        var pct = r + b == 0 ? 0 : 100.0 * b / (r + b);
        sb.Append($"<div class=\"box\"><h2>{title}</h2><div class=\"big\">{pct:F0}% bots</div><div class=\"bar\"><i style=\"flex:{r}\"></i><b style=\"flex:{b}\"></b></div><span class=\"real\">{r} real</span> · <span class=\"bot\">{b} bots</span> <span class=\"mut\">· {other} map characters or unknown</span></div>");
    }

    static void Row(StringBuilder sb, string what, Encounter e)
    {
        var label = e.Verdict switch { "real" => $"Real ({e.Platform})", "bot" => "Bot", "npc" => "Map character", _ => "Unknown" };
        sb.Append($"<tr><td class=\"mut\">{H(e.Time)} {what}</td><td data-n=\"{H(e.Name)}\">{H(e.Name)}</td><td class=\"{H(e.Verdict)}\">{H(label)}</td></tr>");
    }
}
