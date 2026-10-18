namespace PredictionMarket.Domain.Branding;

/// <summary>
/// Which part of the shared catalog a white label shows. Two independent switches decide it: the platform allows a
/// category or event for the white label, and the white label itself enables it within what is allowed. A missing
/// row means both are on, so new categories and newly automated events appear without provisioning a row.
/// <para>
/// Visibility is presentation only. Hiding never cancels an order, blocks a SELL of owned inventory or changes
/// settlement; it removes the item from the white label's catalog and rejects new BUY orders of its clients.
/// </para>
/// </summary>
public abstract class WhiteLabelCatalogAccess
{
    public Guid WhiteLabelId { get; protected set; }
    public bool AllowedByPlatform { get; protected set; } = true;
    public bool EnabledByTenant { get; protected set; } = true;
    public DateTimeOffset UpdatedAt { get; protected set; }

    public bool IsVisible => AllowedByPlatform && EnabledByTenant;

    public void SetAllowedByPlatform(bool allowed, DateTimeOffset now) { AllowedByPlatform = allowed; UpdatedAt = now; }
    public void SetEnabledByTenant(bool enabled, DateTimeOffset now) { EnabledByTenant = enabled; UpdatedAt = now; }
}

public sealed class WhiteLabelCategoryAccess : WhiteLabelCatalogAccess
{
    private WhiteLabelCategoryAccess() { }

    public Guid CategoryId { get; private set; }

    public static WhiteLabelCategoryAccess Create(Guid whiteLabelId, Guid categoryId, DateTimeOffset now) =>
        new() { WhiteLabelId = whiteLabelId, CategoryId = categoryId, UpdatedAt = now };
}

public sealed class WhiteLabelEventAccess : WhiteLabelCatalogAccess
{
    private WhiteLabelEventAccess() { }

    public Guid EventId { get; private set; }

    public static WhiteLabelEventAccess Create(Guid whiteLabelId, Guid eventId, DateTimeOffset now) =>
        new() { WhiteLabelId = whiteLabelId, EventId = eventId, UpdatedAt = now };
}
