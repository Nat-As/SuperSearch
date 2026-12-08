using System.Globalization;
using System.Text;
using SuperSearch.Core.Scanning;

namespace SuperSearch.Core.Output;

/// <summary>Renders the human-readable summary: progress tree, tallies, skip reasons, settings.</summary>
public static class SummaryWriter
{
    public static string StatusTag(UnitStatus status) => status switch
    {
        UnitStatus.Pending => "[pending]",
        UnitStatus.Scanning => "[scanning]",
        UnitStatus.Complete => "[complete]",
        UnitStatus.Excluded => "[excluded]",
        _ => "[unreadable]",
    };

    public static string Render(ScanSession s, ScanOptions o)
    {
        var sb = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        sb.AppendLine("SuperSearch summary");
        sb.AppendLine(c, $"Started: {s.StartedLocal:yyyy-MM-dd HH:mm:ss}   Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}   Elapsed: {s.Elapsed:hh\\:mm\\:ss}");
        sb.AppendLine(c, $"Status: {PhaseText(s)}");
        sb.AppendLine(c, $"Progress: {s.UnitsComplete}/{s.Units.Count} folders complete ({s.Progress * 100:0.0}%)");
        sb.AppendLine();

        foreach (var root in s.Tree)
        {
            sb.AppendLine(c, $"{root.Path}\\  {Tag(root)}");
            for (var i = 0; i < root.Children.Count; i++)
            {
                var top = root.Children[i];
                var last = i == root.Children.Count - 1;
                sb.AppendLine(c, $"{(last ? "└── " : "├── ")}{top.Name}\\  {Tag(top)}");
                for (var j = 0; j < top.Children.Count; j++)
                {
                    var sub = top.Children[j];
                    sb.AppendLine(c, $"{(last ? "    " : "│   ")}{(j == top.Children.Count - 1 ? "└── " : "├── ")}{sub.Name}\\  {Tag(sub)}");
                }
            }

            sb.AppendLine();
        }

        sb.AppendLine(new string('=', 79));
        sb.AppendLine("TALLY");
        sb.AppendLine(c, $"  Files found:              {s.FilesFound:N0}");
        sb.AppendLine(c, $"  Files searched:           {s.FilesSearched:N0}   ({s.BytesSearched / (1024.0 * 1024):N0} MB)");
        sb.AppendLine(c, $"  Files with hits:          {s.FilesWithHits:N0}   (details in results.csv)");
        sb.AppendLine(c, $"  Files partly searched:    {s.FilesPartlySearched:N0}");
        sb.AppendLine(c, $"  Files skipped:            {s.FilesSkipped:N0}");
        sb.AppendLine(c, $"  Files with errors:        {s.FilesFailed:N0}");
        sb.AppendLine(c, $"  Folders traversed:        {s.DirectoriesTraversed:N0}");
        sb.AppendLine(c, $"  Folders excluded:         {s.DirectoriesExcluded:N0}");
        sb.AppendLine(c, $"  Folders unreadable:       {s.DirectoriesUnreadable:N0}");
        sb.AppendLine(c, $"  Pictures/pages read (OCR): {s.PicturesRead:N0}   (OCR failures: {s.OcrFailures:N0})");
        sb.AppendLine(c, $"  Text recognition (OCR):   {s.OcrStatus}");
        sb.AppendLine();
        sb.AppendLine("NOT FULLY SEARCHED, BY REASON (every file and folder is listed in skipped.csv)");
        var reasons = s.SkipReasons.OrderByDescending(r => r.Value).ToList();
        if (reasons.Count == 0)
        {
            sb.AppendLine("  (none)");
        }

        foreach (var (reason, count) in reasons)
        {
            sb.AppendLine(c, $"  {count,8:N0}  {reason}");
        }

        sb.AppendLine();
        sb.AppendLine("SEARCH TERMS");
        foreach (var t in s.Terms)
        {
            sb.AppendLine(c, $"  {t.Text}   ({(t.CaseSensitive ? "match case" : "any case")}, {(t.WholeWord ? "whole word" : "part of word")})");
        }

        sb.AppendLine(c, $"  First hit per file only: {(o.AllHits ? "no (all hits recorded)" : "yes")}   File names searched: {(o.MatchFileNames ? "yes" : "no")}");
        sb.AppendLine();
        sb.AppendLine("BLACKLIST");
        if (o.Blacklist.Count == 0)
        {
            sb.AppendLine("  (none)");
        }

        foreach (var rule in o.Blacklist)
        {
            sb.AppendLine(c, $"  {rule}");
        }

        return sb.ToString();
    }

    private static string Tag(TreeNode node) =>
        node.ExcludedReason is { } why ? $"[excluded: {why}]" : StatusTag(node.Status);

    private static string PhaseText(ScanSession s) => s.Phase switch
    {
        ScanPhase.Finished => "FINISHED",
        ScanPhase.Stopped => "STOPPED before finishing; results so far are complete for the folders marked [complete]",
        ScanPhase.Failed => "FAILED: " + s.FailureMessage,
        _ => "running",
    };
}
