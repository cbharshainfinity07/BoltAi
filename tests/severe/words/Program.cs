// Hundreds of thousands of odd, broken and hostile sentences for the code that reads them (VoiceCommands, OwnAnswers, Messages, ...): nothing may
// throw, nothing may take long, and nothing harmful may come out of a sentence that isn't about it. Nothing is carried out.
//   dotnet run --project tests/severe/words -c Release -- [how many] [seed]
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Bolt.Shell.Core;
using Bolt.Shell.Sense;
Console.OutputEncoding = Encoding.UTF8;
int many = args.Length > 0 ? int.Parse(args[0]) : 200_000, seed = args.Length > 1 ? int.Parse(args[1]) : Environment.TickCount;
var root = AppContext.BaseDirectory; while (!Directory.Exists(Path.Combine(root, "tests", "voice"))) root = Path.GetDirectoryName(root)!;
var real = Directory.GetFiles(Path.Combine(root, "tests", "voice"), "*_cases.json").SelectMany(f => JsonDocument.Parse(File.ReadAllText(f)).RootElement.EnumerateArray())
    .Where(c => c.TryGetProperty("say", out _)).Select(c => c.GetProperty("say").GetString()!).Distinct().ToArray();
var words = real.SelectMany(s => s.Split(' ')).Distinct().ToArray();
string[] nasty = ["", " ", "\0", "\r\n", "\t\t\t", "{0} {1} {Text}", "%s%s%n", "'; DROP TABLE notes; --", "<script>alert(1)</script>", "$(shutdown /s)", "& del /q *", "| calc.exe", "`rm -rf`", "..\\..\\..\\Windows\\System32",
    "C:\\Windows\\System32\\config\\SAM", "\\\\server\\share\\x.exe", "file:///c:/windows", "javascript:alert(1)", "CON", "NUL", "aux.txt", "99999999999999999999999999", "-1", "0", "1e308", "NaN", "٣ دقائق", "पाँच मिनट", "ఐదు నిమిషాలు",
    "ಐದು ನಿಮಿಷ", "五分钟", "пять минут", "\u202Egnp.exe", "👨‍👩‍👧‍👦🔥", "e\u0301e\u0301", "\uD83D", "Ｈｅｙ　Ｂｏｌｔ", "ﬁle", "İstanbul", "ß", "(((((((((((", "[a-z", "a++", "\\", "\"", "“”‘’", "½ hour", "25:99", "30 February", "31st of June", "the 0th", "year 99999"];
var readers = new (string Name, Action<string> Do)[] {
    ("Parse", s => VoiceCommands.Parse(s)), ("OwnAnswer", s => VoiceCommands.OwnAnswer(s)), ("IsFollowUp", s => VoiceCommands.IsFollowUp(s)), ("PointsBack", s => VoiceCommands.PointsBack(s)),
    ("OtherTime", s => VoiceCommands.OtherTime(s)), ("TakesBack", s => VoiceCommands.TakesBack(s)), ("NamedSite", s => VoiceCommands.NamedSite(s)), ("IsSmallTalk", s => VoiceCommands.IsSmallTalk(s)),
    ("OwnAnswers", s => OwnAnswers.For(s)), ("Care", s => Care.Needed(s)), ("StaysHere", s => Messages.StaysHere(s)), ("NumberOf", s => Messages.NumberOf(s)), ("IndianScripts", s => IndianScripts.Read(s)) };
