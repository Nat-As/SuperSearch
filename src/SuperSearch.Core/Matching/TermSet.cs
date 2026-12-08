using System.Text;
using System.Text.RegularExpressions;

namespace SuperSearch.Core.Matching;

/// <summary>A search term. Whole-word, case-insensitive by default.</summary>
public sealed record SearchTerm(string Text, bool CaseSensitive = false, bool WholeWord = true)
{
    public override string ToString() => Text;
}

public readonly record struct TermMatch(SearchTerm Term, int Index, int Length);

/// <summary>
/// All terms compiled into one regular expression so each piece of text is scanned once.
/// Words inside a multi-word term may be separated by any run of whitespace or punctuation,
/// so "Lorem Ipsum" also matches "Lorem\r\nIpsum" and "Lorem - Ipsum" (text pulled from
/// documents and, later, OCR is full of line breaks and stray punctuation).
/// </summary>
public sealed class TermSet
{
    private readonly Regex _regex;
    private readonly SearchTerm[] _terms;
    private readonly int[] _groupNumbers;

    public TermSet(IEnumerable<SearchTerm> terms)
    {
        _terms = terms
            .Select(t => t with { Text = t.Text.Trim() })
            .Where(t => t.Text.Length > 0)
            .DistinctBy(t => (t.Text, t.CaseSensitive, t.WholeWord))
            .ToArray();
        if (_terms.Length == 0)
        {
            throw new ArgumentException("Enter at least one search term.", nameof(terms));
        }

        var sb = new StringBuilder();
        for (var i = 0; i < _terms.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('|');
            }

            sb.Append("(?<t").Append(i).Append('>').Append(BuildPattern(_terms[i])).Append(')');
        }

        _regex = new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.ExplicitCapture);
        _groupNumbers = Enumerable.Range(0, _terms.Length).Select(i => _regex.GroupNumberFromName("t" + i)).ToArray();

        // Text is searched in blocks; blocks overlap by this many characters so a match that
        // straddles a block boundary is still found.
        Overlap = Math.Max(256, _terms.Max(t => t.Text.Length) * 8);
    }

    public IReadOnlyList<SearchTerm> Terms => _terms;

    public int Overlap { get; }

    public TermMatch? FindFirst(string text, int startAt = 0)
    {
        if (string.IsNullOrEmpty(text) || startAt >= text.Length)
        {
            return null;
        }

        var m = _regex.Match(text, startAt);
        return m.Success ? ToMatch(m) : null;
    }

    public IEnumerable<TermMatch> FindAll(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        for (var m = _regex.Match(text); m.Success; m = m.NextMatch())
        {
            yield return ToMatch(m);
        }
    }

    private TermMatch ToMatch(Match m)
    {
        for (var i = 0; i < _groupNumbers.Length; i++)
        {
            if (m.Groups[_groupNumbers[i]].Success)
            {
                return new TermMatch(_terms[i], m.Index, m.Length);
            }
        }

        throw new InvalidOperationException("Regex matched without a term group.");
    }

    internal static string BuildPattern(SearchTerm term)
    {
        var words = term.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var body = string.Join(@"[\W_]+", words.Select(Regex.Escape));
        var sb = new StringBuilder(term.CaseSensitive ? "(?-i:" : "(?i:");

        // Only demand a word boundary where the term itself starts/ends with a word character,
        // so terms such as "C++" or ".NET" still work in whole-word mode.
        if (term.WholeWord && IsWordChar(term.Text[0]))
        {
            sb.Append(@"(?<!\w)");
        }

        sb.Append(body);
        if (term.WholeWord && IsWordChar(term.Text[^1]))
        {
            sb.Append(@"(?!\w)");
        }

        return sb.Append(')').ToString();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
