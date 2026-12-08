using System.Net;
using System.Text;

namespace Homey.Digest;

/// <summary>Plain-text and HTML versions of a digest. The HTML is one small self-contained page: no remote images, scripts or links.</summary>
public static class DigestRenderer
{
    public static string Text(DigestReport d)
    {
        var sb = new StringBuilder();
        sb.AppendLine(d.Subject).AppendLine();

        if (d.HealthProblems.Count > 0)
        {
            sb.AppendLine("NEEDS ATTENTION");
            foreach (var p in d.HealthProblems) sb.AppendLine("  ! " + p);
            sb.AppendLine();
        }
        Section(sb, "URGENT", d.Urgent);
        Section(sb, "TODAY", d.Daily);
        Section(sb, "WEEKLY SUMMARY", d.Weekly);

        sb.AppendLine($"Tracking {d.TrackedCount} homes.");
        if (d.NewFavoritesWaiting > 0)
            sb.AppendLine($"{d.NewFavoritesWaiting} new favorite{(d.NewFavoritesWaiting == 1 ? "" : "s")} waiting for your decision.");
        sb.AppendLine($"Generated {d.GeneratedAt:yyyy-MM-dd HH:mm} UTC.");
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, string title, IReadOnlyList<DigestEntry> entries)
    {
        if (entries.Count == 0) return;
        sb.AppendLine(title);
        foreach (var e in entries)
        {
            sb.AppendLine($"  {Heading(e)}");
            foreach (var line in e.Lines) sb.AppendLine($"    - {line}");
        }
        sb.AppendLine();
    }

    private static string Heading(DigestEntry e)
    {
        var rank = e.Home.Rank is { } r ? $"#{r} " : "";
        var showAddress = !string.IsNullOrWhiteSpace(e.Home.Address) && e.Home.Address != e.Home.DisplayName;
        var where = showAddress ? $" ({e.Home.Address}, MLS {e.Home.MlsNumber})" : $" (MLS {e.Home.MlsNumber})";
        return $"{rank}{e.Home.DisplayName}{where}";
    }

    public static string Html(DigestReport d)
    {
        static string H(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append("<title>").Append(H(d.Subject)).Append("</title>")
          .Append("<style>body{font-family:system-ui,sans-serif;margin:16px;max-width:640px;color:#1a1a1a}")
          .Append("h1{font-size:20px}h2{font-size:15px;margin:20px 0 6px;text-transform:uppercase;letter-spacing:.04em}")
          .Append(".home{margin:10px 0;padding:8px 10px;border-left:4px solid #888;background:#f6f6f6}")
          .Append(".urgent{border-color:#c0392b}.daily{border-color:#2874a6}.weekly{border-color:#7f8c8d}")
          .Append(".where{color:#555;font-size:13px}.problem{background:#fdecea;border-left:4px solid #c0392b;padding:8px 10px;margin:6px 0}")
          .Append("ul{margin:4px 0 0 18px;padding:0}.foot{color:#555;font-size:13px;margin-top:20px}</style></head><body>")
          .Append("<h1>").Append(H(d.Subject)).Append("</h1>");

        if (d.HealthProblems.Count > 0)
        {
            sb.Append("<h2>Needs attention</h2>");
            foreach (var p in d.HealthProblems) sb.Append("<div class=\"problem\">").Append(H(p)).Append("</div>");
        }
        HtmlSection(sb, "Urgent", "urgent", d.Urgent);
        HtmlSection(sb, "Today", "daily", d.Daily);
        HtmlSection(sb, "Weekly summary", "weekly", d.Weekly);

        sb.Append("<p class=\"foot\">Tracking ").Append(d.TrackedCount).Append(" homes.");
        if (d.NewFavoritesWaiting > 0)
            sb.Append("<br>").Append(d.NewFavoritesWaiting).Append(" new favorite").Append(d.NewFavoritesWaiting == 1 ? "" : "s").Append(" waiting for your decision.");
        sb.Append("</p></body></html>");
        return sb.ToString();
    }

    private static void HtmlSection(StringBuilder sb, string title, string css, IReadOnlyList<DigestEntry> entries)
    {
        if (entries.Count == 0) return;
        sb.Append("<h2>").Append(WebUtility.HtmlEncode(title)).Append("</h2>");
        foreach (var e in entries)
        {
            sb.Append("<div class=\"home ").Append(css).Append("\"><strong>")
              .Append(e.Home.Rank is { } r ? "#" + r + " " : "").Append(WebUtility.HtmlEncode(e.Home.DisplayName)).Append("</strong>")
              .Append("<div class=\"where\">")
              .Append(WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(e.Home.Address) || e.Home.Address == e.Home.DisplayName ? "" : e.Home.Address + " · "))
              .Append("MLS ").Append(WebUtility.HtmlEncode(e.Home.MlsNumber)).Append("</div><ul>");
            foreach (var line in e.Lines) sb.Append("<li>").Append(WebUtility.HtmlEncode(line)).Append("</li>");
            sb.Append("</ul></div>");
        }
    }
}
