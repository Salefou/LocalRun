namespace LocalRun.Core.Modules;

/// <summary>
/// The build configuration of a plan (<c>pack --configuration</c>) as <c>dotnet</c> arguments, each with a leading space,
/// all empty without one: dotnet's own default applies (Release for <c>pack</c> on SDK 8, Debug for the others).
/// </summary>
/// <param name="Build">For <c>clean</c> and <c>pack</c>: <c>-c</c>.</param>
/// <param name="Restore">For <c>restore</c>, which has no <c>-c</c>: the property, so a package reference conditioned on
/// the configuration restores as the pack will build.</param>
internal sealed record ConfigurationArguments(string Build, string Restore)
{
    public static ConfigurationArguments Of(string? configuration) =>
        string.IsNullOrEmpty(configuration)
            ? new(string.Empty, string.Empty)
            : new($" -c \"{configuration}\"", $" -p:Configuration=\"{configuration}\"");
}
