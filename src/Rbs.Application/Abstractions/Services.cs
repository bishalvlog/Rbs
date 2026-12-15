using Rbs.Domain.Entities;

namespace Rbs.Application.Abstractions;

/// <summary>The signed-in user for the current request.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    int UserId { get; }
    /// <summary>The outlet this request works on (user's outlet, or X-Outlet-Id for users with outlet.switch).</summary>
    int OutletId { get; }
    string? IpAddress { get; }
    /// <summary>Manager whose PIN override authorised this request (FR-AUTH-05).</summary>
    int? ApprovedByUserId { get; set; }
    /// <summary>Raw X-Override-Token header value, if the client sent one.</summary>
    string? OverrideToken { get; }
}

public interface IClock
{
    DateTime UtcNow { get; }
    /// <summary>Converts a UTC instant to outlet local time (Nepal Time by default).</summary>
    DateTime ToLocal(DateTime utc);
    DateTime ToUtc(DateTime local);
    DateOnly Today { get; }
}

/// <summary>Gap-free document numbers (gap C2). Must be called inside the transaction that saves the document.</summary>
public interface ISequenceService
{
    Task<int> NextAsync(int outletId, string sequenceKey, string period, CancellationToken ct);

    /// <summary>Reserves <paramref name="count"/> consecutive numbers in one round trip and returns the first of them.</summary>
    Task<int> NextBlockAsync(int outletId, string sequenceKey, string period, int count, CancellationToken ct);
}

public interface IPasswordService
{
    string Hash(User user, string secret);
    bool Verify(User user, string hash, string secret);
}

public sealed record IssuedTokens(string AccessToken, DateTime AccessTokenExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt);

public interface ITokenService
{
    (string Token, DateTime ExpiresAt) CreateAccessToken(User user);
    string CreateRandomToken();
    string HashToken(string token);
    TimeSpan RefreshTokenLifetime { get; }
}

/// <summary>Real-time pushes (SignalR hubs /hubs/kitchen and /hubs/tables).</summary>
public interface IRealtimeNotifier
{
    Task KotCreated(int outletId, string stationCode, object kot);
    Task KotStatusChanged(int outletId, string stationCode, object kot);
    Task KotCancelled(int outletId, string stationCode, object kot);
    Task TableStatusChanged(int outletId, object table);
    Task MenuItemAvailabilityChanged(int outletId, object payload);
    Task LowStock(int outletId, object payload);
}

public sealed record RenderedFile(byte[] Content, string ContentType, string FileName);

public interface IDocumentRenderer
{
    RenderedFile InvoicePdf(Features.Bills.InvoiceDto invoice);
    RenderedFile InvoiceEscPos(Features.Bills.InvoiceDto invoice);
    RenderedFile ReportPdf(Features.Reports.ReportResult report);
    RenderedFile ReportExcel(Features.Reports.ReportResult report);
}

public interface IEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(string to, string subject, string body, RenderedFile? attachment, CancellationToken ct);
}

public interface ISmsSender
{
    bool IsConfigured { get; }
    Task SendAsync(string phone, string message, CancellationToken ct);
}

/// <summary>Queues a KOT for its station's network printer; jobs are retried so a short outage does not lose them (NFR-AVL-03).</summary>
public interface IKotPrintQueue
{
    void Enqueue(int kotId);
}

/// <summary>Signed, expiring links to a bill PDF for the SMS channel (FR-BIL-08).</summary>
public interface IBillLinkService
{
    string CreateLink(int billId);
    int? ReadToken(string token);
}
