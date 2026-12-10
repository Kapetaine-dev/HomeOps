using System.Globalization;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using Microsoft.AspNetCore.Html;

namespace HomeOps.Web.Tests;

/// <summary>Pouls des services (design « Organique ») : une barre par contrôle réel, et sa légende chiffrée.</summary>
public sealed class PulseTests
{
    private static readonly Beat[] Beats = [new(10, ProbeOutcome.Pass), new(1000, ProbeOutcome.Fail), new(0, ProbeOutcome.ErrorInternal)];

    [Fact]
    public void Bars_follow_the_real_checks_newest_last_on_a_log_scale()
    {
        CultureInfo.CurrentCulture = Ui.French;
        var svg = ((HtmlString)Ui.Beats(Beats, 5)).Value!;

        Assert.StartsWith("""<svg class="pulse" viewBox="0 0 20 20" preserveAspectRatio="none" aria-hidden="true" focusable="false">""", svg);
        Assert.Contains("""<rect class="pulse-none" x="0" y="19" width="2.5" height="1"/><rect class="pulse-none" x="4" """, svg);
        Assert.Contains("""<rect class="pulse-bar" x="8" y="13.1" width="2.5" height="6.9"/>""", svg); // 20 × ln 11 / ln 1001
        Assert.Contains("""<rect class="pulse-bar pulse-fail" x="12" y="0" width="2.5" height="20"/>""", svg);
        Assert.Contains("""<rect class="pulse-bar pulse-unknown" x="16" y="17" width="2.5" height="3"/>""", svg);
        Assert.Equal(2, ((HtmlString)Ui.Beats(Beats, 2)).Value!.Split("<rect").Length - 1);
    }

    [Fact]
    public void The_legend_counts_checks_failures_and_inconclusive_results()
    {
        Assert.Equal("3 contrôles · le plus long 1000 ms · 1 échec · 1 non concluant", Ui.BeatsSummary(Beats));
        Assert.Equal("1 contrôle · le plus long 10 ms · aucun échec", Ui.BeatsSummary(Beats[..1]));
        Assert.Equal("aucun contrôle depuis 24 heures", Ui.BeatsSummary([]));
    }
}
