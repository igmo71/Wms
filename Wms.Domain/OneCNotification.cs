namespace Wms.Domain;

public enum OneCNotificationFailure { Temporary, Busy, NotFound, Invalid }

public sealed class OneCNotification
{
    public const string Receiving = "Document_ПриходныйОрдерНаТовары";
    public const string Shipping = "Document_РасходныйОрдерНаТовары";
    public const int ResourceLimit = 100;

    private OneCNotification() { }

    public OneCNotification(string resource, Guid refKey, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(resource) || resource.Length > ResourceLimit || refKey == Guid.Empty)
            throw new ArgumentException("Укажите ресурс и ключ объекта 1С.");
        Resource = resource;
        RefKey = refKey;
        FirstPendingAtUtc = now;
        Receive(now);
    }

    public string Resource { get; private set; } = null!;
    public Guid RefKey { get; private set; }
    public DateTimeOffset FirstPendingAtUtc { get; private set; }
    public DateTimeOffset LastReceivedAtUtc { get; private set; }
    public DateTimeOffset? AvailableAtUtc { get; private set; }
    public Guid? ClaimId { get; private set; }
    public bool ReceivedDuringClaim { get; private set; }
    public int FailedAttempts { get; private set; }
    public OneCNotificationFailure? Failure { get; private set; }
    public DateTimeOffset? LastErrorAtUtc { get; private set; }

    private DateTimeOffset EarliestRead => Resource is Receiving or Shipping
        ? LastReceivedAtUtc.AddSeconds(3) : LastReceivedAtUtc;

    public void Receive(DateTimeOffset now)
    {
        LastReceivedAtUtc = now < LastReceivedAtUtc ? LastReceivedAtUtc : now;
        AvailableAtUtc = EarliestRead;
        ReceivedDuringClaim = ClaimId.HasValue;
        ClearFailure();
    }

    // Only the exclusive SQL worker session can replace an interrupted claim.
    public Guid Claim(DateTimeOffset now)
    {
        if (AvailableAtUtc is null || AvailableAtUtc > now)
            throw new InvalidOperationException("Событие ещё не готово.");
        ReceivedDuringClaim = false;
        ClaimId = Guid.NewGuid();
        return ClaimId.Value;
    }

    public bool FinishAttemptAndShouldRemove(Guid claim, DateTimeOffset now, OneCNotificationFailure? failure)
    {
        if (ClaimId != claim) return false;
        ClaimId = null;
        if (ReceivedDuringClaim)
        {
            ReceivedDuringClaim = false;
            return false;
        }
        if (failure is null) return true;
        Failure = failure;
        LastErrorAtUtc = now;
        FailedAttempts++;
        AvailableAtUtc = failure == OneCNotificationFailure.Invalid ? null
            : now.AddSeconds(FailedAttempts switch { 1 => 5, 2 => 15, 3 => 30, 4 => 60, _ => 300 });
        return false;
    }

    public bool Retry(DateTimeOffset now)
    {
        if (ClaimId.HasValue || Failure is null) return false;
        AvailableAtUtc = now < EarliestRead ? EarliestRead : now;
        ClearFailure();
        return true;
    }

    private void ClearFailure()
    {
        Failure = null;
        LastErrorAtUtc = null;
        FailedAttempts = 0;
    }
}
