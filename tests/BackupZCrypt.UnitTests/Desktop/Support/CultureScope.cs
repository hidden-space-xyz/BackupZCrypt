using System.Globalization;

namespace BackupZCrypt.UnitTests.Desktop.Support;

/// <summary>
/// Switches the current culture and UI culture of the calling async flow until disposed, so a test can
/// read localized text and formatted numbers without affecting tests that run in parallel.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo previousCulture;

    private readonly CultureInfo previousUICulture;

    private CultureScope(CultureInfo culture)
    {
        this.previousCulture = CultureInfo.CurrentCulture;
        this.previousUICulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>
    /// Switches both cultures to the named culture.
    /// </summary>
    /// <param name="name">The culture name, such as <c>es-ES</c>; empty for the invariant culture.</param>
    /// <returns>The scope that restores the previous cultures when disposed.</returns>
    public static CultureScope Use(string name)
    {
        return new(CultureInfo.GetCultureInfo(name));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CultureInfo.CurrentCulture = this.previousCulture;
        CultureInfo.CurrentUICulture = this.previousUICulture;
    }
}
