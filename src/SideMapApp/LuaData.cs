using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SideMapApp;

/// <summary>
/// A Lua table as OpenMap's data files write them: a list part (1, 2, 3 ...) and keyed entries. Values are double,
/// string, bool, or another LuaTable.
/// </summary>
public sealed class LuaTable
{
    public List<object?> List { get; } = new();
    public Dictionary<object, object?> Keys { get; } = new();

    /// <summary>The entry under a name or number key; a number key 1..n is the list's.</summary>
    public object? this[object key]
    {
        get
        {
            if (key is int i) key = (double)i;
            if (key is double d && d == Math.Floor(d) && d >= 1 && d <= List.Count) return List[(int)d - 1];
            return Keys.GetValueOrDefault(key);
        }
    }

    public double Num(object key) => this[key] is double d ? d : throw new InvalidDataException($"no number at {key}");
    public LuaTable Table(object key) => this[key] as LuaTable ?? throw new InvalidDataException($"no table at {key}");
    public double[] Nums() => List.Select(v => v is double d ? d : throw new InvalidDataException("not a number")).ToArray();
}

/// <summary>
/// Reads the tables in OpenMap's data files ("ns.MapChart = { ... }") and saved variables ("OpenMapDB = { ... }"):
/// table constructors of numbers, strings, booleans and tables, with Lua's comments, strings joined with "..", and the
/// file's own constants ("local INK = { 78, 44, 12 }") by name. Nothing is run: anything else is an error.
/// </summary>
public static class LuaData
{
    /// <summary>
    /// The table assigned to <paramref name="name"/> ("ns.MapChart"), or null when the file has none.
    /// <paramref name="known"/>: names the file takes from elsewhere ("ns.Media.tex"), with their values.
    /// </summary>
    public static LuaTable? Read(string lua, string name, IReadOnlyDictionary<string, object?>? known = null)
    {
        var locals = Locals(lua, known);
        int at = 0;
        string head = name;
        while ((at = lua.IndexOf(head, at, StringComparison.Ordinal)) >= 0)
        {
            int p = at + head.Length;
            at = p;
            if (p < lua.Length && (char.IsLetterOrDigit(lua[p]) || lua[p] == '_')) continue; // a longer name
            var reader = new Reader(lua, p, locals);
            reader.Skip();
            if (!reader.Take('=')) continue;
            return reader.Value() as LuaTable ?? throw new InvalidDataException($"{name} isn't a table");
        }
        return null;
    }

    // The file's constants: "local A, B = <data>, <data>" at a line's start (those that aren't data are left out)
    static Dictionary<string, object?> Locals(string lua, IReadOnlyDictionary<string, object?>? known)
    {
        var locals = new Dictionary<string, object?>(known ?? new Dictionary<string, object?>());
        foreach (Match m in Regex.Matches(lua, @"^[ \t]*local\s+([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s*=(?!=)", RegexOptions.Multiline))
        {
            var names = m.Groups[1].Value.Split(',').Select(n => n.Trim()).ToArray();
            var reader = new Reader(lua, m.Index + m.Length, locals);
            try
            {
                var values = new List<object?> { reader.Value() };
                while (values.Count < names.Length && reader.Take(',')) values.Add(reader.Value());
                for (int i = 0; i < values.Count; i++) locals[names[i]] = values[i];
            }
            catch (InvalidDataException) // not data ("local _, ns = ..."): left out
            {
            }
        }
        return locals;
    }

    sealed class Reader(string text, int at, Dictionary<string, object?> locals)
    {
        int at = at;

        public bool Take(char c)
        {
            Skip();
            if (at < text.Length && text[at] == c)
            {
                at++;
                return true;
            }
            return false;
        }

        // Past white space and comments: "-- to the line's end", "--[[ ... ]]" (any number of = between the brackets)
        public void Skip()
        {
            while (at < text.Length)
            {
                if (char.IsWhiteSpace(text[at])) at++;
                else if (text.AsSpan(at).StartsWith("--"))
                {
                    at += 2;
                    if (LongBracket() is { } close) at = Find(close);
                    else while (at < text.Length && text[at] != '\n') at++;
                }
                else break;
            }
        }

