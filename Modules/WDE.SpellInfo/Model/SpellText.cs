using System.Collections.Generic;
using System.Text;

namespace WDE.SpellInfo.Model;

/// <summary>SpellWork's text styles; the view maps them to brushes of the current theme.</summary>
public enum SpellTextStyle : byte
{
    Default,
    Bold,
    BlueBold,
    Blue,
    Red,
    Purple,
}

public readonly struct SpellTextRun
{
    public readonly string Text;
    public readonly SpellTextStyle Style;
    /// <summary>The spell the run names (0: none) - clicking it opens that spell.</summary>
    public readonly int SpellLink;

    public SpellTextRun(string text, SpellTextStyle style, int spellLink)
    {
        Text = text;
        Style = style;
        SpellLink = spellLink;
    }
}

/// <summary>The spell info page text: styled runs, like SpellWork's rich text box.</summary>
public sealed class SpellText
{
    public List<SpellTextRun> Runs { get; } = new();

    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var run in Runs)
            text.Append(run.Text);
        return text.ToString();
    }
}

/// <summary>Appends styled text, SpellWork's IRichTextBox style: a current style + plain appends.</summary>
internal sealed class SpellTextBuilder
{
    private readonly SpellText text = new();
    private readonly StringBuilder pending = new();
    private SpellTextStyle style;

    public SpellText Result
    {
        get
        {
            Flush();
            return text;
        }
    }

    public SpellTextStyle Style
    {
        get => style;
        set
        {
            if (style == value)
                return;
            Flush();
            style = value;
        }
    }

    public void SetDefaultStyle() => Style = SpellTextStyle.Default;
    public void SetBold() => Style = SpellTextStyle.Bold;

    public void Append(string value) => pending.Append(value);
    public void AppendLine() => pending.Append('\n');
    public void AppendLine(string value) => pending.Append(value).Append('\n');

    /// <summary>A spell name that opens the spell when clicked.</summary>
    public void AppendSpell(int spellId, string value)
    {
        Flush();
        text.Runs.Add(new SpellTextRun(value, style, spellId));
    }

    private void Flush()
    {
        if (pending.Length == 0)
            return;
        text.Runs.Add(new SpellTextRun(pending.ToString(), style, 0));
        pending.Clear();
    }
}
