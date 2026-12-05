using System.Security.Cryptography;
using System.Text;
using HomeOps.Data.Energy;
using Microsoft.AspNetCore.DataProtection;

namespace HomeOps.Worker.Energy;

/// <summary>
/// Mot de passe de la prise, chiffré par le Web avec Data Protection (usage dédié) et déchiffré par le worker à chaque lecture,
/// avec le trousseau du Web monté en lecture seule : le worker ne crée jamais de clé.
/// </summary>
public sealed class PlugPassword(IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector(EnergySettings.CredentialPurpose);

    /// <summary>Mot de passe en clair, null sans mot de passe ; false si la clé manque ou si le chiffré est altéré.</summary>
    public bool TryReveal(byte[]? value, out string? password)
    {
        password = null;
        if (value is null)
            return true;
        try
        {
            password = Encoding.UTF8.GetString(protector.Unprotect(value));
            return true;
        }
        catch (Exception e) when (e is CryptographicException or InvalidOperationException) // trousseau vide ou clé inconnue
        {
            return false;
        }
    }
}
