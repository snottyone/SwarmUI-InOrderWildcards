using System.Runtime.CompilerServices;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace InOrderWildcardsExtension;

/// <summary>Adds the prompt tag &lt;inorder:file&gt;: like &lt;wildcard:file&gt;, but each generation takes the NEXT line of the file,
/// top to bottom and back to the top after the last, while every wildcard inside that line stays random as usual.
/// Positions are real file line numbers (as in an editor): '#' lines and empty lines are skipped, so commenting a line out
/// or back in never shifts the others. &lt;inorder:file,start=N&gt; jumps to file line N once - when start= is added or its
/// number changed - and then carries on.
/// Swarm's own 'Wildcard Seed Behavior: Index' can't do this - it walks every wildcard in the prompt in step.</summary>
public class InOrderWildcards : Extension
{
    /// <summary>Guards <see cref="Positions"/> and <see cref="LastStart"/>.</summary>
    public static readonly object PositionLock = new();

    /// <summary>Per wildcard file: the file line (0-based) to look at next.</summary>
    public static readonly Dictionary<string, int> Positions = [];

    /// <summary>Per wildcard file: the start= text of the last prompt that used it (null = none). Only a start= that differs
    /// from it (added, or its number changed) moves the position.</summary>
    public static readonly Dictionary<string, string> LastStart = [];

    /// <summary>File line already taken for one image, so a second parse of the same image (or the same tag twice in one prompt)
    /// gets the same line instead of moving on.</summary>
    public static readonly ConditionalWeakTable<T2IParamInput, Dictionary<string, int>> Taken = new();

    /// <inheritdoc/>
    public override void OnInit()
    {
        T2IPromptHandling.PromptTagProcessors["inorder"] = ProcessInOrder;
        T2IPromptHandling.PromptTagLengthEstimators["inorder"] = (data, context) => T2IPromptHandling.PromptTagLengthEstimators["wildcard"](UpTo(data, ','), context);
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

    /// <summary>The file line (0-based) this image uses, or -1 if the file has no active line.
    /// <paramref name="start"/> is the 'start=' text of this prompt (null if none), <paramref name="startLine"/> its line (1-based).</summary>
    public static int TakeLine(object input, string card, string[] lines, string start, int startLine)
    {
        lock (PositionLock)
        {
            Dictionary<string, int> mine = input is T2IParamInput realInput ? Taken.GetOrCreateValue(realInput) : null;
            if (mine is not null && mine.TryGetValue(card, out int already))
            {
                return already;
            }
            int pos = Positions.TryGetValue(card, out int p) ? p : 0;
            LastStart.TryGetValue(card, out string lastStart);
            if (start != lastStart)
            {
                if (start is not null)
                {
                    pos = startLine - 1;
                }
                LastStart[card] = start;
            }
            if (pos < 0 || pos >= lines.Length)
            {
                pos = 0;
            }
            int found = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                int line = (pos + i) % lines.Length;
                if (LineText(lines[line]) != "")
                {
                    found = line;
                    break;
                }
            }
            if (found >= 0)
            {
                Positions[card] = found + 1;
                if (mine is not null)
                {
                    mine[card] = found;
                }
            }
            return found;
        }
    }

    /// <summary>The &lt;inorder:file&gt; / &lt;inorder:file,start=N&gt; tag.</summary>
    public static string ProcessInOrder(string data, T2IPromptHandling.PromptTagContext context)
    {
        string[] parts = context.Parse(data).Split(',');
        string name = parts[0].Trim();
        string start = null;
        int startLine = 1;
        foreach (string part in parts.Skip(1))
        {
            string p = part.Trim();
            if (p.StartsWith("start=", StringComparison.OrdinalIgnoreCase) && int.TryParse(p["start=".Length..].Trim(), out int n) && n >= 1)
            {
                start = p["start=".Length..].Trim();
                startLine = n;
            }
            else if (p != "")
            {
                context.TrackWarning($"In-order wildcard '{name}': '{p}' is not understood (use start=N with a line number from 1) and is ignored.");
            }
        }
        string card = T2IParamTypes.GetBestInList(name, WildcardsHelper.ListFiles);
        if (card is null)
        {
            context.TrackWarning($"In-order wildcard '{name}' does not match any wildcard file and will be ignored.");
            return null;
        }
        WildcardsHelper.Wildcard wildcard = WildcardsHelper.GetWildcard(card);
        string[] lines = FileLines(wildcard.Raw);
        int index = TakeLine(context.Input, card, lines, start, startLine);
        if (index < 0)
        {
            return "";
        }
        if (!context.Input.ExtraMeta.TryGetValue("used_wildcards", out object used) || used is not List<string> usedList)
        {
            usedList = [];
            context.Input.ExtraMeta["used_wildcards"] = usedList;
        }
        usedList.Add(card);
        // the tag that redoes this line - the metadata's copy button puts exactly this on the clipboard
        context.Input.ExtraMeta[$"inorder_{card}"] = $"<inorder:{card}, start={index + 1}>";
        return context.Parse(LineText(lines[index])).Trim();
    }
}
