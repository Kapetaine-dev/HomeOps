using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HomeOps.Data;

/// <summary>Valeurs stockées des énumérations : UPPER_SNAKE (MPD), minuscules pour les états Docker.</summary>
public static class EnumNames<T> where T : struct, Enum
{
    private static readonly FrozenDictionary<T, string> ToDb = Enum.GetValues<T>()
        .ToFrozenDictionary(v => v, v => EnumFormat.Snake(v.ToString(), lower: typeof(T) == typeof(DockerState)));

    private static readonly FrozenDictionary<string, T> FromDb = ToDb.ToFrozenDictionary(p => p.Value, p => p.Key);

    public static string Write(T value) => ToDb[value];

    public static T Read(string value) => FromDb[value];

    public static bool TryRead(string value, out T result) => FromDb.TryGetValue(value, out result);
}

public sealed class EnumNameConverter<T>() : ValueConverter<T, string>(v => EnumNames<T>.Write(v), s => EnumNames<T>.Read(s))
    where T : struct, Enum;

internal static partial class EnumFormat
{
    public static string Snake(string name, bool lower)
    {
        var snake = Boundary().Replace(name, "_$1");
        return lower ? snake.ToLowerInvariant() : snake.ToUpperInvariant();
    }

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex Boundary();
}
