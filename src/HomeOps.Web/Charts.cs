using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using HomeOps.Data.Energy;
using Microsoft.AspNetCore.Html;

namespace HomeOps.Web;

/// <summary>
/// Graphiques SVG rendus côté serveur, sans script ni style en ligne (CSP). Le tracé s'étire sur la largeur
/// (preserveAspectRatio="none") ; les libellés restent en HTML autour. Une tranche sans relevé ou un jour non mesuré est un trou
/// visible, jamais une valeur zéro (REQ-E06, §11.3).
/// </summary>
public static class Charts
{
    private const int Slot = 10, Height = 100;
    private static readonly decimal[] Steps = [1m, 2m, 2.5m, 5m, 10m];
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>Haut d'échelle lisible (1, 2, 2,5 ou 5 × 10ⁿ) couvrant max, jamais sous min.</summary>
    public static decimal Scale(decimal max, decimal min)
    {
        var value = Math.Max(max, min);
        var magnitude = 1m;
        while (magnitude > value)
            magnitude /= 10;
        while (magnitude * 10 <= value)
            magnitude *= 10;
        return Steps.Select(s => s * magnitude).First(s => s >= value);
    }

    /// <summary>Suites de valeurs absentes ; la dernière tranche, encore en cours de collecte, n'en est pas une.</summary>
    public static IReadOnlyList<Range> Gaps(IReadOnlyList<decimal?> values, bool lastInProgress)
    {
        var count = lastInProgress && values.Count > 0 && values[^1] is null ? values.Count - 1 : values.Count;
        var gaps = new List<Range>();
        for (var i = 0; i < count; i++)
        {
            if (values[i] is not null)
                continue;
            var start = i;
            while (i + 1 < count && values[i + 1] is null)
                i++;
            gaps.Add(start..(i + 1));
        }
        return gaps;
    }

    /// <summary>Courbe en escalier par tranche, interrompue à chaque trou.</summary>
    public static IHtmlContent Power(IReadOnlyList<decimal?> values, decimal scale, IReadOnlyList<Range> gaps, string label)
    {
        var svg = Open(values.Count, label);
        GapRects(svg, gaps);
        var (line, area) = (new StringBuilder(), new StringBuilder());
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
                continue;
            var y = N(Y(value, scale));
            var start = i == 0 || values[i - 1] is null;
            line.Append(start ? $"M{N(i * Slot)} {y}" : $"V{y}").Append($"H{N((i + 1) * Slot)}");
            area.Append(start ? $"M{N(i * Slot)} {Height}V{y}" : $"V{y}").Append($"H{N((i + 1) * Slot)}");
            if (i + 1 == values.Count || values[i + 1] is null)
                area.Append($"V{Height}Z");
        }
        svg.Append($"""<path class="chart-area" d="{area}"/><path class="chart-line" d="{line}"/>""");
        return Close(svg);
    }

    /// <summary>Une barre par jour : part mesurée, part répartie par estimation au-dessus ; un jour non mesuré est un trou.</summary>
    public static IHtmlContent Days(IReadOnlyList<EnergyDay> days, decimal scale, string label)
    {
        var svg = Open(days.Count, label);
        GapRects(svg, [.. days.Select((d, i) => (d, i)).Where(x => x.d.Energy.Kwh is null).Select(x => x.i..(x.i + 1))]);
        for (var i = 0; i < days.Count; i++)
        {
            if (days[i].Energy is not { Kwh: { } kwh } energy)
                continue;
            var (top, measured) = (Y(kwh, scale), Y(kwh - energy.EstimatedKwh, scale));
            svg.Append($"""<rect class="chart-bar{(energy.Complete ? "" : " chart-partial")}" x="{N(i * Slot + 2)}" y="{N(measured)}" width="6" height="{N(Height - measured)}"/>""");
            if (measured > top)
                svg.Append($"""<rect class="chart-estimated" x="{N(i * Slot + 2)}" y="{N(top)}" width="6" height="{N(measured - top)}"/>""");
        }
        return Close(svg);
    }

    private static StringBuilder Open(int count, string label)
    {
        var width = N(Math.Max(count, 1) * Slot);
        return new StringBuilder(
            $"""<svg class="chart-svg" viewBox="0 0 {width} {Height}" preserveAspectRatio="none" focusable="false" role="img" aria-label="{Encoder.Encode(label)}">""" +
            $"""<line class="chart-grid" x1="0" x2="{width}" y1="{Height / 2}" y2="{Height / 2}"/><line class="chart-grid" x1="0" x2="{width}" y1="{Height}" y2="{Height}"/>""");
    }

    private static void GapRects(StringBuilder svg, IEnumerable<Range> gaps)
    {
        foreach (var gap in gaps)
            svg.Append($"""<rect class="chart-gap" x="{N(gap.Start.Value * Slot)}" y="0" width="{N((gap.End.Value - gap.Start.Value) * Slot)}" height="{Height}"/>""");
    }

    private static HtmlString Close(StringBuilder svg) => new(svg.Append("</svg>").ToString());

    private static decimal Y(decimal value, decimal scale) => Height - Math.Clamp(value / scale, 0, 1) * Height;

    private static string N(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
