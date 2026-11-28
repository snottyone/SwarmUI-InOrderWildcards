using System.Runtime.CompilerServices;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace InOrderWildcardsExtension;

/// <summary>Adds the prompt tag &lt;inorder:file&gt;: like &lt;wildcard:file&gt;, but each generation takes the NEXT line of the file
/// (line 1, 2, 3 ... and back to the top after the last), while every wildcard inside that line stays random as usual.
/// Swarm's own 'Wildcard Seed Behavior: Index' can't do this - it walks every wildcard in the prompt in step.</summary>
public class InOrderWildcards : Extension
{
    /// <summary>Guards <see cref="Positions"/>.</summary>
    public static readonly object PositionLock = new();

    /// <summary>Per wildcard file: which content the position belongs to (an edited file starts at the top again) and the next line to use.</summary>
    public static readonly Dictionary<string, (int Content, int Next)> Positions = [];

    /// <summary>Lines already taken for one image, so a second parse of the same image (or the same tag twice in one prompt)
    /// gets the same line instead of moving on.</summary>
    public static readonly ConditionalWeakTable<T2IParamInput, Dictionary<string, int>> Taken = new();

    /// <inheritdoc/>
    public override void OnInit()
    {
        T2IPromptHandling.PromptTagProcessors["inorder"] = ProcessInOrder;
        T2IPromptHandling.PromptTagLengthEstimators["inorder"] = (data, context) => T2IPromptHandling.PromptTagLengthEstimators["wildcard"](data, context);
    }

    /// <summary>Content key of a wildcard's lines (same lines = same key, within this run of Swarm).</summary>
    public static int ContentKey(string[] options)
    {
        return HashCode.Combine(options.Length, string.Join('\n', options).GetHashCode());
    }

    /// <summary>The line number (0-based) this image uses from the given wildcard file.</summary>
    public static int TakeLine(T2IParamInput input, string card, string[] options)
    {
        lock (PositionLock)
        {
            Dictionary<string, int> mine = Taken.GetOrCreateValue(input);
            if (mine.TryGetValue(card, out int already))
            {
                return already % options.Length;
            }
            int content = ContentKey(options);
            int index = 0;
            if (Positions.TryGetValue(card, out (int Content, int Next) pos) && pos.Content == content)
            {
                index = pos.Next % options.Length;
            }
            Positions[card] = (content, index + 1);
            mine[card] = index;
            return index;
        }
    }

    /// <summary>The &lt;inorder:file&gt; tag.</summary>
    public static string ProcessInOrder(string data, T2IPromptHandling.PromptTagContext context)
    {
        data = context.Parse(data).Trim();
        string card = T2IParamTypes.GetBestInList(data, WildcardsHelper.ListFiles);
        if (card is null)
        {
            context.TrackWarning($"In-order wildcard '{data}' does not match any wildcard file and will be ignored.");
            return null;
        }
        WildcardsHelper.Wildcard wildcard = WildcardsHelper.GetWildcard(card);
        string[] options = wildcard.Options;
        if (options.Length == 0)
        {
            return "";
        }
        if (!context.Input.ExtraMeta.TryGetValue("used_wildcards", out object used) || used is not List<string> usedList)
        {
            usedList = [];
            context.Input.ExtraMeta["used_wildcards"] = usedList;
        }
        usedList.Add(card);
        int index = TakeLine(context.Input, card, options);
        context.Input.ExtraMeta[$"inorder_{card}"] = $"line {index + 1} of {options.Length}";
        return context.Parse(options[index]).Trim();
    }
}
