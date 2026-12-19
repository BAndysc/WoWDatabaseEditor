using System.Buffers;
using System.Globalization;
using System.Text;

namespace WDE.ClientData.Spells;

/// <summary>
/// Substitutes the client's spell description tokens with the spell's values:
/// <c>$s1 $m1 $M1 $w1 $o1 $t1 $a1 $A1 $b1 $e1 $q1 $x1 $d $r $R $n $u $h $i $v $z</c> (optionally of another spell:
/// <c>$12345s1</c>), <c>$/1000;s1</c> and <c>$*2;s1</c>, <c>${expression}.decimals</c>, description variables
/// <c>$&lt;name&gt;</c>, <c>$@spelldesc / spellname / spelltooltip / auradesc</c>, plural / gender forms
/// <c>$lone:many;</c> <c>$gmale:female;</c>; strips UI markup (<c>|c..|r</c>, <c>|T..|t</c>). Conditions
/// (<c>$?s123[a][b]</c>) depend on the player: in text every branch is kept, marked; inside values the base branch
/// (no talents / auras) is used. Values the client computes at run time stay symbolic ("[x% of Spell Power]").
/// <para>Parses spans and writes straight into the output builder: besides the result, strings are made only for
/// the rare symbolic leftovers. One instance per thread (it keeps scratch buffers).</para>
/// </summary>
public sealed class SpellDescriptionRenderer
{
    // variables chain (genesis1 -> genesis5 -> mult): deep enough for those, still stops cycles
    private const int MaxDepth = 16;
    private const string LevelScaling = "level scaling";
    private const string SpellPower = "Spell Power";
    private const string AttackPower = "Attack Power";
    private const string RangedAttackPower = "Ranged Attack Power";

    private readonly SpellSchema schema;
    private readonly Stack<StringBuilder> builders = new();
    // decoded texts (descriptions of referenced spells, description variables) of the current Render call
    private readonly List<char[]> rented = new();
    private int variablesSpell = -1;
    private ReadOnlyMemory<char> variablesText;
    private double lastNumber = 2;

    public SpellDescriptionRenderer(SpellSchema schema) => this.schema = schema;

    /// <summary>The text with its tokens substituted (the same instance when there's nothing to substitute).</summary>
    public string Render(int spellId, string text)
    {
        if (text.AsSpan().IndexOfAny('$', '|') < 0)
            return text;
        var output = Rent();
        Render(spellId, text, output);
        var result = output.ToString();
        Return(output);
        return result;
    }

    /// <summary>Appends the text with its tokens substituted.</summary>
    public void Render(int spellId, ReadOnlySpan<char> text, StringBuilder output)
    {
        try
        {
            lastNumber = 2;
            RenderInto(spellId, text, 0, false, output);
        }
        finally
        {
            foreach (var buffer in rented)
                ArrayPool<char>.Shared.Return(buffer);
            rented.Clear();
            variablesSpell = -1;
            variablesText = default;
        }
    }

    private StringBuilder Rent() => builders.Count > 0 ? builders.Pop() : new StringBuilder(256);

    private void Return(StringBuilder builder)
    {
        builder.Clear();
        builders.Push(builder);
    }

