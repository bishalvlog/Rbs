using Microsoft.Extensions.Configuration;
using Rbs.Application.Abstractions;

namespace Rbs.Infrastructure.Services;

/// <summary>UTC clock with conversion to the outlet's local time (Nepal Time, UTC+05:45, by default).</summary>
public sealed class SystemClock(IConfiguration config, TimeProvider time) : IClock
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(config["Rbs:TimeZone"] ?? "Asia/Kathmandu");

    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    public DateTime ToUtc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _zone);

    public DateOnly Today => DateOnly.FromDateTime(ToLocal(UtcNow));
}
