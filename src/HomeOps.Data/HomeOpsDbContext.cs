using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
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
    public DbSet<Intervention> Interventions => Set<Intervention>();
    public DbSet<EnergySource> EnergySources => Set<EnergySource>();
    public DbSet<EnergyEpoch> EnergyEpochs => Set<EnergyEpoch>();
    public DbSet<EnergyReading> EnergyReadings => Set<EnergyReading>();
    public DbSet<EnergyInterval> EnergyIntervals => Set<EnergyInterval>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<WorkerHeartbeat> WorkerHeartbeats => Set<WorkerHeartbeat>();

    /// <summary>Options communes au Web, au worker, aux migrations et aux tests.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();

    /// <summary>Le mot de passe de la base est lu dans un fichier protégé (spec §18.2), jamais dans la configuration.</summary>
    public static string ConnectionString(string connectionString, string? passwordFile) =>
        passwordFile is null
            ? connectionString
            : new NpgsqlConnectionStringBuilder(connectionString) { Password = File.ReadAllText(passwordFile).Trim() }.ConnectionString;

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
