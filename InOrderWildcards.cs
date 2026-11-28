using System.Runtime.CompilerServices;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace InOrderWildcardsExtension;

/// <summary>Adds the prompt tag &lt;inorder:file&gt;: like &lt;wildcard:file&gt;, but each generation takes the NEXT line of the file,
/// top to bottom and back to the top after the last, while every wildcard inside that line stays random as usual.
/// Positions are real file line numbers (as in an editor): '#' lines and empty lines are skipped, so commenting a line out
/// or back in never shifts the others. &lt;inorder:file,start=N&gt; jumps to file line N once - when start= is added or its
/// number changed - and then carries on. 'repeat' (r) repeats that one line; 'repeat=M' (r=M) loops over lines start..M
/// Without start=, 'repeat=M' repeats line M. Short forms: s=N, r, r=M.
/// A job takes its line when Swarm prepares it - before it waits for a backend - so a stopped job (queued or mid-generation)
/// gives its line back and the next job takes it again.
/// Swarm's own 'Wildcard Seed Behavior: Index' can't do this - it walks every wildcard in the prompt in step.</summary>
public class InOrderWildcards : Extension
{
    /// <summary>Guards all the static state below.</summary>
    public static readonly object PositionLock = new();

    /// <summary>Per wildcard file: the file line (0-based) to look at next.</summary>
    public static readonly Dictionary<string, int> Positions = [];

    /// <summary>Per wildcard file: the start= text of the last prompt that used it (null = none). Only a start= that differs
    /// from it (added, or its number changed) moves the position.</summary>
    public static readonly Dictionary<string, string> LastStart = [];

    /// <summary>File line already taken for one image, so a second parse of the same image (or the same tag twice in one prompt)
    /// gets the same line instead of moving on.</summary>
    public static readonly ConditionalWeakTable<T2IParamInput, Dictionary<string, int>> Taken = new();

    /// <summary>A line handed to a job whose picture hasn't arrived yet.</summary>
    public record class Pending(string Card, int Line, CancellationToken Stop, long Order);

    /// <summary>Lines handed out and not yet turned into a picture, by ticket.</summary>
    public static readonly Dictionary<string, Pending> Outstanding = [];

    /// <summary>Per wildcard file: lines of stopped jobs, to be taken again before moving on (in the order they were first handed out).</summary>
    public static readonly Dictionary<string, List<int>> GivenBack = [];

    /// <summary>Counter for tickets and their order.</summary>
    public static long TicketCounter = 0;

    /// <summary>ExtraMeta key prefix of a job's ticket. Removed before the metadata is written.</summary>
    public const string TicketKey = "inorder_ticket_";

    /// <summary>At most this many outstanding lines are remembered (jobs that failed without a stop never report back).</summary>
    public const int MaxOutstanding = 200;

    /// <inheritdoc/>
    public override void OnInit()
    {
        T2IPromptHandling.PromptTagProcessors["inorder"] = ProcessInOrder;
        T2IPromptHandling.PromptTagLengthEstimators["inorder"] = (data, context) => T2IPromptHandling.PromptTagLengthEstimators["wildcard"](UpTo(data, ','), context);
        T2IEngine.PostGenerateEvent += PictureArrived;
        ScriptFiles.Add("Assets/inorder.js");
    }

    /// <summary>A picture arrived: its line is used for good. The ticket never reaches the image's metadata.</summary>
    public static void PictureArrived(T2IEngine.PostGenerationEventParams e)
    {
        List<string> keys = [.. e.UserInput.ExtraMeta.Keys.Where(k => k.StartsWith(TicketKey))];
        foreach (string key in keys)
        {
            if (!e.UserInput.ExtraMeta.ContainsKey("intermediate"))
            {
                Delivered($"{e.UserInput.ExtraMeta[key]}");
            }
            e.UserInput.ExtraMeta.Remove(key);
        }
    }

    /// <summary>The picture of this ticket's line was made.</summary>
    public static void Delivered(string ticket)
    {
        lock (PositionLock)
        {
            Outstanding.Remove(ticket);
        }
    }

    /// <summary>The text before the first <paramref name="c"/> (all of it if there is none).</summary>
    public static string UpTo(string s, char c)
    {
        int i = s.IndexOf(c);
        return i < 0 ? s : s[..i];
    }

    /// <summary>A file line's prompt text the way Swarm reads wildcard lines (everything after '#' cut), or "" for a '#' or empty line.</summary>
    public static string LineText(string line)
    {
        return UpTo(line, '#').Trim().Replace("\\n", "\n");
    }

    /// <summary>The file's lines as an editor shows them (no extra empty line for a final line break).</summary>
    public static string[] FileLines(string raw)
    {
        string[] lines = (raw ?? "").Split('\n');
        if (lines.Length > 1 && lines[^1] == "")
        {
            lines = lines[..^1];
        }
        return lines;
    }

