namespace ReproStudio.Shared;

/// <summary>A package identity and its original NuGet publication timestamp, when known.</summary>
public sealed record PackageVersionInfo(string Version, DateTimeOffset? Published);