        // At "[[" or "[=[" ...: steps past it and gives the closing bracket
        string? LongBracket()
        {
            if (at >= text.Length || text[at] != '[') return null;
            int p = at + 1, level = 0;
            while (p < text.Length && text[p] == '=') { p++; level++; }
            if (p >= text.Length || text[p] != '[') return null;
            at = p + 1;
            return "]" + new string('=', level) + "]";
        }

        int Find(string close)
        {
            int end = text.IndexOf(close, at, StringComparison.Ordinal);
            if (end < 0) throw new InvalidDataException("unclosed long bracket");
            return end + close.Length;
        }

        // A value, or strings joined: "a" .. "b" (numbers joined as Lua writes them)
        public object? Value()
        {
            var value = One();
            Skip();
            if (!text.AsSpan(at).StartsWith("..")) return value;
            at += 2;
            return Text(value) + Text(Value());

            static string Text(object? v) => v switch
            {
                string s => s,
                double d => d.ToString(CultureInfo.InvariantCulture),
                _ => throw new InvalidDataException("joins something not a string"),
            };
        }

        object? One()
        {
            Skip();
            if (at >= text.Length) throw new InvalidDataException("data ends early");
            char c = text[at];
            if (c == '{') return Table();
            if (c == '"' || c == '\'') return Quoted();
            if (c == '[' && LongBracket() is { } close)
            {
                int start = at;
                at = Find(close);
                return text[start..(at - close.Length)];
            }
            if (c == '-' || c == '.' || char.IsDigit(c)) return Number();
            string word = Word();
            while (at + 1 < text.Length && text[at] == '.' && text[at + 1] != '.') // a name in a table: ns.Media.tex
            {
                at++;
                word += "." + Word();
            }
            return word switch
            {
                "true" => true,
                "false" => false,
                "nil" => null,
                _ when locals.TryGetValue(word, out var constant) => constant,
                _ => throw new InvalidDataException($"not a value: {word}"),
            };
        }

        LuaTable Table()
        {
            at++; // {
            var table = new LuaTable();
            while (true)
            {
                Skip();
                if (Take('}')) return table;
                object? key = null;
                if (text[at] == '[' && !(at + 1 < text.Length && text[at + 1] is '[' or '='))
                {
                    at++;
                    key = Value();
                    if (!Take(']') || !Take('=')) throw new InvalidDataException("bad [key] =");
                }
                else if (char.IsLetter(text[at]) || text[at] == '_')
                {
                    int save = at;
                    string word = Word();
                    if (Take('=')) key = word;
                    else at = save; // a value: true, false, nil
                }
                var value = Value();
                if (key == null) table.List.Add(value);
                else if (value != null) table.Keys[key] = value;
                if (!Take(',') && !Take(';'))
                {
                    if (Take('}')) return table;
                    throw new InvalidDataException("expected , or }");
                }
            }
        }

        string Word()
        {
            int start = at;
            while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_')) at++;
            if (at == start) throw new InvalidDataException($"unexpected '{text[at]}'");
            return text[start..at];
        }

        double Number()
        {
            int start = at;
            if (text[at] == '-') at++;
            if (text.AsSpan(at).StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                at += 2;
                int hexStart = at;
                while (at < text.Length && Uri.IsHexDigit(text[at])) at++;
                double hex = long.Parse(text[hexStart..at], NumberStyles.HexNumber);
                return text[start] == '-' ? -hex : hex;
            }
            while (at < text.Length && (char.IsDigit(text[at]) || text[at] is '.' or 'e' or 'E'
                   || (text[at] is '+' or '-' && text[at - 1] is 'e' or 'E')))
                at++;
            return double.TryParse(text[start..at], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                ? n : throw new InvalidDataException($"not a number: {text[start..at]}");
        }

        string Quoted()
        {
            char quote = text[at++];
            var sb = new StringBuilder();
            while (true)
            {
                if (at >= text.Length) throw new InvalidDataException("unclosed string");
                char c = text[at++];
                if (c == quote) return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                char e = text[at++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '\\': case '"': case '\'': sb.Append(e); break;
                    case '\n': sb.Append('\n'); break;
                    default:
                        if (!char.IsDigit(e)) throw new InvalidDataException($"unknown escape \\{e}");
                        int start = at - 1;
                        while (at < text.Length && at - start < 3 && char.IsDigit(text[at])) at++;
                        sb.Append((char)int.Parse(text[start..at]));
                        break;
                }
            }
        }
    }
}