    /// <summary>A UTF-8 text of the mapped file as chars, in a pooled buffer released at the end of the Render call.</summary>
    private ReadOnlyMemory<char> Decode(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return ReadOnlyMemory<char>.Empty;
        var buffer = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(utf8.Length));
        rented.Add(buffer);
        int count = Encoding.UTF8.GetChars(utf8, buffer);
        return new ReadOnlyMemory<char>(buffer, 0, count);
    }

    private static void AppendUtf8(StringBuilder output, ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return;
        char[]? pooled = null;
        Span<char> chars = utf8.Length <= 256 ? stackalloc char[utf8.Length] : (pooled = ArrayPool<char>.Shared.Rent(utf8.Length));
        int count = Encoding.UTF8.GetChars(utf8, chars);
        output.Append(chars.Slice(0, count));
        if (pooled != null)
            ArrayPool<char>.Shared.Return(pooled);
    }

    private void RenderInto(int spellId, ReadOnlySpan<char> text, int depth, bool numeric, StringBuilder output)
    {
        int i = 0;
        while (i < text.Length)
        {
            int special = text.Slice(i).IndexOfAny('$', '|');
            if (special < 0)
            {
                output.Append(text.Slice(i));
                return;
            }
            output.Append(text.Slice(i, special));
            i += special;
            if (i + 1 >= text.Length)
            {
                output.Append(text[i]);
                return;
            }
            i = text[i] == '$' ? Token(spellId, text, i, depth, numeric, output) : Markup(text, i, output);
        }
    }

    /// <summary>Client UI markup: |cAARRGGBB colored text|r, |T texture|t, |A atlas|a, |n new line.</summary>
    private static int Markup(ReadOnlySpan<char> text, int i, StringBuilder output)
    {
        char next = text[i + 1];
        switch (next)
        {
            case 'c' or 'C' when i + 10 <= text.Length:
                return i + 10;
            case 'r' or 'R':
                return i + 2;
            case 'n' or 'N':
                output.Append('\n');
                return i + 2;
            case 'T' or 'A':
            {
                int end = text.Slice(i + 2).IndexOf(next == 'T' ? "|t" : "|a", StringComparison.Ordinal);
                if (end >= 0)
                    return i + 2 + end + 2;
                break;
            }
        }
        output.Append('|');
        return i + 1;
    }

    // ---- values ------------------------------------------------------------------------------------------------

    private enum ValueKind : byte { Number, Stat, Duration, Text }

    /// <summary>A number or range; a multiple of a stat the client knows at run time (Min = the coefficient);
    /// a duration (Min = ms); or a symbolic text.</summary>
    private readonly struct Value
    {
        public readonly ValueKind Kind;
        public readonly double Min, Max;
        public readonly string? Text;

        private Value(ValueKind kind, double min, double max, string? text)
        {
            Kind = kind;
            Min = min;
            Max = max;
            Text = text;
        }

        public static Value Of(double value) => new(ValueKind.Number, value, value, null);
        public static Value Range(double min, double max) => new(ValueKind.Number, min, max, null);
        public static Value OfStat(double coefficient, string stat) => new(ValueKind.Stat, coefficient, coefficient, stat);
        public static Value Duration(long ms) => new(ValueKind.Duration, ms, ms, null);
        public static Value Symbolic(string text) => new(ValueKind.Text, 0, 0, text);

        public bool IsNumber => Kind == ValueKind.Number;
        public bool IsSingle => Kind == ValueKind.Number && Min == Max;

        /// <summary>In arithmetic a duration is its seconds.</summary>
        public Value AsOperand() => Kind == ValueKind.Duration ? Of(Min / 1000.0) : this;

        public void Write(StringBuilder output, int? decimals = null, bool fullPrecision = false)
        {
            switch (Kind)
            {
                case ValueKind.Number:
                    AppendNumber(output, Min, decimals, fullPrecision);
                    if (Min != Max)
                    {
                        output.Append(" to ");
                        AppendNumber(output, Max, decimals, fullPrecision);
                    }
                    break;
                case ValueKind.Stat when ReferenceEquals(Text, LevelScaling):
                    output.Append("[scales with level, x");
                    AppendNumber(output, Min, null, false);
                    output.Append(']');
                    break;
                case ValueKind.Stat:
                    output.Append('[');
                    AppendNumber(output, Min * 100, null, false);
                    output.Append("% of ").Append(Text).Append(']');
                    break;
                case ValueKind.Duration:
                    AppendDuration(output, (long)Min);
                    break;
                default:
                    output.Append(Text);
                    break;
            }
        }

        public override string ToString()
        {
            var builder = new StringBuilder();
            Write(builder);
            return builder.ToString();
        }

        public static Value Op(Value a, Value b, char op)
        {
            a = a.AsOperand();
            b = b.AsOperand();
            if (a.IsNumber && b.IsNumber)
            {
                return op switch
                {
                    '+' => Range(a.Min + b.Min, a.Max + b.Max),
                    '-' => Range(a.Min - b.Max, a.Max - b.Min),
                    '*' => Range(a.Min * b.Min, a.Max * b.Max),
                    '/' => b.Min == 0 || b.Max == 0 ? Of(0) : Range(a.Min / b.Min, a.Max / b.Max),
                    _ => a
                };
            }
            // x*1, x/1, x+0, x-0, 1*x, 0+x
            if (b.IsSingle && ((op is '*' or '/' && b.Min == 1) || (op is '+' or '-' && b.Min == 0)))
                return a;
            if (a.IsSingle && ((op == '*' && a.Min == 1) || (op == '+' && a.Min == 0)))
                return b;
            // k% of a stat scaled by a number stays k% of the stat
            if (a.Kind == ValueKind.Stat && b.IsSingle && op is '*' or '/')
                return op == '*' ? OfStat(a.Min * b.Min, a.Text!) : b.Min == 0 ? a : OfStat(a.Min / b.Min, a.Text!);
            if (b.Kind == ValueKind.Stat && a.IsSingle && op == '*')
                return OfStat(b.Min * a.Min, b.Text!);
            if (a.Kind == ValueKind.Stat && b.Kind == ValueKind.Stat && ReferenceEquals(a.Text, b.Text) && op is '+' or '-')
                return OfStat(op == '+' ? a.Min + b.Min : a.Min - b.Min, a.Text!);
            // the client computes it: kept as an expression (the only strings made besides the result)
            return Symbolic($"{Wrap(a)}{op}{Wrap(b)}");
        }

        private static string Wrap(Value v)
        {
            var text = v.ToString();
            return v.Kind == ValueKind.Text && text.AsSpan().IndexOfAny("+-*/") >= 0 ? $"({text})" : text;
        }
    }

    private static void AppendNumber(StringBuilder output, double value, int? decimals, bool fullPrecision)
    {
        Span<char> buffer = stackalloc char[40];
        int written;
        if (fullPrecision)
            value.TryFormat(buffer, out written, "R", CultureInfo.InvariantCulture);
        else if (decimals is { } d)
        {
            Span<char> format = stackalloc char[2];
            format[0] = 'F';
            format[1] = (char)('0' + Math.Clamp(d, 0, 9));
            value.TryFormat(buffer, out written, format, CultureInfo.InvariantCulture);
        }
        else
        {
            var rounded = Math.Round(value, 2);
            rounded.TryFormat(buffer, out written, rounded == Math.Floor(rounded) ? "0" : "0.##", CultureInfo.InvariantCulture);
        }
        output.Append(buffer.Slice(0, written));
    }

    private static void AppendDuration(StringBuilder output, long ms)
    {
        if (ms < 0)
        {
            output.Append("until cancelled");
            return;
        }
        double seconds = ms / 1000.0;
        if (seconds < 60)
        {
            AppendNumber(output, seconds, null, false);
            output.Append(" sec");
        }
        else if (seconds < 3600)
        {
            AppendNumber(output, seconds / 60, null, false);
            output.Append(" min");
        }
        else if (seconds < 86400)
        {
            AppendNumber(output, seconds / 3600, null, false);
            output.Append(" hrs");
        }
        else
        {
            AppendNumber(output, seconds / 86400, null, false);
            output.Append(" days");
        }
    }

    private void Emit(Value value, StringBuilder output, int? decimals = null, bool fullPrecision = false)
    {
        if (value.IsNumber)
            lastNumber = value.Max;
        value.Write(output, decimals, fullPrecision);
    }

    // ---- spell values ------------------------------------------------------------------------------------------

    private bool TryEffect(int spellId, int index, out SpellSchema.SpellEffect effect)
    {
        foreach (var e in schema.Effects(spellId))
        {
            if (e.Index == index)
            {
                effect = e;
                return true;
            }
        }
        effect = default;
        return false;
    }

    /// <summary>Cata / MoP SpellScaling.Coefficient of the effect (0 elsewhere).</summary>
    private double ScalingCoefficient(int spellId, int index)
    {
        if (!schema.TryGetRow("SpellScaling", spellId, out var row) || !row.Table.TryGetColumn("Coefficient", out var column) ||
            (uint)index >= (uint)column.ArrayLength)
            return 0;
        return row.GetFloat(column, index);
    }

    /// <summary>The effect's points as the client shows them: base points + 1..die sides (pre-Legion), absolute.</summary>
    private Value Points(int spellId, int index, char kind)
    {
        if (!TryEffect(spellId, index, out var effect))
            return Value.Of(0);
        var basePoints = effect.GetDouble(SpellFields.EffectBasePoints);
        var dieSides = effect.GetLong(SpellFields.EffectDieSides);
        // Cata / MoP: values of SpellScaling spells come from the level scaling tables
        if (ScalingCoefficient(spellId, index) is var scaling and not 0)
            return Value.OfStat(scaling, LevelScaling);
        if (basePoints == 0 && dieSides == 0)
        {
            // computed by the client from spell / attack power or the scaling tables
            var spellPower = effect.GetDouble(SpellFields.EffectBonusCoefficient);
            var attackPower = effect.GetDouble(SpellFields.BonusCoefficientFromAP);
            if (spellPower > 0 && attackPower > 0)
                return Value.Op(Value.OfStat(spellPower, SpellPower), Value.OfStat(attackPower, AttackPower), '+');
            if (spellPower > 0)
                return Value.OfStat(spellPower, SpellPower);
            if (attackPower > 0)
                return Value.OfStat(attackPower, AttackPower);
            if (Math.Abs(effect.GetDouble(SpellFields.Coefficient)) > 1.0E-5)
                return Value.OfStat(effect.GetDouble(SpellFields.Coefficient), LevelScaling);
        }
        double min = Math.Abs(basePoints + (dieSides > 0 ? 1 : 0));
        double max = dieSides <= 1 ? min : Math.Abs(basePoints + dieSides);
        if (min > max)
            (min, max) = (max, min);
        return kind switch
        {
            'm' => Value.Of(min),
            'M' => Value.Of(max),
            _ => Value.Range(min, max)
        };
    }

    private long DurationMs(int spellId)
    {
        var index = schema.GetLong(spellId, SpellFields.DurationIndex);
        if (index == 0 || schema.Database["SpellDuration"] is not { } table || !table.TryGetRow((int)index, out var row))
            return 0;
        return table.TryGetColumn("Duration", out var column) ? row.GetLong(column) : 0;
    }

    private double Period(int spellId, int index)
    {
        if (!TryEffect(spellId, index, out var effect))
            return 0;
        var period = effect.GetLong(SpellFields.EffectAuraPeriod);
        if (period == 0 && !effect.Has(SpellFields.EffectAuraPeriod))
            period = effect.GetLong(SpellFields.EffectAmplitude);
        return period;
    }

    private double Radius(int spellId, int index, int element)
    {
        if (!TryEffect(spellId, index, out var effect))
            return 0;
        var radiusIndex = effect.GetLong(SpellFields.EffectRadiusIndex, element);
        if (radiusIndex == 0 && element == 1)
            radiusIndex = effect.GetLong(SpellFields.EffectRadiusIndex, 0);
        if (radiusIndex == 0 || schema.Database["SpellRadius"] is not { } table || !table.TryGetRow((int)radiusIndex, out var row) ||
            !table.TryGetColumn("Radius", out var radius))
            return 0;
        if (element == 1 && table.TryGetColumn("RadiusMax", out var max) && row.GetFloat(max) != 0)
            return row.GetFloat(max);
        return row.GetFloat(radius);
    }

    private double Range(int spellId, int element)
    {
        var index = schema.GetLong(spellId, SpellFields.RangeIndex);
        if (schema.Database["SpellRange"] is not { } table || !table.TryGetRow((int)index, out var row) || !table.TryGetColumn("RangeMax", out var max))
            return 0;
        return row.GetFloat(max, Math.Min(element, max.ArrayLength - 1));
    }

    /// <summary>The value of a token letter (s, o, d...) of a spell; null for an unknown letter.</summary>
    private Value? TokenValue(int spellId, char letter, int effect)
    {
        int index = Math.Max(effect, 1) - 1;
        switch (letter)
        {
            case 's' or 'S' or 'w' or 'W': return Points(spellId, index, 's');
            case 'm': return Points(spellId, index, 'm');
            case 'M': return Points(spellId, index, 'M');
            case 'o' or 'O':
            {
                var points = Points(spellId, index, 's');
                var period = Period(spellId, index);
                var duration = DurationMs(spellId);
                if (period <= 0 || duration <= 0)
                    return points;
                return Value.Op(points, Value.Of(Math.Floor(duration / period)), '*');
            }
            case 't' or 'T': return Value.Of(Period(spellId, index) / 1000.0);
            case 'a': return Value.Of(Radius(spellId, index, 0));
            case 'A': return Value.Of(Radius(spellId, index, 1));
            case 'r': return Value.Of(Range(spellId, 0));
            case 'R': return Value.Of(Range(spellId, 1));
            case 'b' or 'B':
                return TryEffect(spellId, index, out var e1) ? Value.Of(Math.Abs(e1.GetDouble(SpellFields.EffectPointsPerResource))) : Value.Of(0);
            case 'e' or 'E':
                return TryEffect(spellId, index, out var e2) ? Value.Of(e2.GetDouble(SpellFields.EffectAmplitude)) : Value.Of(0);
            case 'q' or 'Q':
                return TryEffect(spellId, index, out var e3) ? Value.Of(e3.GetLong(SpellFields.EffectMiscValue, 0)) : Value.Of(0);
            case 'x' or 'X':
                return TryEffect(spellId, index, out var e4) ? Value.Of(e4.GetLong(SpellFields.EffectChainTargets)) : Value.Of(0);
            case 'n' or 'N': return Value.Of(schema.GetLong(spellId, SpellFields.ProcCharges));
            case 'u' or 'U': return Value.Of(schema.GetLong(spellId, SpellFields.CumulativeAura));
            case 'h' or 'H': return Value.Of(schema.GetLong(spellId, SpellFields.ProcChance));
            case 'i' or 'I': return Value.Of(schema.GetLong(spellId, SpellFields.MaxTargets));
            case 'v' or 'V': return Value.Of(schema.GetLong(spellId, SpellFields.MaxTargetLevel));
        }
        return null;
    }

    // ---- description variables ---------------------------------------------------------------------------------

    /// <summary>The spell's description variables text ("$name=expression" lines), decoded once per Render call.</summary>
    private ReadOnlySpan<char> VariablesText(int spellId)
    {
        if (variablesSpell != spellId)
        {
            variablesSpell = spellId;
            variablesText = ReadOnlyMemory<char>.Empty;
            var id = schema.GetLong(spellId, SpellFields.DescriptionVariablesID);
            if (id != 0 && schema.Database["SpellDescriptionVariables"] is { } table && table.TryGetRow((int)id, out var row) &&
                table.TryGetColumn("Variables", out var column))
                variablesText = Decode(row.GetUtf8(column));
        }
        return variablesText.Span;
    }

    /// <summary>The expression of the variable, empty when the spell doesn't define it.</summary>
    private ReadOnlySpan<char> FindVariable(int spellId, ReadOnlySpan<char> name)
    {
        var text = VariablesText(spellId);
        while (!text.IsEmpty)
        {
            int end = text.IndexOf('\n');
            var line = (end < 0 ? text : text.Slice(0, end)).Trim();
            text = end < 0 ? ReadOnlySpan<char>.Empty : text.Slice(end + 1);
            int equals = line.IndexOf('=');
            if (line.Length > 2 && line[0] == '$' && equals > 1 && line.Slice(1, equals - 1).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line.Slice(equals + 1).Trim();
        }
        return ReadOnlySpan<char>.Empty;
    }

    private Value Variable(int spellId, ReadOnlySpan<char> name, int depth)
    {
        var expression = depth < MaxDepth ? FindVariable(spellId, name) : ReadOnlySpan<char>.Empty;
        if (expression.IsEmpty)
            return Value.Symbolic($"<{name}>");

        // a single ${...} / token: its value as it is (keeps "% of Spell Power")
        if (expression.StartsWith("${") && Matching(expression, 1, '{', '}') == expression.Length - 1)
            return new ExpressionParser(this, spellId, expression.Slice(2, expression.Length - 3), depth + 1).Parse();
        if (expression.Length > 1 && expression[0] == '$' && expression[1] != '?')
        {
            int next = ParseSimple(spellId, expression, 1, out var simple);
            if (simple is { } v && next == expression.Length)
                return v;
        }
        // anything else (conditions...): rendered as a value, then read back
        var scratch = Rent();
        RenderInto(spellId, expression, depth + 1, true, scratch);
        Value result;
        Span<char> chars = stackalloc char[64];
        if (scratch.Length <= chars.Length)
        {
            scratch.CopyTo(0, chars, scratch.Length);
            result = double.TryParse(chars.Slice(0, scratch.Length).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? Value.Of(number) : Value.Symbolic(scratch.ToString().Trim());
        }
        else
            result = Value.Symbolic(scratch.ToString().Trim());
        Return(scratch);
        return result;
    }

    // ---- tokens ------------------------------------------------------------------------------------------------

    /// <summary>Renders the token starting at text[start] == '$', returns the index after it.</summary>
    private int Token(int spellId, ReadOnlySpan<char> text, int start, int depth, bool numeric, StringBuilder output)
    {
        int i = start + 1;
        char c = text[i];
        switch (c)
        {
            case '$':
                output.Append('$');
                return i + 1;
            case '{':
                return Expression(spellId, text, start, depth, numeric, output);
            case '<':
            {
                int end = text.Slice(i).IndexOf('>');
                if (end < 0)
                    break;
                Emit(Variable(spellId, text.Slice(i + 1, end - 1), depth), output, fullPrecision: numeric);
                return i + end + 1;
            }
            case '?':
                return Condition(spellId, text, start, depth, numeric, output);
            case '@':
                return Reference(text, start, depth, output);
            case '/' or '*':
            {
                // $/1000;s1, $*2;12345s1
                int semicolon = text.Slice(i).IndexOf(';');
                if (semicolon < 0 || !double.TryParse(text.Slice(i + 1, semicolon - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var factor))
                    break;
                int next = ParseSimple(spellId, text, i + semicolon + 1, out var value);
                if (value is not { } v)
                    break;
                Emit(Value.Op(v, Value.Of(factor), c), output, fullPrecision: numeric);
                return next;
            }
            case 'l' or 'L' or 'g' or 'G':
            {
                // $lsingular:plural; / $gmale:female;
                var rest = text.Slice(i + 1);
                int semicolon = rest.IndexOf(';');
                int colon = rest.IndexOf(':');
                if (semicolon < 0 || colon < 0 || colon > semicolon)
                    break;
                var first = rest.Slice(0, colon);
                var second = rest.Slice(colon + 1, semicolon - colon - 1);
                if (c is 'g' or 'G')
                    output.Append(first).Append('/').Append(second);
                else
                    output.Append(lastNumber == 1 ? first : second);
                return i + 1 + semicolon + 1;
            }
        }

        if (char.IsDigit(c) || char.IsLetter(c))
        {
            int next = ParseSimple(spellId, text, i, out var value);
            if (value is { } v)
            {
                Emit(v, output, fullPrecision: numeric);
                return next;
            }
        }
        output.Append('$');
        return start + 1;
    }

    /// <summary>[spell id] letter [effect index] - e.g. s1, 12345s1, d, 12345d.</summary>
    private int ParseSimple(int spellId, ReadOnlySpan<char> text, int i, out Value? value)
    {
        value = null;
        int spell = spellId;
        int digitsStart = i;
        while (i < text.Length && char.IsDigit(text[i]))
            ++i;
        if (i > digitsStart && !int.TryParse(text.Slice(digitsStart, i - digitsStart), NumberStyles.None, CultureInfo.InvariantCulture, out spell))
            return digitsStart;
        if (i >= text.Length || !char.IsLetter(text[i]))
            return digitsStart;
        char letter = text[i++];
        if (letter is 'd' or 'D')
        {
            value = Value.Duration(DurationMs(spell));
            // $d1 is the same as $d
            if (i < text.Length && char.IsDigit(text[i]))
                ++i;
            return i;
        }
        if (letter is 'z' or 'Z')
        {
            value = Value.Symbolic("<Home>");
            return i;
        }
        int effect = 0;
        if (i < text.Length && char.IsDigit(text[i]))
        {
            // effect indexes are 1..9 in practice; a second digit belongs to the text unless the spell has that effect
            effect = text[i] - '0';
            ++i;
            if (i < text.Length && char.IsDigit(text[i]))
            {
                int two = effect * 10 + (text[i] - '0');
                if (TryEffect(spell, two - 1, out _))
                {
                    effect = two;
                    ++i;
                }
            }
        }
        value = TokenValue(spell, letter, effect);
        return value == null ? digitsStart : i;
    }

    // ${expression}.decimals
    private int Expression(int spellId, ReadOnlySpan<char> text, int start, int depth, bool numeric, StringBuilder output)
    {
        int open = start + 1;
        int close = Matching(text, open, '{', '}');
        if (close < 0)
        {
            output.Append('$');
            return start + 1;
        }
        int next = close + 1;
        int? decimals = null;
        if (next + 1 < text.Length && text[next] == '.' && char.IsDigit(text[next + 1]))
        {
            decimals = text[next + 1] - '0';
            next += 2;
        }
        var value = new ExpressionParser(this, spellId, text.Slice(open + 1, close - open - 1), depth).Parse();
        if (value.IsNumber)
            Emit(value, output, decimals ?? (numeric ? null : 0), fullPrecision: numeric && decimals == null);
        else
            Emit(value, output);
        return next;
    }

    // $?s123[a]?a456[b][c]
    private int Condition(int spellId, ReadOnlySpan<char> text, int start, int depth, bool numeric, StringBuilder output)
    {
        int i = start + 2;
        int branches = 0;
        int elseStart = -1, elseLength = 0;
        while (i < text.Length)
        {
            int bracket = text.Slice(i).IndexOf('[');
            if (bracket < 0)
                break;
            bracket += i;
            int close = Matching(text, bracket, '[', ']');
            if (close < 0)
                break;
            if (!numeric)
            {
                output.Append(branches == 0 ? "‹if " : " ‹else if ");
                DescribeCondition(text.Slice(i, bracket - i), output);
                output.Append("› ");
                RenderInto(spellId, text.Slice(bracket + 1, close - bracket - 1), depth + 1, false, output);
            }
            branches++;
            i = close + 1;
            if (i < text.Length && text[i] == '?')
            {
                ++i;
                continue;
            }
            if (i < text.Length && text[i] == '[')
            {
                int end = Matching(text, i, '[', ']');
                if (end >= 0)
                {
                    elseStart = i + 1;
                    elseLength = end - i - 1;
                    i = end + 1;
                }
            }
            break;
        }
        if (branches == 0)
        {
            output.Append("$?");
            return start + 2;
        }
        if (numeric)
        {
            // a value: the spell without talents / auras
            if (elseStart >= 0)
                RenderInto(spellId, text.Slice(elseStart, elseLength), depth + 1, true, output);
            return i;
        }
        if (elseLength > 0)
        {
            output.Append(" ‹else› ");
            RenderInto(spellId, text.Slice(elseStart, elseLength), depth + 1, false, output);
        }
        output.Append(" ‹end›");
        return i;
    }

    private void DescribeCondition(ReadOnlySpan<char> condition, StringBuilder output)
    {
        for (int i = 0; i < condition.Length; ++i)
        {
            char c = condition[i];
            if (c is 's' or 'a' or 'c' or 'r' or 'j' or 'p' or 'q' && i + 1 < condition.Length && char.IsDigit(condition[i + 1]))
            {
                int end = i + 1;
                while (end < condition.Length && char.IsDigit(condition[end]))
                    ++end;
                var number = condition.Slice(i + 1, end - i - 1);
                output.Append(c switch { 's' => "knows spell", 'a' => "has aura", 'c' => "class", 'r' => "race", 'q' => "quest", _ => "" });
                if (c is 'j' or 'p')
                    output.Append(c);
                output.Append(' ').Append(number);
                if (c is 's' or 'a' && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    var name = schema.GetNameUtf8(id);
                    if (!name.IsEmpty)
                    {
                        output.Append(" (");
                        AppendUtf8(output, name);
                        output.Append(')');
                    }
                }
                i = end - 1;
            }
            else if (c == '!')
                output.Append("not ");
            else if (c == '|')
                output.Append(" or ");
            else if (c == '&')
                output.Append(" and ");
            else
                output.Append(c);
        }
    }

    private enum ReferenceKind : byte { Unknown, SpellDescription, SpellTooltip, SpellName, SpellIcon }

    private static ReferenceKind ReferenceOf(ReadOnlySpan<char> name)
    {
        if (name.Equals("spelldesc", StringComparison.OrdinalIgnoreCase))
            return ReferenceKind.SpellDescription;
        if (name.Equals("spelltooltip", StringComparison.OrdinalIgnoreCase) || name.Equals("auradesc", StringComparison.OrdinalIgnoreCase))
            return ReferenceKind.SpellTooltip;
        if (name.Equals("spellname", StringComparison.OrdinalIgnoreCase))
            return ReferenceKind.SpellName;
        if (name.Equals("spellicon", StringComparison.OrdinalIgnoreCase))
            return ReferenceKind.SpellIcon;
        return ReferenceKind.Unknown;
    }

    // $@spelldesc12345, $@spellname12345, $@spelltooltip12345, $@auradesc12345, $@spellicon12345
    private int Reference(ReadOnlySpan<char> text, int start, int depth, StringBuilder output)
    {
        int i = start + 2;
        int nameEnd = i;
        while (nameEnd < text.Length && char.IsLetter(text[nameEnd]))
            ++nameEnd;
        int idEnd = nameEnd;
        while (idEnd < text.Length && char.IsDigit(text[idEnd]))
            ++idEnd;
        if (idEnd == nameEnd || !int.TryParse(text.Slice(nameEnd, idEnd - nameEnd), NumberStyles.None, CultureInfo.InvariantCulture, out var other))
        {
            output.Append("$@");
            return start + 2;
        }
        switch (ReferenceOf(text.Slice(i, nameEnd - i)))
        {
            case ReferenceKind.SpellDescription when depth < MaxDepth:
                RenderInto(other, Decode(schema.GetUtf8(other, SpellFields.Description)).Span, depth + 1, false, output);
                break;
            case ReferenceKind.SpellTooltip when depth < MaxDepth:
                RenderInto(other, Decode(schema.GetUtf8(other, SpellFields.AuraDescription)).Span, depth + 1, false, output);
                break;
            case ReferenceKind.SpellName:
                AppendUtf8(output, schema.GetNameUtf8(other));
                break;
            case ReferenceKind.SpellIcon:
                break;
            default:
                output.Append(text.Slice(start, idEnd - start));
                break;
        }
        return idEnd;
    }

    private static int Matching(ReadOnlySpan<char> text, int open, char openChar, char closeChar)
    {
        int level = 0;
        for (int i = open; i < text.Length; ++i)
        {
            if (text[i] == openChar)
                level++;
            else if (text[i] == closeChar && --level == 0)
                return i;
        }
        return -1;
    }

    // ---- expressions -------------------------------------------------------------------------------------------

    private enum Function : byte { Unknown, Max, Min, Floor, Ceil, Abs, Round, Gt, Gte, Lt, Lte, Eq, Cond }

    private static Function FunctionOf(ReadOnlySpan<char> name)
    {
        Span<char> lower = stackalloc char[8];
        if (name.Length > lower.Length)
            return Function.Unknown;
        name.ToLowerInvariant(lower);
        return lower.Slice(0, name.Length) switch
        {
            "max" => Function.Max,
            "min" => Function.Min,
            "floor" => Function.Floor,
            "ceil" => Function.Ceil,
            "abs" => Function.Abs,
            "round" => Function.Round,
            "gt" => Function.Gt,
            "gte" => Function.Gte,
            "lt" => Function.Lt,
            "lte" => Function.Lte,
            "eq" => Function.Eq,
            "cond" => Function.Cond,
            _ => Function.Unknown
        };
    }

    /// <summary>+ - * / ( ) numbers, tokens, $max/$min/$floor/$ceil/$abs/$round/$cond/$gt/$gte/$lt/$lte/$eq;
    /// SP / AP become "% of Spell / Attack Power", other run time names (PL, MWB...) stay symbolic.</summary>
    private ref struct ExpressionParser
    {
        private readonly SpellDescriptionRenderer renderer;
        private readonly int spellId;
        private readonly int depth;
        private readonly ReadOnlySpan<char> text;
        private int position;

        public ExpressionParser(SpellDescriptionRenderer renderer, int spellId, ReadOnlySpan<char> text, int depth)
        {
            this.renderer = renderer;
            this.spellId = spellId;
            this.text = text;
            this.depth = depth;
            position = 0;
        }

        public Value Parse()
        {
            var value = Sum();
            Skip();
            return position < text.Length ? Value.Symbolic($"{{{text}}}") : value;
        }

        private void Skip()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                ++position;
        }

        private Value Sum()
        {
            var value = Product();
            while (true)
            {
                Skip();
                if (position >= text.Length || (text[position] != '+' && text[position] != '-'))
                    return value;
                char op = text[position++];
                value = Value.Op(value, Product(), op);
            }
        }

        private Value Product()
        {
            var value = Unary();
            while (true)
            {
                Skip();
                if (position >= text.Length || (text[position] != '*' && text[position] != '/'))
                    return value;
                char op = text[position++];
                value = Value.Op(value, Unary(), op);
            }
        }

        private Value Unary()
        {
            Skip();
            if (position < text.Length && text[position] == '-')
            {
                ++position;
                return Value.Op(Value.Of(0), Unary(), '-');
            }
            return Primary();
        }

        private Value Primary()
        {
            Skip();
            if (position >= text.Length)
                return Value.Symbolic("?");
            char c = text[position];
            if (c == '(')
            {
                ++position;
                var inner = Sum();
                Skip();
                if (position < text.Length && text[position] == ')')
                    ++position;
                return inner;
            }
            if (char.IsDigit(c) || c == '.')
            {
                int start = position;
                while (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.'))
                    ++position;
                return double.TryParse(text.Slice(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? Value.Of(number) : Value.Symbolic("?");
            }
            if (c == '$')
            {
                ++position;
                if (position < text.Length && text[position] == '<')
                {
                    int end = text.Slice(position).IndexOf('>');
                    if (end > 0)
                    {
                        var name = text.Slice(position + 1, end - 1);
                        position += end + 1;
                        return renderer.Variable(spellId, name, depth + 1);
                    }
                }
                if (position < text.Length && text[position] == '?')
                {
                    // a condition inside an expression: its base branch, as a value
                    var scratch = renderer.Rent();
                    int next = renderer.Condition(spellId, text, position - 1, depth + 1, true, scratch);
                    position = next;
                    Span<char> chars = stackalloc char[64];
                    Value result;
                    if (scratch.Length <= chars.Length)
                    {
                        scratch.CopyTo(0, chars, scratch.Length);
                        result = double.TryParse(chars.Slice(0, scratch.Length).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                            ? Value.Of(number) : Value.Symbolic(scratch.ToString());
                    }
                    else
                        result = Value.Symbolic(scratch.ToString());
                    renderer.Return(scratch);
                    return result;
                }
                int nameStart = position;
                while (position < text.Length && char.IsLetter(text[position]))
                    ++position;
                var word = text.Slice(nameStart, position - nameStart);
                int afterWord = position;
                Skip();
                if (word.Length > 1 && position < text.Length && text[position] == '(')
                    return Call(word);
                position = afterWord;
                // tokens are [spell id] one letter [effect]: s1, 12345o2, d; longer names are stats (SP, AP, PL, MWB...)
                if (word.Length <= 1)
                {
                    int next = renderer.ParseSimple(spellId, text, nameStart, out var value);
                    if (value is { } v && next > nameStart)
                    {
                        position = next;
                        return v;
                    }
                }
                while (position < text.Length && char.IsLetterOrDigit(text[position]))
                    ++position;
                return Stat(text.Slice(nameStart, position - nameStart));
            }
            if (char.IsLetter(c))
            {
                int start = position;
                while (position < text.Length && char.IsLetterOrDigit(text[position]))
                    ++position;
                return Stat(text.Slice(start, position - start));
            }
            ++position;
            return Value.Symbolic("?");
        }

        private static Value Stat(ReadOnlySpan<char> name)
        {
            if (name.Equals("SP", StringComparison.OrdinalIgnoreCase) || name.Equals("SPS", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SPH", StringComparison.OrdinalIgnoreCase) || name.Equals("SPFI", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("SPFR", StringComparison.OrdinalIgnoreCase) || name.Equals("SPN", StringComparison.OrdinalIgnoreCase))
                return Value.OfStat(1, SpellPower);
            if (name.Equals("AP", StringComparison.OrdinalIgnoreCase))
                return Value.OfStat(1, AttackPower);
            if (name.Equals("RAP", StringComparison.OrdinalIgnoreCase))
                return Value.OfStat(1, RangedAttackPower);
            return Value.Symbolic(name.ToString());
        }

        private Value Call(ReadOnlySpan<char> name)
        {
            ++position; // (
            Value a0 = default, a1 = default, a2 = default;
            int count = 0;
            while (true)
            {
                Skip();
                if (position >= text.Length)
                    break;
                if (text[position] == ')')
                {
                    ++position;
                    break;
                }
                var argument = Sum();
                if (count == 0) a0 = argument;
                else if (count == 1) a1 = argument;
                else if (count == 2) a2 = argument;
                count++;
                Skip();
                if (position < text.Length && text[position] == ',')
                    ++position;
            }
            var function = FunctionOf(name);
            bool numbers = count > 0 && a0.IsNumber && (count < 2 || a1.IsNumber) && (count < 3 || a2.IsNumber || function == Function.Cond);
            if (numbers)
            {
                double x = a0.Max, y = count > 1 ? a1.Max : 0;
                switch (function)
                {
                    case Function.Max: return Value.Of(Math.Max(x, y));
                    case Function.Min: return Value.Of(Math.Min(x, y));
                    case Function.Floor: return Value.Of(Math.Floor(x));
                    case Function.Ceil: return Value.Of(Math.Ceiling(x));
                    case Function.Abs: return Value.Of(Math.Abs(x));
                    case Function.Round: return Value.Of(Math.Round(x));
                    case Function.Gt: return Value.Of(x > y ? 1 : 0);
                    case Function.Gte: return Value.Of(x >= y ? 1 : 0);
                    case Function.Lt: return Value.Of(x < y ? 1 : 0);
                    case Function.Lte: return Value.Of(x <= y ? 1 : 0);
                    case Function.Eq: return Value.Of(x == y ? 1 : 0);
                    case Function.Cond when count == 3: return x != 0 ? a1 : a2;
                }
            }
            if (function == Function.Max && count == 2 && (a0.Kind == ValueKind.Stat || a1.Kind == ValueKind.Stat))
                return a0.Kind == ValueKind.Stat ? a0 : a1;
            // not computable here: kept as written
            return Value.Symbolic(count switch
            {
                0 => $"{name}()",
                1 => $"{name}({a0})",
                2 => $"{name}({a0}, {a1})",
                _ => $"{name}({a0}, {a1}, {a2})"
            });
        }
    }
}
