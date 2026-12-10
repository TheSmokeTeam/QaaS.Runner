using System.ComponentModel.DataAnnotations;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;

namespace QaaS.Runner.Sessions.Actions.Transactions.Builders;

/// <summary>
/// Adds protocol-aware input selection validation to transaction configuration.
/// </summary>
public partial class TransactionBuilder : IValidatableObject
{
    /// <summary>
    /// Validates data-source selection, source-free HTTP GET, and Temporal timeout and serialization settings.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var hasConfiguredDataSourceSelectors =
            DataSourceNames != null || DataSourcePatterns != null;
        var hasNonEmptyDataSourceSelectors =
            DataSourceNames is { Length: > 0 } || DataSourcePatterns is { Length: > 0 };

        if (Temporal != null)
        {
            if (SendEmptyRequest || GetConfiguredProtocols().Length > 1)
                yield return new ValidationResult(
                    "Temporal requires a data-driven transaction with exactly one protocol.",
                    [nameof(Temporal)]
                );
            if (TimeoutMs is not > 0)
                yield return new ValidationResult(
                    "Temporal transactions require a positive TimeoutMs.",
                    [nameof(TimeoutMs)]
                );
            if (InputSerialize != null || OutputDeserialize != null)
                yield return new ValidationResult(
                    "Temporal converts the argument and result. Omit InputSerialize and OutputDeserialize.",
                    [nameof(InputSerialize), nameof(OutputDeserialize)]
                );
        }

        if (!SendEmptyRequest)
        {
            if (!hasConfiguredDataSourceSelectors)
                yield return new ValidationResult(
                    $"At least one of {nameof(DataSourceNames)} or {nameof(DataSourcePatterns)} must be configured unless {nameof(SendEmptyRequest)} is enabled.",
                    [nameof(DataSourceNames), nameof(DataSourcePatterns)]
                );
            yield break;
        }

        if (hasNonEmptyDataSourceSelectors)
        {
            yield return new ValidationResult(
                $"The {nameof(SendEmptyRequest)} field cannot be enabled when {nameof(DataSourceNames)} or {nameof(DataSourcePatterns)} contains entries.",
                [nameof(SendEmptyRequest), nameof(DataSourceNames), nameof(DataSourcePatterns)]
            );
        }

        if (Http?.Method != HttpMethods.Get || Grpc != null)
        {
            yield return new ValidationResult(
                $"The {nameof(SendEmptyRequest)} field can be enabled only for an HTTP GET transaction.",
                [nameof(SendEmptyRequest), nameof(Http), nameof(Grpc)]
            );
        }

        if (InputSerialize != null)
        {
            yield return new ValidationResult(
                $"The {nameof(InputSerialize)} field must be empty when {nameof(SendEmptyRequest)} is enabled because the request has no body.",
                [nameof(SendEmptyRequest), nameof(InputSerialize)]
            );
        }
    }
}