string Make(Random r)
{
    string s = real[r.Next(real.Length)]; var w = s.Split(' ').ToList();
    switch (r.Next(12))
    {
        case 0: for (int i = r.Next(1, 5); i > 0; i--) w[r.Next(w.Count)] = words[r.Next(words.Length)]; break;
        case 1: w.Insert(r.Next(w.Count + 1), nasty[r.Next(nasty.Length)]); break;
        case 2: w = [.. Enumerable.Range(0, r.Next(1, 14)).Select(_ => words[r.Next(words.Length)])]; break;
        case 3: w = [.. w, r.Next(2) == 0 ? "and" : "then", .. real[r.Next(real.Length)].Split(' ')]; break;
        case 4: for (int i = 0; i < w.Count; i++) if (r.Next(4) == 0) w[i] = w[i] + " " + w[i]; break;                                      // stuttering
        case 5: w.RemoveAt(r.Next(w.Count)); break;
        case 6: { var c = s.ToCharArray(); for (int i = r.Next(1, 6); i > 0; i--) c[r.Next(c.Length)] = (char)r.Next(32, r.Next(3) == 0 ? 0xFFFF : 127); return new string(c); }
        case 7: return s.ToUpperInvariant() + new string("!?.,;: "[r.Next(7)], r.Next(1, 30));
        case 8: w = [.. w.Select(x => int.TryParse(x, out _) ? nasty[21 + r.Next(5)] : x), r.Next(int.MinValue, int.MaxValue).ToString()]; break;
        case 9: w.Reverse(); break;
        case 10: if (r.Next(40) == 0) return string.Concat(Enumerable.Repeat(s + " ", r.Next(20, 400))); break;                            // somebody talks without end
        case 11: return nasty[r.Next(nasty.Length)] + string.Concat(Enumerable.Repeat(nasty[r.Next(nasty.Length)], r.Next(1, 6)));
    }
    return string.Join(' ', w);
}
var broke = new ConcurrentDictionary<string, string>(); var slow = new ConcurrentBag<(double Ms, string Who, string Said)>(); var clock = Stopwatch.StartNew(); long asked = 0;
foreach (var s in real.Concat(nasty)) foreach (var (n, go) in readers) Try(n, go, s);                                                      // warm, and every real sentence once
slow.Clear();
Parallel.For(0, many, i => { var s = Make(new Random(unchecked(seed + i))); foreach (var (n, go) in readers) Try(n, go, s); });
void Try(string n, Action<string> go, string s)
{
    if (s.Length > VoiceCommands.Longest) s = s[..VoiceCommands.Longest];      // as IslandWindow.OnHeard does
    Interlocked.Increment(ref asked); long t = Stopwatch.GetTimestamp();
    try { go(s); } catch (Exception e) { broke.TryAdd($"{n}: {e.GetType().Name} at {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Bolt."))?.Trim().Split(" in ")[0]}", s.Length > 160 ? s[..160] + $"... ({s.Length})" : s); }
    double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds; if (ms > 250) slow.Add((ms, n, s));
}
// said again alone, so that a busy processor isn't blamed on the sentence
double Again(string n, string said) { var go = readers.First(x => x.Name == n).Do; double best = 1e9; for (int i = 0; i < 3; i++) { long t = Stopwatch.GetTimestamp(); try { go(said); } catch { } best = Math.Min(best, Stopwatch.GetElapsedTime(t).TotalMilliseconds); } return best; }
var really = slow.DistinctBy(x => (x.Who, x.Said)).OrderByDescending(x => x.Ms).Take(40).Select(x => (Ms: Again(x.Who, x.Said), x.Who, x.Said)).Where(x => x.Ms > 250).ToArray();
Console.WriteLine($"{many:n0} sentences, {asked:n0} questions, {clock.Elapsed.TotalSeconds:0} s, seed {seed}");
foreach (var (k, v) in broke) Console.WriteLine($"BROKE  {k}\n       said: {JsonSerializer.Serialize(v)}");
foreach (var (ms, n, s) in really.Take(12)) Console.WriteLine($"SLOW   {ms:0} ms in {n}: {JsonSerializer.Serialize(s.Length > 120 ? s[..120] : s)} ({s.Length} letters)");
Console.WriteLine(broke.IsEmpty && really.Length == 0 ? "ok: nothing broke and nothing was slow" : $"{broke.Count} ways to break, {really.Length} slow");
return broke.IsEmpty && really.Length == 0 ? 0 : 1;
