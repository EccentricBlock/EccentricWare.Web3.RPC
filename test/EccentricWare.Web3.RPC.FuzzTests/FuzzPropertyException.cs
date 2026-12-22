using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace EccentricWare.Web3.RPC.FuzzTests;

/// <summary>
/// A violated fuzz property. The targets never catch it, so SharpFuzz reports the input to libFuzzer as a crash and
/// prints this message with the stack.
/// </summary>
internal sealed class FuzzPropertyException : Exception
{
    public FuzzPropertyException()
    {
    }

    public FuzzPropertyException(string message)
        : base(message)
    {
    }

    public FuzzPropertyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Throws when <paramref name="condition"/> is false.</summary>
    public static void Check([DoesNotReturnIf(false)] bool condition, string property)
    {
        if (!condition)
        {
            throw new FuzzPropertyException(property);
        }
    }

    /// <summary>
    /// Throws when <paramref name="condition"/> is false. The interpolated message is formatted only then, so passing
    /// checks cost no allocation and keep executions per second up.
    /// </summary>
    public static void Check([DoesNotReturnIf(false)] bool condition, [InterpolatedStringHandlerArgument(nameof(condition))] ref CheckMessage property)
    {
        if (!condition)
        {
            throw new FuzzPropertyException(property.ToStringAndClear());
        }
    }

    /// <summary>Runs <paramref name="read"/> on a disposed or default envelope and requires <see cref="ObjectDisposedException"/>.</summary>
    public static void CheckThrowsDisposed(Action read, string member)
    {
        try
        {
            read();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new FuzzPropertyException($"{member} after dispose threw {ex.GetType().Name}, not ObjectDisposedException.", ex);
        }

        throw new FuzzPropertyException($"{member} after dispose returned without throwing.");
    }
}

/// <summary>Formats a <see cref="FuzzPropertyException.Check(bool, ref CheckMessage)"/> message only when the check fails.</summary>
[InterpolatedStringHandler]
internal ref struct CheckMessage
{
    private DefaultInterpolatedStringHandler _inner;

    public CheckMessage(int literalLength, int formattedCount, bool condition, out bool shouldAppend)
    {
        shouldAppend = !condition;
        _inner = shouldAppend ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
    }

    public void AppendLiteral(string value) => _inner.AppendLiteral(value);

    public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);

    public string ToStringAndClear() => _inner.ToStringAndClear();
}
