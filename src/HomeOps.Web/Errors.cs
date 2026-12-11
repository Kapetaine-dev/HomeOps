using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Npgsql;

namespace HomeOps.Web;

/// <summary>
/// Réponses d'erreur (spec §14.2, REQ-API01, REQ-SEC03) : Problem Details sous /api, une phrase ailleurs ; jamais l'exception,
/// seulement une référence à retrouver dans les journaux.
/// </summary>
public static class Errors
{
    /// <summary>Erreur non prévue : 503 si la base ne répond pas, sinon 500 ; le corps est écrit par <see cref="WriteAsync"/>.</summary>
    public static Task HandleAsync(HttpContext http)
    {
        var error = http.Features.Get<IExceptionHandlerFeature>()!.Error;
        http.Response.StatusCode = error is BadHttpRequestException refused ? refused.StatusCode
            : IsDatabaseDown(error) ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(Errors))
            .LogError("Réponse {Status}, référence {Reference}", http.Response.StatusCode, http.TraceIdentifier);
        return Task.CompletedTask;
    }

    /// <summary>Corps d'une réponse d'erreur qui n'en a pas.</summary>
    public static Task WriteAsync(StatusCodeContext context)
    {
        var http = context.HttpContext;
        var response = http.Response;
        if (http.Request.Path.StartsWithSegments("/api"))
            return response.WriteAsJsonAsync(Describe(http), options: null, contentType: "application/problem+json");
        // Adresse réservée aux formulaires, lue : page réaffichée après un refus puis rechargée, au retour du réseau notamment
        // (ANO-125). L'accueil plutôt qu'une page vide.
        if (response.StatusCode == StatusCodes.Status405MethodNotAllowed && HttpMethods.IsGet(http.Request.Method))
            response.Redirect("/");
        if (response.StatusCode < 500)
            return Task.CompletedTask;
        response.ContentType = "text/plain; charset=utf-8";
        return response.WriteAsync($"HomeOps a rencontré une erreur. Référence : {http.TraceIdentifier}");
    }

    private static ProblemDetails Describe(HttpContext http)
    {
        var status = http.Response.StatusCode;
        var (code, title) = status switch
        {
            StatusCodes.Status401Unauthorized => ("SESSION_REQUIRED", "Session absente ou expirée."),
            StatusCodes.Status404NotFound => ("NOT_FOUND", "Ressource introuvable."),
            StatusCodes.Status503ServiceUnavailable => ("DEPENDENCY_UNAVAILABLE", "Base de données indisponible."),
            >= 500 => ("INTERNAL_ERROR", "Erreur interne."),
            _ => ("INVALID_REQUEST", "Requête refusée."),
        };
        return new() { Status = status, Title = title, Extensions = { ["code"] = code, ["traceId"] = http.TraceIdentifier } };
    }

    /// <summary>Connexion impossible ou perdue, serveur arrêté ou saturé ; pas les erreurs passagères d'une base qui répond (interblocage).</summary>
    public static bool IsDatabaseDown(Exception? error) => error switch
    {
        null => false,
        PostgresException refused => refused.SqlState.StartsWith("08") || refused.SqlState.StartsWith("57P")
            || refused.SqlState == PostgresErrorCodes.TooManyConnections,
        NpgsqlException { IsTransient: true } => true,
        _ => IsDatabaseDown(error.InnerException),
    };
}

/// <summary>Un texte portant le caractère nul, que PostgreSQL ne sait pas stocker, est refusé avant toute action.</summary>
public sealed class NullCharacterFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.Values.Any(v => v.AttemptedValue?.Contains('\0') == true))
            context.Result = new BadRequestResult();
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
