using System.Text;
using HomeOps.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Auth;

/// <summary>Récupération locale du compte par l'exploitant (REQ-A10, DEC15) : sans rouvrir l'initialisation.</summary>
public static class AdminRecovery
{
    public const string Command = "reset-admin-password";

    public static async Task<string?> ResetAsync(IServiceProvider services, string password, string confirmation,
        CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<HomeOpsDbContext>();
        var clock = provider.GetRequiredService<TimeProvider>();

        var admin = await db.AdminAccounts.SingleOrDefaultAsync(ct);
        if (admin is null) return "Instance non initialisée : créer le compte depuis la page d'initialisation.";
        if (provider.GetRequiredService<PasswordPolicy>().Validate(password, admin.Login) is { } error) return error;
        if (password != confirmation) return "La confirmation ne correspond pas.";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        admin.PasswordHash = provider.GetRequiredService<IPasswordHasher<AdminAccount>>().HashPassword(admin, password);
        admin.FailedLoginCount = 0;
        admin.LockoutUntil = null;
        Audit.Add(db, clock, ActorType.Operator, "account.recovery", AuditOutcome.Success);
        await db.SaveChangesAsync(ct);
        await provider.GetRequiredService<Sessions>().RevokeAdminSessionsAsync(ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    public static async Task<int> RunFromConsoleAsync(IServiceProvider services)
    {
        var password = ReadSecret("Nouveau mot de passe : ");
        var confirmation = ReadSecret("Confirmation : ");
        var error = await ResetAsync(services, password, confirmation);
        Console.WriteLine(error ?? "Mot de passe réinitialisé ; sessions administrateur révoquées.");
        return error is null ? 0 : 1;
    }

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var value = new StringBuilder();
        for (var key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
        {
            if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; }
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        }
        Console.WriteLine();
        return value.ToString();
    }
}
