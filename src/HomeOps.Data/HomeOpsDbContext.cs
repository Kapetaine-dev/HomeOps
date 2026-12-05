using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HomeOps.Data;

public class HomeOpsDbContext(DbContextOptions<HomeOpsDbContext> options) : DbContext(options)
{
    public DbSet<InstanceSettings> InstanceSettings => Set<InstanceSettings>();
    public DbSet<AdminAccount> AdminAccounts => Set<AdminAccount>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Probe> Probes => Set<Probe>();
    public DbSet<ProbeResult> ProbeResults => Set<ProbeResult>();
    public DbSet<ProbeState> ProbeStates => Set<ProbeState>();
    public DbSet<CheckRequest> CheckRequests => Set<CheckRequest>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<IncidentNote> IncidentNotes => Set<IncidentNote>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Maintenance> Maintenances => Set<Maintenance>();
    public DbSet<DockerAssociation> DockerAssociations => Set<DockerAssociation>();
    public DbSet<ContainerCheck> ContainerChecks => Set<ContainerCheck>();
    public DbSet<EnergyCheck> EnergyChecks => Set<EnergyCheck>();
    public DbSet<Intervention> Interventions => Set<Intervention>();
    public DbSet<EnergySource> EnergySources => Set<EnergySource>();
    public DbSet<EnergyEpoch> EnergyEpochs => Set<EnergyEpoch>();
    public DbSet<EnergyReading> EnergyReadings => Set<EnergyReading>();
    public DbSet<EnergyInterval> EnergyIntervals => Set<EnergyInterval>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<WorkerHeartbeat> WorkerHeartbeats => Set<WorkerHeartbeat>();

    /// <summary>
    /// Options communes au Web, au worker, aux migrations et aux tests. L'historique des migrations vit dans le schéma
    /// <c>migrations</c>, que le compte applicatif lit sans pouvoir l'écrire (REQ-B03).
    /// </summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, "migrations"))
            .UseSnakeCaseNamingConvention();

    /// <summary>
    /// Le mot de passe de la base est lu dans un fichier protégé (spec §18.2), jamais dans la configuration.
    /// Pas de Kerberos : sinon Npgsql tente GSSAPI, absent des images, et le signale à chaque connexion.
    /// </summary>
    public static string ConnectionString(string connectionString, string? passwordFile)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { GssEncryptionMode = GssEncryptionMode.Disable };
        if (passwordFile is not null)
            builder.Password = File.ReadAllText(passwordFile).Trim();
        return builder.ConnectionString;
    }

    /// <summary>Compatible si la base porte exactement les migrations de ce code, ni plus ni moins (REQ-DEP02, REQ-DEP04).</summary>
    public async Task<bool> SchemaIsCurrentAsync(CancellationToken ct) =>
        (await Database.GetAppliedMigrationsAsync(ct)).SequenceEqual(Database.GetMigrations());

    /// <summary>Version de schéma attendue par ce code : horodatage de sa dernière migration.</summary>
    public string SchemaVersion => Database.GetMigrations().Last()[..14];

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // Les index sont exactement ceux du MPD : pas d'index implicite sur les clés étrangères.
        configuration.Conventions.Remove(typeof(ForeignKeyIndexConvention));

        foreach (var type in typeof(HomeOpsDbContext).Assembly.GetTypes().Where(t => t.IsEnum))
            configuration.Properties(type).HaveConversion(typeof(EnumNameConverter<>).MakeGenericType(type));
    }

    protected override void OnModelCreating(ModelBuilder model) =>
        model.ApplyConfigurationsFromAssembly(typeof(HomeOpsDbContext).Assembly);
}

public static class HomeOpsDb
{
    /// <summary>
    /// Enregistre le contexte pour le Web et le worker : ConnectionStrings:HomeOps et HomeOps:DatabasePasswordFile,
    /// lus une fois au premier usage (changer le mot de passe impose un redémarrage).
    /// </summary>
    public static IServiceCollection AddHomeOpsDb(this IServiceCollection services) =>
        services.AddDbContext<HomeOpsDbContext>((provider, options) =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            HomeOpsDbContext.Configure(options, HomeOpsDbContext.ConnectionString(
                configuration.GetConnectionString("HomeOps")
                    ?? throw new InvalidOperationException("ConnectionStrings:HomeOps n'est pas configurée."),
                configuration["HomeOps:DatabasePasswordFile"]));
        }, optionsLifetime: ServiceLifetime.Singleton);
}

/// <summary>Utilisé par « dotnet ef » : la génération de migration n'ouvre aucune connexion.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<HomeOpsDbContext>
{
    public HomeOpsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HomeOpsDbContext>();
        HomeOpsDbContext.Configure(options, "Host=localhost;Database=homeops");
        return new HomeOpsDbContext(options.Options);
    }
}
