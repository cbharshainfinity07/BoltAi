using V = Bolt.Shell.Core.VoiceCommands;
Console.OutputEncoding = System.Text.Encoding.UTF8;
int bad = 0, all = 0;
void Own(bool want, params string[] a) { foreach (var x in a) { all++; var r = V.OwnAnswer(x); if ((r != null) != want) { bad++; Console.WriteLine($"OWN  want {want}: {x} -> {r ?? "null"}"); } } }
void Fol(bool want, params string[] a) { foreach (var x in a) if (all++ >= 0 && V.IsFollowUp(x) != want) { bad++; Console.WriteLine($"FOLLOW want {want}: {x}"); } }
void Back(bool want, params string[] a) { foreach (var x in a) if (all++ >= 0 && V.PointsBack(x) != want) { bad++; Console.WriteLine($"BACK want {want}: {x}"); } }
void Other(bool want, params string[] a) { foreach (var x in a) if (all++ >= 0 && V.OtherTime(x) != want) { bad++; Console.WriteLine($"OTHERTIME want {want}: {x}"); } }
Own(true, "don't mute my laptop", "Please don't shut down the laptop yet.", "Hey Bolt, don't open anything", "don't close Chrome", "never delete my files", "do not restart", "how much time is left on the timer", "how long is left on my timer?", "when will the timer end", "when does the timer finish", "how many minutes are left on that timer", "what's left on the timer");
Own(false, "don't forget I like tea", "don't let me forget to call mom", "don't open chrome, open edge", "don't open chrome but open edge", "don't turn off the screen until I'm back", "don't show notifications", "set a timer for 5 minutes", "how long should I set a timer for eggs", "how do I set a timer", "what time is it", "cancel the timer", "don't play this, play the next one", "don't start now, start in 5 minutes", "when the timer ends open youtube", "how long does it take to boil an egg", "play don't stop me now", "don't worry");
Fol(true, "and tomorrow?", "what about Mumbai", "how about on Sunday", "make it 40", "add 6 to that", "where was he born", "why", "close it", "then open notepad too", "is it raining there");
Fol(false, "open my downloads folder please now", "set the brightness to forty five percent", "what's the weather in hyderabad tomorrow", "make a folder called plums in documents", "who wrote the book Wings of Fire", "set a timer for ten minutes");
Back(true, "close it", "delete that", "rename it to pears", "please open it", "move that one to desktop"); Back(false, "close the calculator", "open italy photos", "delete panda notes", "find it support number", "open that file called notes");
Other(true, "what time is it in New York", "what's the time in London", "what's the date tomorrow", "what day is it in 10 days", "what time is it in Tokyo right now"); Other(false, "what time is it", "what time is it now", "what's the date today", "what day is it", "what's the date", "what's the time please");
void Says(string q, string? want) { all++; var r = Bolt.Shell.Core.OwnAnswers.For(q); if (want is null ? r is not null : r is null || !r.Contains(want)) { bad++; Console.WriteLine($"SAYS want {want ?? "nothing"}: {q} -> {r ?? "nothing"}"); } }
foreach (var (q, a) in new (string, string?)[] {
    ("What is 12 times 12?", "144"), ("what's 15% of 2400", "360"), ("15 percent of 2,400", "360"), ("calculate 5 plus 3 times 2", "11"), ("what is 100 divided by 8", "12.5"), ("what's 10 - 3 - 2", "5"),
    ("twenty five times four", "100"), ("what is 7 minus 12", "-5"), ("10 divided by 0", "zero"), ("square root of 144", "12"), ("what is 9 squared", "81"), ("what is 3 x 4", "12"), ("what's 1.5 plus 2.25", "3.75"),
    ("how many kilometres in 26.2 miles", "42.16"), ("convert 10 kilos to pounds", "22.05"), ("5 feet in centimeters", "152.4"), ("what is 100 fahrenheit in celsius", "37.8"), ("30 degrees celsius to fahrenheit", "86"),
    ("30°C in °F", "86"), ("how many minutes in a day", "1,440"), ("how many seconds are in an hour", "3,600"),
    ("what's the date tomorrow", "Tomorrow is"), ("what day is it tomorrow", "Tomorrow is"), ("what day was it yesterday", "Yesterday was"), ("what day is it in 10 days", "That will be"), ("what day is tomorrow", "Tomorrow is"), ("what is the date 2 weeks from now", "That will be"),
    ("how much battery do I have left", ""), ("is my laptop charging", ""), ("what's my battery percentage", ""), ("battery level", ""), ("how much battery is left?", ""), ("how much storage do I have left", "GB"), ("how much space is left on my laptop", "GB"),
    ("how do you spell rhythm", "R, H, Y, T, H, M"), ("how is colour spelled", "C, O, L"), ("spell necessary", "N, E, C, E, S, S, A, R, Y"), ("flip a coin", "s"), ("roll a dice", "You rolled"), ("pick a number between 5 and 5", "5"),
    ("how many days until Christmas", "25 December"), ("how many days till January 1st", "1 January"), ("how long until 15 August", "15 August"), ("how many days left until new year", "1 January"), ("how many days until february 29", "29 February"),
    ("Thank you!", "welcome"), ("who are you?", "Bolt"),
    ("how long until the meeting", null), ("how do you spell", null), ("how many days until my birthday", null), ("thank you card ideas", null), ("who are you talking to", null), ("how do you cook rice", null), ("how is john", null),
    ("what is love", null), ("what's 5 star hotel", null), ("how many people live in India", null), ("will my battery last two hours", null), ("tell me when my battery drops below 15%", null), ("what day is Diwali", null),
    ("open calculator and work out 5 times 6", null), ("what is 5 times 6 in calculator", null), ("how many miles in 5 kilos", null), ("what is the 7 plus", null), ("set the brightness to 45%", null), ("how much space does Chrome use", null),
    ("what time is it in 10 days", null), ("who won 2 minus 1", null), ("how much battery does my phone have", null), ("convert this to pdf", null), ("what's the weather tomorrow", null) }) Says(q, a);
Console.WriteLine($"{all - bad} of {all} right");
return bad == 0 ? 0 : 1;
