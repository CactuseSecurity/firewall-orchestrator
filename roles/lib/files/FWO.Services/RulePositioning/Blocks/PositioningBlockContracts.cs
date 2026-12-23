namespace FWO.Services.RulePositioning.Blocks;

/// <summary>
/// Identifies the semantic value produced by a positioning block.
/// </summary>
public readonly record struct PositioningBlockRole
{
    /// <summary>Gets the stable role name.</summary>
    public string Name { get; }

    /// <summary>
    /// Creates a stable block-role identifier.
    /// </summary>
    public PositioningBlockRole(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A positioning-block role must not be empty.", nameof(name));
        }
        Name = name;
    }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// A side-effect-free node in an in-memory positioning recipe.
/// </summary>
public interface IPositioningBlock<TContext, TOutput>
{
    string Kind { get; }
    PositioningBlockRole OutputRole { get; }
    IReadOnlyList<IPositioningBlock<TContext, TOutput>> Children { get; }
    IReadOnlyList<PositioningBlockRole> RequiredChildRoles { get; }

    /// <summary>
    /// Evaluates this block after all child values have been produced successfully.
    /// </summary>
    Task<PositioningBlockResult<TOutput>> EvaluateAsync(
        TContext context,
        IReadOnlyList<TOutput> childValues,
        CancellationToken cancellationToken);
}

/// <summary>
/// Stable categories for failures inside a positioning recipe.
/// </summary>
public enum PositioningBlockFailureCategory
{
    InvalidRecipe,
    InvalidSnapshot,
    ScopeNotFound,
    ScopeAmbiguous,
    ScopeIndeterminate,
    NoInsertionPoint,
    UnexpectedExecutionFailure
}

/// <summary>
/// Base type for an explicit block evaluation outcome.
/// </summary>
public abstract class PositioningBlockResult<TOutput>
{
    /// <summary>Gets the output type represented by this result contract.</summary>
    public Type OutputType { get; } = typeof(TOutput);

    /// <summary>Restricts construction to success and failure block results.</summary>
    private protected PositioningBlockResult()
    { }
}

/// <summary>
/// Successful block evaluation outcome.
/// </summary>
public sealed class PositioningBlockSuccess<TOutput> : PositioningBlockResult<TOutput>
{
    /// <summary>Gets the successful block output.</summary>
    public TOutput Value { get; }

    /// <summary>
    /// Creates a successful block result.
    /// </summary>
    public PositioningBlockSuccess(TOutput value)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }
}

/// <summary>
/// Failed block evaluation outcome with a safe diagnostic and its originating block kind.
/// </summary>
public sealed class PositioningBlockFailure<TOutput> : PositioningBlockResult<TOutput>
{
    /// <summary>Gets the stable block failure category.</summary>
    public PositioningBlockFailureCategory Category { get; }
    /// <summary>Gets the kind of block that originated the failure.</summary>
    public string OriginatingBlockKind { get; }
    /// <summary>Gets the fixed safe failure diagnostic.</summary>
    public string Diagnostic { get; }
    /// <summary>
    /// Gets an optional sentence naming the evaluated objects, e.g. the searched section and layer. It may contain
    /// policy names and goes only into the technical log, never into <see cref="Diagnostic"/>.
    /// </summary>
    public string? Detail { get; }

    /// <summary>
    /// Creates a typed failure without accepting caller or exception content.
    /// </summary>
    public PositioningBlockFailure(
        PositioningBlockFailureCategory category,
        string originatingBlockKind)
        : this(category, originatingBlockKind, null)
    { }

    /// <summary>
    /// Creates a typed failure with an optional detail for the technical log. Never pass exception messages as detail.
    /// </summary>
    public PositioningBlockFailure(
        PositioningBlockFailureCategory category,
        string originatingBlockKind,
        string? detail)
    {
        if (string.IsNullOrWhiteSpace(originatingBlockKind))
        {
            throw new ArgumentException("An originating block kind is required.", nameof(originatingBlockKind));
        }
        Category = category;
        OriginatingBlockKind = originatingBlockKind;
        Diagnostic = DiagnosticFor(category);
        Detail = string.IsNullOrWhiteSpace(detail) ? null : detail;
    }

    /// <summary>
    /// Returns a category-specific diagnostic that never contains evaluated data.
    /// </summary>
    private static string DiagnosticFor(PositioningBlockFailureCategory category)
    {
        return category switch
        {
            PositioningBlockFailureCategory.InvalidRecipe => "The positioning recipe is invalid.",
            PositioningBlockFailureCategory.InvalidSnapshot => "The policy snapshot is invalid for this calculation.",
            PositioningBlockFailureCategory.ScopeNotFound => "The requested positioning scope was not found.",
            PositioningBlockFailureCategory.ScopeAmbiguous => "The requested positioning scope is ambiguous.",
            PositioningBlockFailureCategory.ScopeIndeterminate => "The requested positioning scope cannot be determined safely.",
            PositioningBlockFailureCategory.NoInsertionPoint => "No valid insertion point exists in the requested scope.",
            PositioningBlockFailureCategory.UnexpectedExecutionFailure => "The positioning block could not be evaluated.",
            _ => "The positioning block could not be evaluated."
        };
    }
}
