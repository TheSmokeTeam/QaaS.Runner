using System.ComponentModel.DataAnnotations;
using QaaS.Framework.Protocols.ConfigurationObjects.Http;

namespace QaaS.Runner.Sessions.Actions.Transactions.Builders;

/// <summary>
/// Adds protocol-aware input selection validation to transaction configuration.
/// </summary>
public partial class TransactionBuilder : IValidatableObject
{
    /// <summary>
    /// Validates that a transaction either selects input data or explicitly requests a source-free HTTP GET.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        var hasConfiguredDataSourceSelectors =
            DataSourceNames != null || DataSourcePatterns != null;
        var hasNonEmptyDataSourceSelectors =
            DataSourceNames is { Length: > 0 } || DataSourcePatterns is { Length: > 0 };

        var temporalRestrictions = new List<ValidationResult>();
        if (Temporal is not null)
        {
            if (SendEmptyRequest)
            {
                temporalRestrictions.Add(
                    new ValidationResult(
                        $"The {nameof(SendEmptyRequest)} field is not supported for Temporal transactions.",
                        [nameof(SendEmptyRequest), nameof(Temporal)]
                    )
                );
            }

            if (InputSerialize is not null)
            {
                temporalRestrictions.Add(
                    new ValidationResult(
                        $"The {nameof(InputSerialize)} field is not supported for Temporal transactions because Temporal owns payload conversion.",
                        [nameof(InputSerialize), nameof(Temporal)]
                    )
                );
            }

            if (OutputDeserialize is not null)
            {
                temporalRestrictions.Add(
                    new ValidationResult(
                        $"The {nameof(OutputDeserialize)} field is not supported for Temporal transactions because Temporal owns payload conversion.",
                        [nameof(OutputDeserialize), nameof(Temporal)]
                    )
                );
            }
        }

        if (!SendEmptyRequest)
        {
            if (!hasConfiguredDataSourceSelectors)
            {
                temporalRestrictions.Add(
                    new ValidationResult(
                        $"At least one of {nameof(DataSourceNames)} or {nameof(DataSourcePatterns)} must be configured unless {nameof(SendEmptyRequest)} is enabled.",
                        [nameof(DataSourceNames), nameof(DataSourcePatterns)]
                    )
                );
            }

            return temporalRestrictions;
        }

        var validationResults = temporalRestrictions;
        if (hasNonEmptyDataSourceSelectors)
        {
            validationResults.Add(
                new ValidationResult(
                    $"The {nameof(SendEmptyRequest)} field cannot be enabled when {nameof(DataSourceNames)} or {nameof(DataSourcePatterns)} contains entries.",
                    [nameof(SendEmptyRequest), nameof(DataSourceNames), nameof(DataSourcePatterns)]
                )
            );
        }

        if (Http?.Method != HttpMethods.Get || Grpc != null)
        {
            validationResults.Add(
                new ValidationResult(
                    $"The {nameof(SendEmptyRequest)} field can be enabled only for an HTTP GET transaction.",
                    [nameof(SendEmptyRequest), nameof(Http), nameof(Grpc)]
                )
            );
        }

        if (InputSerialize != null)
        {
            validationResults.Add(
                new ValidationResult(
                    $"The {nameof(InputSerialize)} field must be empty when {nameof(SendEmptyRequest)} is enabled because the request has no body.",
                    [nameof(SendEmptyRequest), nameof(InputSerialize)]
                )
            );
        }

        return validationResults;
    }
}
