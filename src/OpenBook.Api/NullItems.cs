using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;

namespace OpenBook.Api;

/// <summary>
/// Finds a <c>null</c> among the items of a list in a JSON body (<c>"lines": [null]</c>). JSON reading lets it through,
/// whatever the list's item type says, and no service expects one: it's the caller's mistake, answered as such in one place.
/// </summary>
internal static class NullItems
{
    /// <summary>The request types' own properties that can hold a list, read once per type.</summary>
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();

    /// <summary>The list with a null item, by its name in the body ("" when the body is the list); null when there's none.</summary>
    public static string? Find(EndpointFilterInvocationContext context)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType is not { } type || !context.HttpContext.Request.HasJsonContentType())
            return null;
        return context.Arguments.FirstOrDefault(a => a is not null && type.IsInstanceOfType(a)) is { } body ? In(body, "") : null;
    }

    private static string? In(object value, string name)
    {
        // Values can't be null, and a null in a dictionary may mean something (a custom field cleared).
        if (value is string or JsonElement or IDictionary)
            return null;
        if (value is IEnumerable list)
        {
            if (value.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && i.GenericTypeArguments[0].IsValueType))
                return null;
            foreach (var item in list)
            {
                if (item is null)
                    return name;
                if (In(item, name) is { } nested)
                    return nested;
            }

            return null;
        }

        foreach (var property in Properties.GetOrAdd(value.GetType(), Readable))
        {
            if (property.GetValue(value) is { } held && In(held, JsonNamingPolicy.CamelCase.ConvertName(property.Name)) is { } found)
                return found;
        }

        return null;
    }

    private static PropertyInfo[] Readable(Type type) => type.Assembly.GetName().Name?.StartsWith("OpenBook.", StringComparison.Ordinal) != true ? [] :
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0 && !p.PropertyType.IsValueType && p.PropertyType != typeof(string))];
}
