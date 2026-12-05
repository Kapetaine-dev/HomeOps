using System.Text;
using HomeOps.Data;
using HomeOps.Data.Energy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace HomeOps.Web.Controllers;

/// <summary>
/// Source énergétique (ENE-01) : tester la prise, puis l'enregistrer ou la désactiver. Le worker, seul à joindre la prise,
/// lit son identité et sa puissance (EnergyCheck) ; le Web attend sa réponse 8 s au plus. Le test n'entre jamais dans
/// l'historique ; le mot de passe est chiffré par Data Protection avec un usage dédié et jamais réaffiché.
/// </summary>
public sealed partial class SettingsController
{
    [HttpPost("energy/test")]
    public async Task<IActionResult> EnergyTest([Bind(Prefix = "Energy")] EnergyForm form, CancellationToken ct)
    {
        var source = await db.LatestAsync(ct);
        var address = ValidateEnergy(form, source, test: true);
        if (!ModelState.IsValid)
            return await EnergyViewAsync(form, StatusCodes.Status400BadRequest, ct);
        var (check, failure) = await TestPlugAsync(form, address!, Credential(form, source), ct);
        if (failure is not null)
            return failure;
        var other = source is not null && source.DeviceIdentity != check!.DeviceIdentity
            ? " C'est une autre prise que celle enregistrée : l'enregistrer ouvrira un nouvel historique." : "";
        var again = string.IsNullOrEmpty(form.Password) ? "" : " Ressaisissez le mot de passe pour enregistrer : il n'est jamais réaffiché.";
        return await EnergyViewAsync(form, StatusCodes.Status200OK, ct, notice:
            $"Prise jointe : « {check!.DeviceIdentity} », {check.PowerW!.Value.ToString("0.###", Ui.French)} W à l'instant. Rien n'est enregistré.{other}{again}");
    }

    /// <summary>
    /// Enregistre la configuration : la prise est testée à l'activation ou quand son adresse ou son mot de passe change, et son
    /// identité désigne la source ; une autre prise en ouvre une nouvelle. Tarif et puissance se modifient sans test, la
    /// désactivation aussi. Une configuration modifiée depuis l'affichage du formulaire n'est jamais écrasée.
    /// </summary>
    [HttpPost("energy")]
    public async Task<IActionResult> EnergySave([Bind(Prefix = "Energy")] EnergyForm form, CancellationToken ct)
    {
        var source = await db.LatestAsync(ct);
        var address = ValidateEnergy(form, source, test: false);
        form.TryTariff(out var tariff);
        if (!ModelState.IsValid)
            return await EnergyViewAsync(form, StatusCodes.Status400BadRequest, ct);
        if (source.Revision() != form.Revision)
            return await EnergyViewAsync(form, StatusCodes.Status409Conflict, ct, conflict: true);
        var credential = Credential(form, source);
        string? identity = null;
        if (form.Enabled && source is { Enabled: true } && source.Kind == energy.Kind && SameAddress(address, source)
            && string.IsNullOrEmpty(form.Password) && !form.RemovePassword)
            identity = source.DeviceIdentity; // prise déjà jointe à cette adresse avec ce mot de passe
        else if (form.Enabled)
        {
            var (check, failure) = await TestPlugAsync(form, address!, credential, ct);
            if (failure is not null)
                return failure;
            identity = check!.DeviceIdentity;
        }
        var change = await db.SaveSourceAsync(new SourceSettings(form.Enabled, address, credential, tariff, form.MaxPowerW), identity, energy.Kind,
            form.Revision, clock, HttpContext.TraceIdentifier, ct);
        return change switch
        {
            SourceChange.Stale => await EnergyViewAsync(form, StatusCodes.Status409Conflict, ct, conflict: true),
            SourceChange.Created => Redirect("/settings?notice=energy-created"),
            _ => Redirect(form.Enabled ? "/settings?notice=energy-saved" : "/settings?notice=energy-disabled"),
        };
    }

    /// <summary>
    /// Contrôle la saisie et renvoie l'adresse normalisée ; désactiver laisse l'adresse et la puissance facultatives. Le mot de
    /// passe enregistré n'est jamais envoyé à une autre adresse : il faut le ressaisir ou le retirer.
    /// </summary>
    private string? ValidateEnergy(EnergyForm form, EnergySource? source, bool test)
    {
        if (form.Password is { Length: > EnergyForm.PasswordLength } || form.Password?.Any(char.IsControl) == true)
            ModelState.AddModelError("Energy.Password", $"Le mot de passe compte {EnergyForm.PasswordLength} caractères au plus, sans retour à la ligne.");
        var optional = !test && !form.Enabled;
        var address = Sources.ParseAddress(form.Address);
        if (address is null && !(optional && string.IsNullOrWhiteSpace(form.Address)))
            ModelState.AddModelError("Energy.Address", "Indiquez le nom ou l'adresse IP de la prise sur le réseau local, sans http:// ni port.");
        if (address is not null && source?.CredentialProtected is not null && !SameAddress(address, source)
            && string.IsNullOrEmpty(form.Password) && !form.RemovePassword)
            ModelState.AddModelError("Energy.Password", "Nouvelle adresse : ressaisissez le mot de passe de la prise, ou retirez-le. L'ancien n'est jamais envoyé à une autre adresse.");
        if (test)
            return address;
        if (!form.TryTariff(out _))
            ModelState.AddModelError("Energy.Tariff", "Le tarif est compris entre 0 et 10 €/kWh, avec 4 décimales au plus.");
        if (form.MaxPowerW is not (>= 1 and <= EnergyForm.MaxPower) && !(optional && form.MaxPowerW is null))
            ModelState.AddModelError("Energy.MaxPowerW", "Indiquez la puissance maximale du matériel, de 1 à 10 000 W (3680 W pour une prise 16 A).");
        return address;
    }

    private static bool SameAddress(string? address, EnergySource source) => string.Equals(address, source.Address, StringComparison.OrdinalIgnoreCase);

    /// <summary>Mot de passe chiffré à utiliser : le nouveau, aucun s'il est retiré, sinon celui de la configuration affichée.</summary>
    private byte[]? Credential(EnergyForm form, EnergySource? source) => !string.IsNullOrEmpty(form.Password)
        ? keys.CreateProtector(EnergySettings.CredentialPurpose).Protect(Encoding.UTF8.GetBytes(form.Password))
        : form.RemovePassword ? null : source?.CredentialProtected;

    /// <summary>Test par le worker ; en échec, la page à renvoyer : 503 sans worker ni réponse à temps, 422 si la prise est en cause.</summary>
    private async Task<(EnergyCheck? Check, IActionResult? Failure)> TestPlugAsync(EnergyForm form, string address, byte[]? credential, CancellationToken ct)
    {
        if (!await db.IsAliveAsync(clock.GetUtcNow(), ct))
            return (null, await EnergyViewAsync(form, StatusCodes.Status503ServiceUnavailable, ct,
                error: "Test impossible : le worker ne répond pas. Réessayez dans un instant."));
        var check = await db.CheckAsync(address, credential, clock, ct);
        return check.State == EnergyCheckState.Done ? (check, null) : (null, check.ResultCode == EnergyErrors.Expired
            ? await EnergyViewAsync(form, StatusCodes.Status503ServiceUnavailable, ct,
                error: "Test impossible : le worker n'a pas traité la demande à temps. Réessayez dans un instant.")
            : await EnergyViewAsync(form, StatusCodes.Status422UnprocessableEntity, ct,
                error: $"La prise n'a pas pu être lue : {Ui.EnergyError(check.ResultCode)}. Rien n'est enregistré."));
    }

    private async Task<ViewResult> EnergyViewAsync(EnergyForm form, int status, CancellationToken ct, string? notice = null, string? error = null,
        bool conflict = false)
    {
        Response.StatusCode = status;
        form.Password = null; // jamais réaffiché
        var page = await PageAsync(await FormAsync(ct), ct, form);
        return View("Index", page with { Energy = page.Energy with { Notice = notice, Error = error, Conflict = conflict } });
    }
}
