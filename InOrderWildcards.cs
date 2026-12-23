using System.Globalization;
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
/// Swarm's own 'Wildcard Seed Behavior: Index' can't do this - it walks every wildcard in the prompt in step.
/// Lists: &lt;inorder:a|b|c&gt; works like &lt;random:a|b|c&gt; (same separators), but each generation takes the NEXT option.
/// Number ranges count through (1-5: 1..5; 0.5-1.5: steps of the last digit written), also inside a list (1-3|cat: 1, 2, 3, cat).
/// A list is known by its text: changing it starts it over at the first option.</summary>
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

    /// <summary>Fills the extension's info, shown in Server > Extensions.</summary>
    public InOrderWildcards()
    {
        ExtensionAuthor = "Snotty";
        Description = "Goes through a wildcard line by line instead of at random, one line per image. Also for lists: <inorder:a|b|c>.";
        License = "MIT";
        ReadmeURL = "https://github.com/snottyone/SwarmUI-InOrderWildcards";
        Tags = ["ui"];
    }

    /// <inheritdoc/>
    public override void OnInit()
    {
        T2IPromptHandling.PromptTagProcessors["inorder"] = ProcessInOrder;
        T2IPromptHandling.PromptTagLengthEstimators["inorder"] = (data, context) => IsList(data)
            ? T2IPromptHandling.PromptTagLengthEstimators["random"](data, context)
            : T2IPromptHandling.PromptTagLengthEstimators["wildcard"](UpTo(data, ','), context);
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

    /// <summary>Prefix of the position keys of lists, so they never clash with wildcard file names ('|' can't be in a file name).</summary>
    public const string ListKeyPrefix = "|list|";

    /// <summary>One option of a list: plain text (one value), or a number range (one value per number:
    /// <see cref="From"/> + <see cref="Step"/> × n, written with <see cref="Decimals"/> decimals).</summary>
    public record class ListPart(string Text, long Count, bool IsRange = false, decimal From = 0, decimal Step = 0, int Decimals = 0);

    /// <summary>Digits after the decimal point as written ("1.50" = 2).</summary>
    public static int DecimalsOf(string number)
    {
        int dot = number.IndexOf('.');
        return dot < 0 ? 0 : number.Length - dot - 1;
    }

    /// <summary>The number range an option is ("1-5", "0.5-1.5", "5-1" counts down), or null. Like Swarm's random: split at the
    /// first '-', both sides plain numbers. Steps are 1 of the last digit written (0.5-1.5: 0.1). Null if it has more values than a long holds.</summary>
    public static ListPart RangeOf(string option)
    {
        option = option.Trim();
        int dash = option.IndexOf('-');
        if (dash < 0)
        {
            return null;
        }
        string a = option[..dash].Trim(), b = option[(dash + 1)..].Trim();
        if (!decimal.TryParse(a, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal from)
            || !decimal.TryParse(b, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal to))
        {
            return null;
        }
        int decimals = Math.Max(DecimalsOf(a), DecimalsOf(b));
        if (decimals > 20)
        {
            return null;
        }
        decimal step = 1m;
        for (int i = 0; i < decimals; i++)
        {
            step /= 10;
        }
        decimal steps;
        try
        {
            steps = Math.Floor(Math.Abs(to - from) / step);
        }
        catch (OverflowException)
        {
            return null;
        }
        if (steps >= long.MaxValue)
        {
            return null;
        }
        return new ListPart(option, (long)steps + 1, true, from, to < from ? -step : step, decimals);
    }

    /// <summary>True if the tag holds a list - a '|' outside nested tags, or a number range alone - rather than a wildcard file name.</summary>
    public static bool IsList(string data)
    {
        int depth = 0;
        foreach (char c in data)
        {
            if (c == '<')
            {
                depth++;
            }
            else if (c == '>')
            {
                depth--;
            }
            else if (c == '|' && depth == 0)
            {
                return true;
            }
        }
        return RangeOf(data) is not null;
    }

    /// <summary>The options of a list, split like Swarm's random ('|', or '||' if there is one).</summary>
    public static List<ListPart> ListParts(string data)
    {
        return [.. T2IPromptHandling.SplitSmart(data).Select(o => RangeOf(o) ?? new ListPart(o, 1))];
    }

    /// <summary>Value number <paramref name="index"/> (0-based) of the list: the option's raw text, or the number of a range.
    /// <paramref name="isText"/> tells which.</summary>
    public static string ValueAt(List<ListPart> parts, long index, out bool isText)
    {
        isText = false;
        foreach (ListPart part in parts)
        {
            if (index < part.Count)
            {
                if (!part.IsRange)
                {
                    isText = true;
                    return part.Text;
                }
                return (part.From + part.Step * index).ToString($"F{part.Decimals}", CultureInfo.InvariantCulture);
            }
            index -= part.Count;
        }
        return "";
    }

    /// <summary>The value (0-based) of the list this image uses. Like <see cref="TakeLine"/>: the same image (or the same list twice in
    /// one prompt) gets the same value; values of stopped jobs are taken again first, in order.</summary>
    public static int TakeOption(object input, string key, int count, CancellationToken stop, out string ticket)
    {
        ticket = null;
        if (count < 1)
        {
            return -1;
        }
        lock (PositionLock)
        {
            Dictionary<string, int> mine = input is T2IParamInput realInput ? Taken.GetOrCreateValue(realInput) : null;
            if (mine is not null && mine.TryGetValue(key, out int already))
            {
                return already;
            }
            List<int> back = CollectStopped(key);
            int found = -1;
            while (back.Count > 0)
            {
                int i = back[0];
                back.RemoveAt(0);
                if (i < count)
                {
                    found = i;
                    break;
                }
            }
            if (found < 0)
            {
                found = Positions.TryGetValue(key, out int p) && p >= 0 && p < count ? p : 0;
                Positions[key] = (found + 1) % count;
            }
            if (mine is not null)
            {
                mine[key] = found;
            }
            ticket = $"{++TicketCounter}";
            Outstanding[ticket] = new(key, found, stop, TicketCounter);
            if (Outstanding.Count > MaxOutstanding)
            {
                Outstanding.Remove(Outstanding.MinBy(kv => kv.Value.Order).Key);
            }
            return found;
        }
    }

    /// <summary>The &lt;inorder:a|b|c&gt; tag: the next option of the list. Tags inside an option stay random.</summary>
    public static string ProcessList(string data, T2IPromptHandling.PromptTagContext context)
    {
        List<ListPart> parts = ListParts(data);
        long total = 0;
        foreach (ListPart part in parts)
        {
            total += part.Count;
            if (total > int.MaxValue)
            {
                context.TrackWarning($"In-order list '{data}' has too many values and is ignored.");
                return null;
            }
        }
        string key = ListKeyPrefix + data.Trim();
        int index = TakeOption(context.Input, key, (int)total, context.Input.InterruptToken, out string ticket);
        if (index < 0)
        {
            return "";
        }
        if (ticket is not null)
        {
            context.Input.ExtraMeta[TicketKey + key] = ticket;
        }
        string value = ValueAt(parts, index, out bool isText);
        return isText ? context.Parse(value).Trim() : value;
    }

    /// <summary>The &lt;inorder:file&gt; tag, with optional start=N / s=N, repeat / r, repeat=N / r=N - or a list &lt;inorder:a|b|c&gt;.</summary>
    public static string ProcessInOrder(string data, T2IPromptHandling.PromptTagContext context)
    {
        if (IsList(data))
        {
            return ProcessList(data, context);
        }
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
