using Torii.Api.Models;

namespace Torii.Api.Exceptions;

/// <summary>The feature (module) is not enabled for the organization (HTTP 403, <c>FEATURE_DISABLED</c>).</summary>
public sealed class FeatureDisabledException(Feature feature)
    : ToriiException($"The {feature} feature is not enabled for this organization.")
{
    public override int StatusCode => StatusCodes.Status403Forbidden;
    public override string Title => "Feature disabled";
    public override string? Code => "FEATURE_DISABLED";
    public override IReadOnlyDictionary<string, object?>? Extensions =>
        new Dictionary<string, object?> { ["feature"] = feature.ToString() };
}