    /// <summary>Moves the lines of stopped jobs of this file to <see cref="GivenBack"/>. Call inside the lock.</summary>
    public static List<int> CollectStopped(string card)
    {
        if (!GivenBack.TryGetValue(card, out List<int> back))
        {
            back = [];
            GivenBack[card] = back;
        }
        foreach ((string ticket, Pending p) in Outstanding.Where(kv => kv.Value.Card == card && kv.Value.Stop.IsCancellationRequested).OrderBy(kv => kv.Value.Order).ToList())
        {
            Outstanding.Remove(ticket);
            if (!back.Contains(p.Line))
            {
                back.Add(p.Line);
            }
        }
        return back;
    }


    /// <summary>What a tag asks for. <see cref="Start"/>: the start= text (null if none), <see cref="StartLine"/> its line (1-based).
    /// <see cref="Repeat"/>: repeat/r given; <see cref="RepeatEnd"/>: repeat=N's line (1-based, 0 = repeat one line).</summary>
    public record class TagOptions(string Start = null, int StartLine = 1, bool Repeat = false, int RepeatEnd = 0);

    /// <summary>Per wildcard file: which repeat the last prompt asked for (null = none). A different one starts a new range.</summary>
    public static readonly Dictionary<string, string> LastRepeat = [];

    /// <summary>Per wildcard file: first line (0-based) of the repeat range, for a repeat without start= (the line it was on when the repeat came in).</summary>
    public static readonly Dictionary<string, int> RepeatAnchor = [];

    /// <summary>First active line at or after <paramref name="from"/> within lines first..last (wrapping inside that range), or -1.</summary>
    public static int NextActive(string[] lines, int from, int first, int last)
    {
        int count = last - first + 1;
        if (count <= 0)
        {
            return -1;
        }
        if (from < first || from > last)
        {
            from = first;
        }
        for (int i = 0; i < count; i++)
        {
            int line = first + (from - first + i) % count;
            if (LineText(lines[line]) != "")
            {
                return line;
            }
        }
        return -1;
    }

    /// <summary>The file line (0-based) this image uses, or -1 if the file has no active line.
    /// <paramref name="stop"/> is the job's stop token; <paramref name="ticket"/> comes back for <see cref="Delivered"/>;
    /// <paramref name="warning"/> is a note for Swarm's warnings (null if none).</summary>
    public static int TakeLine(object input, string card, string[] lines, TagOptions opt, CancellationToken stop, out string ticket, out string warning)
    {
        ticket = null;
        warning = null;
        if (lines.Length == 0)
        {
            return -1;
        }
        lock (PositionLock)
        {
            Dictionary<string, int> mine = input is T2IParamInput realInput ? Taken.GetOrCreateValue(realInput) : null;
            if (mine is not null && mine.TryGetValue(card, out int already))
            {
                return already;
            }
            List<int> back = CollectStopped(card);
            int pos = Positions.TryGetValue(card, out int p) ? p : 0;
            if (pos < 0 || pos >= lines.Length)
            {
                pos = 0;
            }
            LastStart.TryGetValue(card, out string lastStart);
            if (opt.Start != lastStart)
            {
                if (opt.Start is not null)
                {
                    pos = Math.Min(opt.StartLine - 1, lines.Length - 1);
                    back.Clear(); // a jump wins over lines of stopped jobs
                }
                LastStart[card] = opt.Start;
            }
            string repeatKey = opt.Repeat ? $"{opt.RepeatEnd}|{opt.Start}" : null;
            LastRepeat.TryGetValue(card, out string lastRepeat);
            if (repeatKey != lastRepeat)
            {
                RepeatAnchor.Remove(card);
                LastRepeat[card] = repeatKey;
            }
            // the range this picture may use: the whole file, or the repeat range
            int first = 0, last = lines.Length - 1;
            if (opt.Repeat && opt.Start is null && opt.RepeatEnd > 0)
            {
                // repeat=N without start=: repeat line N, wherever the file stands (owner: 'it should loop line 65, no matter where it thinks it should be')
                opt = opt with { Start = $"{opt.RepeatEnd}", StartLine = opt.RepeatEnd, RepeatEnd = 0 };
            }
            if (opt.Repeat)
            {
                int anchor;
                if (opt.Start is not null)
                {
                    anchor = Math.Min(opt.StartLine - 1, lines.Length - 1);
                }
                else if (!RepeatAnchor.TryGetValue(card, out anchor))
                {
                    anchor = Math.Max(0, NextActive(lines, pos, 0, lines.Length - 1));
                    RepeatAnchor[card] = anchor;
                }
                if (opt.RepeatEnd == 0)
                {
                    if (LineText(lines[anchor]) == "")
                    {
                        int next = NextActive(lines, anchor, 0, lines.Length - 1);
                        warning = $"line {anchor + 1} is a '#' or empty line - repeating line {next + 1} instead";
                        anchor = Math.Max(0, next);
                    }
                    first = last = anchor;
                }
                else if (opt.RepeatEnd - 1 < anchor)
                {
                    warning = $"repeat={opt.RepeatEnd} ends before the start line {anchor + 1} - repeat ignored";
                }
                else
                {
                    first = anchor;
                    last = Math.Min(opt.RepeatEnd - 1, lines.Length - 1);
                    if (NextActive(lines, first, first, last) < 0)
                    {
                        warning = $"lines {first + 1}-{last + 1} are all '#' or empty - repeat ignored";
                        first = 0;
                        last = lines.Length - 1;
                    }
                }
            }
            int found = -1;
            bool fromBack = false;
            while (back.Count > 0)
            {
                int line = back[0];
                back.RemoveAt(0);
                if (line >= first && line <= last && line < lines.Length && LineText(lines[line]) != "")
                {
                    found = line;
                    fromBack = true;
                    break;
                }
            }
            if (found < 0)
            {
                found = NextActive(lines, pos, first, last);
            }
            if (found < 0)
            {
                return -1;
            }
            if (!fromBack)
            {
                Positions[card] = found + 1;
            }
            if (mine is not null)
            {
                mine[card] = found;
            }
            ticket = $"{++TicketCounter}";
            Outstanding[ticket] = new(card, found, stop, TicketCounter);
            if (Outstanding.Count > MaxOutstanding)
            {
                Outstanding.Remove(Outstanding.MinBy(kv => kv.Value.Order).Key);
            }
            return found;
        }
    }

