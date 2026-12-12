using System.Text;

namespace Reloaded.Linux.Core.Steam;

/// <summary>
/// Steam's text KeyValues format, as used by <c>config/config.vdf</c>, <c>config/loginusers.vdf</c>,
/// <c>libraryfolders.vdf</c> and <c>compatibilitytool.vdf</c>.
/// </summary>
/// <remarks>
/// Strings may contain <c>\\</c>, <c>\"</c>, <c>\n</c> and <c>\t</c> escapes. <c>//</c> comments and unquoted
/// tokens are accepted. Platform conditionals (<c>[$WIN32]</c>) are rejected so they are never silently
/// dropped. <see cref="Serialize"/> writes Steam's own layout (tabs, two tabs between key and value).
/// Same design as sh-pc-installer's <c>core/shdeck/src/vdf_text.rs</c>.
/// </remarks>
public static class VdfText
{
    private enum TokenKind { Str, Open, Close }

    private readonly record struct Token(TokenKind Kind, string Value, int Line);

    /// <summary>Parses a whole file.</summary>
    /// <exception cref="FormatException">The text is malformed.</exception>
    public static VdfTextMap Parse(string source)
    {
        var tokens = Tokenize(source);
        var pos = 0;
        return ParseMap(tokens, ref pos, top: true);
    }

    /// <summary>Serializes a whole file in Steam's layout.</summary>
    public static string Serialize(VdfTextMap map)
    {
        var builder = new StringBuilder();
        WriteMap(builder, map, 0);
        return builder.ToString();
    }

    private static List<Token> Tokenize(string src)
    {
        var tokens = new List<Token>();
        var line = 1;
        var i = 0;
        while (i < src.Length)
        {
            var c = src[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c) || c == '\uFEFF') { i++; continue; }
            if (c == '{') { tokens.Add(new(TokenKind.Open, "", line)); i++; continue; }
            if (c == '}') { tokens.Add(new(TokenKind.Close, "", line)); i++; continue; }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                continue;
            }
            if (c == '[')
                throw new FormatException($"line {line}: conditionals like [$WIN32] are not supported");

            var value = new StringBuilder();
            if (c == '"')
            {
                i++;
                while (true)
                {
                    if (i >= src.Length)
                        throw new FormatException($"line {line}: unterminated string");
                    var ch = src[i++];
                    if (ch == '"')
                        break;
                    if (ch == '\\')
                    {
                        if (i >= src.Length)
                            throw new FormatException($"line {line}: unterminated string");
                        var esc = src[i++];
                        switch (esc)
                        {
                            case 'n': value.Append('\n'); break;
                            case 't': value.Append('\t'); break;
                            case '\\': value.Append('\\'); break;
                            case '"': value.Append('"'); break;
                            default: value.Append('\\').Append(esc); break;
                        }
                        continue;
                    }
                    if (ch == '\n')
                        line++;
                    value.Append(ch);
                }
            }
            else
            {
                while (i < src.Length && !char.IsWhiteSpace(src[i]) && src[i] is not ('{' or '}' or '"'))
                    value.Append(src[i++]);
            }
            tokens.Add(new(TokenKind.Str, value.ToString(), line));
        }
        return tokens;
    }

    private static VdfTextMap ParseMap(List<Token> tokens, ref int pos, bool top)
    {
        var map = new VdfTextMap();
        while (true)
        {
            if (pos >= tokens.Count)
                return top ? map : throw new FormatException("unexpected end of file: a { has no }");

            var token = tokens[pos++];
            switch (token.Kind)
            {
                case TokenKind.Close when !top:
                    return map;
                case TokenKind.Close:
                    throw new FormatException($"line {token.Line}: unmatched }}");
                case TokenKind.Open:
                    throw new FormatException($"line {token.Line}: {{ without a key");
            }

            var key = token.Value;
            if (pos >= tokens.Count)
                throw new FormatException($"line {token.Line}: key \"{key}\" has no value");

            var next = tokens[pos++];
            VdfNode node = next.Kind switch
            {
                TokenKind.Str => new VdfNode.Str(next.Value),
                TokenKind.Open => new VdfNode.Map(ParseMap(tokens, ref pos, top: false)),
                _ => throw new FormatException($"line {token.Line}: key \"{key}\" has no value"),
            };
            map.Add((key, node));
        }
    }

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t");

    private static void WriteMap(StringBuilder output, VdfTextMap map, int depth)
    {
        var indent = new string('\t', depth);
        foreach (var (key, node) in map)
        {
            switch (node)
            {
                case VdfNode.Str s:
                    output.Append(indent).Append('"').Append(Escape(key)).Append("\"\t\t\"").Append(Escape(s.Value)).Append("\"\n");
                    break;
                case VdfNode.Map m:
                    output.Append(indent).Append('"').Append(Escape(key)).Append("\"\n").Append(indent).Append("{\n");
                    WriteMap(output, m.Value, depth + 1);
                    output.Append(indent).Append("}\n");
                    break;
            }
        }
    }
}

/// <summary>An ordered list of text VDF entries. Lookups are ASCII case-insensitive, as Steam matches keys.</summary>
public sealed class VdfTextMap : List<(string Key, VdfNode Node)>
{
    /// <summary>Adds a string entry.</summary>
    public void Add(string key, string value) => Add((key, new VdfNode.Str(value)));

    /// <summary>Adds a nested map.</summary>
    public void Add(string key, VdfTextMap value) => Add((key, new VdfNode.Map(value)));

    /// <summary>The node under <paramref name="key"/>.</summary>
    public VdfNode? Get(string key)
    {
        foreach (var (k, n) in this)
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return n;
        return null;
    }

    /// <summary>The string under <paramref name="key"/>, if it is one.</summary>
    public string? GetString(string key) => Get(key) is VdfNode.Str s ? s.Value : null;

    /// <summary>The map at <paramref name="path"/>, if every step is a map.</summary>
    public VdfTextMap? GetPath(params string[] path)
    {
        var current = this;
        foreach (var key in path)
        {
            if (current.Get(key) is not VdfNode.Map m)
                return null;
            current = m.Value;
        }
        return current;
    }

    /// <summary>The map at <paramref name="path"/>, creating missing maps on the way.</summary>
    /// <exception cref="FormatException">A step exists but is a string.</exception>
    public VdfTextMap EnsurePath(params string[] path)
    {
        var current = this;
        foreach (var key in path)
        {
            switch (current.Get(key))
            {
                case VdfNode.Map m:
                    current = m.Value;
                    break;
                case null:
                    var created = new VdfTextMap();
                    current.Add(key, created);
                    current = created;
                    break;
                default:
                    throw new FormatException($"\"{key}\" is a value, not a section");
            }
        }
        return current;
    }

    /// <summary>Sets <paramref name="key"/>, replacing an existing entry in place or appending.</summary>
    public void Set(string key, VdfNode node)
    {
        var index = FindIndex(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            this[index] = (this[index].Key, node);
        else
            Add((key, node));
    }

    /// <summary>Removes <paramref name="key"/>. Returns whether it was there.</summary>
    public bool Remove(string key) => RemoveAll(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) > 0;
}

/// <summary>A text VDF node.</summary>
public abstract record VdfNode
{
    /// <summary>A string value.</summary>
    public sealed record Str(string Value) : VdfNode;

    /// <summary>A nested section.</summary>
    public sealed record Map(VdfTextMap Value) : VdfNode;
}
