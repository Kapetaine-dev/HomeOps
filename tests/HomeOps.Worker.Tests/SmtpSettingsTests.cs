using HomeOps.Data.Monitoring;
using Microsoft.Extensions.Configuration;

namespace HomeOps.Worker.Tests;

/// <summary>§18.2 : configuration du relais SMTP validée au démarrage, TLS obligatoire hors lab.</summary>
public sealed class SmtpSettingsTests
{
    private static SmtpSettings Read(params (string Key, string Value)[] values) => SmtpSettings.From(new ConfigurationBuilder()
        .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>($"HomeOps:{v.Key}", v.Value))).Build());

    [Fact]
    public void A_complete_relay_is_read_with_its_default_port()
    {
        var smtp = Read(("Smtp:Host", "smtp.example.com"), ("Smtp:From", "homeops@example.com"), ("PublicBaseUrl", "https://homeops.lan"));

        Assert.Equal((true, 587, SmtpMode.StartTls, "example.com", "HomeOps"), (smtp.Configured, smtp.Port, smtp.Mode, smtp.Domain, smtp.InstanceName));
        Assert.False(Read().Configured);
    }

    [Theory]
    [InlineData("Smtp:Mode", "None", "Smtp:Mode")]
    [InlineData("Smtp:From", "HomeOps <homeops@example.com>", "Smtp:From")]
    [InlineData("PublicBaseUrl", "http://homeops.lan", "PublicBaseUrl")]
    [InlineData("Smtp:Port", "0", "Smtp:Port")]
    [InlineData("PublicBaseUrl", "https://homeops.lan/sous-dossier", "PublicBaseUrl")]
    [InlineData("Smtp:From", "é@example.com", "Smtp:From")]
    [InlineData("Smtp:User", "homeops", "Smtp:PasswordFile")]
    public void An_unsafe_or_incomplete_relay_stops_the_startup(string key, string value, string reported)
    {
        (string, string)[] valid = [("Smtp:Host", "smtp.example.com"), ("Smtp:From", "homeops@example.com"), ("PublicBaseUrl", "https://homeops.lan")];

        var error = Assert.Throws<FormatException>(() => Read([.. valid.Where(v => v.Item1 != key), (key, value)]));

        Assert.Contains($"HomeOps:{reported}", error.Message);
    }

    [Fact]
    public void A_relay_without_tls_is_admitted_in_the_lab_only()
    {
        var smtp = Read(("Environment", "lab"), ("Smtp:Host", "mail"), ("Smtp:Mode", "None"), ("Smtp:From", "homeops@lab.test"),
            ("PublicBaseUrl", "http://localhost:8443"));

        Assert.Equal((SmtpMode.None, 25), (smtp.Mode, smtp.Port));
    }
}
