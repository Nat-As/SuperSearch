using SuperSearch.Core.Matching;
using SuperSearch.Core.Output;

namespace SuperSearch.Core.Tests;

public class MatchingTests
{
    private static SearchTerm? First(string text, params SearchTerm[] terms) => new TermSet(terms).FindFirst(text)?.Term;

    [Theory]
    [InlineData("The Dolor report", true)]
    [InlineData("dolor", true)]
    [InlineData("(Dolor)", true)]
    [InlineData("Dolors", false)]
    [InlineData("Dolorem", false)]
    [InlineData("my_Dolor_file", false)]
    public void Whole_word_case_insensitive_by_default(string text, bool expected)
    {
        Assert.Equal(expected, First(text, new SearchTerm("Dolor")) is not null);
    }

    /// <summary>Every row of the matching table in README.md.</summary>
    [Theory]
    [InlineData("dolor", true, false, "dolor", true)]
    [InlineData("dolor", true, false, "Dolor sit", true)]
    [InlineData("dolor", true, false, "(dolor)", true)]
    [InlineData("dolor", true, false, "dolor-amet", true)]
    [InlineData("dolor", true, false, "dolorem", false)]
    [InlineData("dolor", true, false, "doloribus", false)]
    [InlineData("dolor", true, false, "my_dolor_file", false)]
    [InlineData("dolor", false, false, "dolorem", true)]
    [InlineData("dolor", false, false, "doloribus", true)]
    [InlineData("Lorem", true, false, "LOREM", true)]
    [InlineData("Lorem", true, false, "lorem", true)]
    [InlineData("Lorem", true, true, "Lorem", true)]
    [InlineData("Lorem", true, true, "lorem", false)]
    [InlineData("Lorem", true, true, "LOREM", false)]
    [InlineData("lorem ipsum", true, false, "Lorem  Ipsum", true)]
    [InlineData("lorem ipsum", true, false, "lorem-ipsum", true)]
    [InlineData("lorem ipsum", true, false, "the end: lorem\r\nipsum starts here", true)]
    [InlineData("lorem ipsum", true, false, "loremipsum", false)]
    public void Readme_matching_table(string term, bool wholeWord, bool matchCase, string text, bool expected)
    {
        Assert.Equal(expected, First(text, new SearchTerm(term, matchCase, wholeWord)) is not null);
    }

    [Fact]
    public void Case_sensitive_terms()
    {
        var term = new SearchTerm("UPA", CaseSensitive: true);
        Assert.NotNull(First("UPA-Plugin", term));
        Assert.Null(First("upa-plugin", term));
    }

    [Fact]
    public void Part_of_word_mode()
    {
        Assert.NotNull(First("secretary", new SearchTerm("secret", WholeWord: false)));
    }

    [Theory]
    [InlineData("Lorem Ipsum")]
    [InlineData("lorem   ipsum")]
    [InlineData("Lorem\r\nIpsum")]
    [InlineData("Lorem - Ipsum")]
    [InlineData("LOREM_IPSUM")]
    public void Multi_word_terms_tolerate_line_breaks_and_punctuation(string text)
    {
        Assert.NotNull(First(text, new SearchTerm("Lorem Ipsum")));
    }

    [Fact]
    public void Multi_word_terms_still_need_the_gap()
    {
        Assert.Null(First("LoremIpsum", new SearchTerm("Lorem Ipsum")));
    }

    [Fact]
    public void Terms_with_punctuation_at_the_edges_work_in_whole_word_mode()
    {
        Assert.NotNull(First("we use C++ here", new SearchTerm("C++")));
        Assert.NotNull(First("ported to .NET today", new SearchTerm(".NET")));
    }

    [Fact]
    public void Reports_which_term_matched()
    {
        var set = new TermSet([new SearchTerm("alpha"), new SearchTerm("beta")]);
        Assert.Equal("beta", set.FindFirst("x beta alpha")!.Value.Term.Text);
        Assert.Equal(2, set.FindAll("beta alpha").Count());
    }

    [Fact]
    public void Empty_term_list_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new TermSet([new SearchTerm("  ")]));
    }

    [Fact]
    public void Context_stops_at_first_hit_or_records_each_term_location_once()
    {
        var terms = new TermSet([new SearchTerm("a1"), new SearchTerm("b2")]);
        var first = new SearchContext(terms, allHits: false, CancellationToken.None);
        Assert.True(first.Search("a1 b2", "x"));
        Assert.Single(first.Hits);

        var all = new SearchContext(terms, allHits: true, CancellationToken.None);
        Assert.False(all.Search("a1 b2 a1", "x"));
        Assert.False(all.Search("a1", "x"));
        Assert.Equal(2, all.Hits.Count);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("-1", "'-1")]
    [InlineData("@cmd", "'@cmd")]
    public void Csv_values_are_quoted_and_formulas_neutralised(string value, string expected)
    {
        Assert.Equal(expected, CsvLog.Escape(value));
    }
}
