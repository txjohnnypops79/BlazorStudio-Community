// Used for trusted IDE preview CSS only. Embedded definitions do not accept arbitrary stylesheets.
using System.Text;

namespace BlazorStudio.Core.Services;

/// <summary>
/// Contains the page's preview styles without changing saved/exported CSS.
/// Global at-rules and CSS nesting are deliberately left out of this small preview subset.
/// </summary>
public static class DesignerCssScope
{
    public static string Create(string css, string instanceId, out IReadOnlyList<string> warnings)
    {
        if (instanceId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid designer instance ID.", nameof(instanceId));
        var messages = new List<string>();
        var prefix = $"[data-designer-scope=\"{instanceId}\"] [data-designer-preview]";
        string Rules(string text)
        {
            var result = new StringBuilder();
            var position = 0;
            while (position < text.Length)
            {
                SkipTrivia(text, ref position);
                if (position >= text.Length) break;
                var start = position;
                var delimiter = Scan(text, ref position, stopAtSemicolon: true);
                if (delimiter != '{')
                {
                    messages.Add("A global or incomplete CSS rule was omitted from designer preview.");
                    if (delimiter == ';') { position++; continue; }
                    break;
                }
                var selector = text[start..position].Trim();
                var bodyStart = ++position;
                var depth = 1;
                while (position < text.Length && depth > 0)
                {
                    var token = Scan(text, ref position, stopAtSemicolon: false);
                    if (token == '{') depth++;
                    if (token == '}') depth--;
                    if (position < text.Length) position++;
                }
                if (depth != 0) { messages.Add("Incomplete CSS was omitted from designer preview."); break; }
                var body = text[bodyStart..(position - 1)];
                if (selector.StartsWith('@'))
                {
                    var atName = new string(selector.Skip(1).TakeWhile(c => char.IsAsciiLetter(c) || c == '-').ToArray());
                    if (atName is "media" or "supports" or "container")
                        result.Append(selector).Append('{').Append(Rules(body)).Append('}');
                    else messages.Add($"@{atName} is kept in your CSS but omitted from designer preview.");
                    continue;
                }
                var bodyPosition = 0;
                if (Scan(body, ref bodyPosition, stopAtSemicolon: false) is '{' or '}')
                { messages.Add("Nested CSS is kept in your CSS but omitted from designer preview."); continue; }
                var selectors = SplitSelectors(selector);
                if (selectors.Count == 0) continue;
                result.AppendJoin(",", selectors.Select(s => prefix + " " + s)).Append('{').Append(body).Append('}');
            }
            return result.ToString();
        }
        var scoped = Rules(css ?? "");
        warnings = messages.Distinct().ToArray();
        return scoped;
    }

    private static void SkipTrivia(string text, ref int position)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position])) { position++; continue; }
            if (position + 1 < text.Length && text[position..(position + 2)] == "/*")
            {
                var end = text.IndexOf("*/", position + 2, StringComparison.Ordinal);
                position = end < 0 ? text.Length : end + 2;
                continue;
            }
            break;
        }
    }

    // Strings, escapes and comments may themselves contain braces or commas.
    private static char Scan(string text, ref int position, bool stopAtSemicolon)
    {
        char quote = '\0';
        while (position < text.Length)
        {
            var c = text[position];
            if (c == '\\') { position = Math.Min(position + 2, text.Length); continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; position++; continue; }
            if (c is '\'' or '"') { quote = c; position++; continue; }
            if (c == '/' && position + 1 < text.Length && text[position + 1] == '*') { SkipTrivia(text, ref position); continue; }
            if (c is '{' or '}' || stopAtSemicolon && c == ';') return c;
            position++;
        }
        return '\0';
    }

    private static List<string> SplitSelectors(string selector)
    {
        var result = new List<string>();
        var start = 0; var depth = 0; char quote = '\0';
        for (var i = 0; i < selector.Length; i++)
        {
            var c = selector[i];
            if (c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (c is '(' or '[') depth++;
            if (c is ')' or ']') depth--;
            if (c == ',' && depth == 0) { result.Add(selector[start..i].Trim()); start = i + 1; }
        }
        result.Add(selector[start..].Trim());
        return result.Where(s => s.Length > 0).ToList();
    }
}