    /// <summary>Reads the options after the file name: start=N / s=N, repeat / r, repeat=N / r=N. Unknown parts go to <paramref name="unknown"/>.</summary>
    public static TagOptions ParseOptions(IEnumerable<string> parts, List<string> unknown)
    {
        TagOptions opt = new();
        foreach (string part in parts)
        {
            string p = part.Trim();
            if (p == "")
            {
                continue;
            }
            string key = UpTo(p, '=').Trim().ToLowerInvariant();
            string value = p.Contains('=') ? p[(p.IndexOf('=') + 1)..].Trim() : null;
            if ((key == "start" || key == "s") && int.TryParse(value, out int n) && n >= 1)
            {
                opt = opt with { Start = value, StartLine = n };
            }
            else if ((key == "repeat" || key == "r") && value is null)
            {
                opt = opt with { Repeat = true, RepeatEnd = 0 };
            }
            else if ((key == "repeat" || key == "r") && int.TryParse(value, out int end) && end >= 1)
            {
                opt = opt with { Repeat = true, RepeatEnd = end };
            }
            else
            {
                unknown.Add(p);
            }
        }
        return opt;
    }

    /// <summary>The &lt;inorder:file&gt; tag, with optional start=N / s=N, repeat / r, repeat=N / r=N.</summary>
    public static string ProcessInOrder(string data, T2IPromptHandling.PromptTagContext context)
    {
        string[] parts = context.Parse(data).Split(',');
        string name = parts[0].Trim();
        List<string> unknown = [];
        TagOptions opt = ParseOptions(parts.Skip(1), unknown);
        foreach (string u in unknown)
        {
            context.TrackWarning($"In-order wildcard '{name}': '{u}' is not understood (use start=N, repeat or repeat=N) and is ignored.");
        }
        string card = T2IParamTypes.GetBestInList(name, WildcardsHelper.ListFiles);
        if (card is null)
        {
            context.TrackWarning($"In-order wildcard '{name}' does not match any wildcard file and will be ignored.");
            return null;
        }
        WildcardsHelper.Wildcard wildcard = WildcardsHelper.GetWildcard(card);
        string[] lines = FileLines(wildcard.Raw);
        int index = TakeLine(context.Input, card, lines, opt, context.Input.InterruptToken, out string ticket, out string warning);
        if (warning is not null)
        {
            context.TrackWarning($"In-order wildcard '{name}': {warning}.");
        }
        if (index < 0)
        {
            return "";
        }
        if (ticket is not null)
        {
            context.Input.ExtraMeta[TicketKey + card] = ticket;
        }
        if (!context.Input.ExtraMeta.TryGetValue("used_wildcards", out object used) || used is not List<string> usedList)
        {
            usedList = [];
            context.Input.ExtraMeta["used_wildcards"] = usedList;
        }
        usedList.Add(card);
        // shown as 'line N of M'; the copy icon next to it copies the tag that redoes the line (Assets/inorder.js)
        context.Input.ExtraMeta[$"inorder_{card}"] = $"line {index + 1} of {lines.Length}";
        return context.Parse(LineText(lines[index])).Trim();
    }
}
