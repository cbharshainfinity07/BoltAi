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
Console.WriteLine($"{all - bad} of {all} right");
return bad == 0 ? 0 : 1;
