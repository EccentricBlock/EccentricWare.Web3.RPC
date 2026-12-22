using System.Globalization;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// Shared checks for the options types. Each check returns whether the value passes and, when given a list, adds a
/// message naming the option by its path. <c>IsValid</c> passes no list, so it allocates nothing.
/// </summary>
internal static class OptionsValidation
{
    /// <summary>Checks that <paramref name="value"/> is at least <paramref name="minimum"/>.</summary>
    internal static bool AtLeast(List<string>? errors, string path, string name, long value, long minimum)
    {
        if (value >= minimum)
        {
            return true;
        }

        errors?.Add(string.Create(CultureInfo.InvariantCulture, $"{path}.{name} must be at least {minimum}; it is {value}."));
        return false;
    }

    /// <summary>Checks that <paramref name="value"/> is at most <paramref name="maximum"/>.</summary>
    internal static bool AtMost(List<string>? errors, string path, string name, long value, long maximum)
    {
        if (value <= maximum)
        {
            return true;
        }

        errors?.Add(string.Create(CultureInfo.InvariantCulture, $"{path}.{name} must be at most {maximum}; it is {value}."));
        return false;
    }

    /// <summary>Checks that <paramref name="value"/> lies from <paramref name="minimum"/> to <paramref name="maximum"/> inclusive.</summary>
    internal static bool InRange(List<string>? errors, string path, string name, TimeSpan value, TimeSpan minimum, TimeSpan maximum)
    {
        if (value >= minimum && value <= maximum)
        {
            return true;
        }

        errors?.Add(string.Create(CultureInfo.InvariantCulture, $"{path}.{name} must be from {minimum} to {maximum}; it is {value}."));
        return false;
    }
}
