using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rbs.Application.Common.ErrorLogging;

/// <summary>
/// The one place that keeps secrets out of the error log: passwords, PINs, OTPs, tokens, API keys, connection strings,
/// signing keys and card numbers are replaced with *** in every text column (messages, stack traces, query strings,
/// bodies), and the configured secret values themselves are masked wherever they appear.
/// </summary>
public sealed partial class SecretMasker(IEnumerable<string> knownSecrets, bool maskPersonalData = false)
{
    public const string Mask = "***";

    // longest first, so a secret that contains another is masked whole
    private readonly string[] _secrets = knownSecrets.Where(s => !string.IsNullOrWhiteSpace(s) && s.Length >= 6).Distinct()
        .OrderByDescending(s => s.Length).ToArray();

    private static readonly string[] SensitiveParts =
    [
        "password", "passwd", "pwd", "secret", "token", "apikey", "api_key", "api-key", "otp", "authorization", "cookie",
        "signingkey", "signing_key", "connectionstring", "connection_string", "cardnumber", "card_number", "cardno", "cvv", "cvc",
    ];

    private static readonly string[] PersonalNames =
        ["fullname", "customername", "buyername", "name", "phone", "mobile", "email", "to", "panno", "pan", "buyerpan", "address"];

    /// <summary>True for field names that hold a secret: passwordHash, newPin, refresh_token, X-Api-Key, cardNumber...</summary>
    public static bool IsSensitiveName(string name)
    {
        var lower = name.ToLowerInvariant();
        if (SensitiveParts.Any(lower.Contains)) return true;
        // "pin" only as its own word (pin, newPin, pin_code, PIN), never inside "mapping" or "shipping"
        if (lower == "pin") return true;
        if (name.Length > 3 && lower.EndsWith("pin") && (char.IsUpper(name[^3]) || name[^4] is '_' or '-')) return true;
        if (name.Length > 3 && lower.StartsWith("pin") && (char.IsUpper(name[3]) || name[3] is '_' or '-')) return true;
        return false;
    }

    private bool IsPersonalName(string name) => maskPersonalData && PersonalNames.Contains(name.ToLowerInvariant());

    [GeneratedRegex(@"(?<k>[A-Za-z_][\w\-.]*)(?<kq>[""']?)(?<sep>\s*[=:]\s*)(?<q>[""']?)(?<v>[^""'\s;&,}\]]*)")]
    private static partial Regex KeyValue();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]*")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?<![\d])(?:\d[ -]?){12,18}\d(?![\d])")]
    private static partial Regex CardLike();

    /// <summary>Masks secrets anywhere in free text: exception messages, stack traces, inner exceptions, user agents.</summary>
    public string? MaskText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var secret in _secrets) text = text.Replace(secret, Mask, StringComparison.Ordinal);
        text = Bearer().Replace(text, "Bearer " + Mask);
        text = Jwt().Replace(text, Mask);
        text = KeyValue().Replace(text, m => m.Groups["v"].Length > 0 && m.Groups["v"].Value != Mask && IsSensitiveName(m.Groups["k"].Value)
            ? m.Groups["k"].Value + m.Groups["kq"].Value + m.Groups["sep"].Value + m.Groups["q"].Value + Mask
            : m.Value);
        text = CardLike().Replace(text, m => Luhn(m.Value) ? Mask : m.Value);
        return text;
    }

    /// <summary>Masks a query string (with or without the leading ?): sensitive keys lose their value, other values are masked as text.</summary>
    public string? MaskQuery(string? query)
    {
        if (string.IsNullOrEmpty(query)) return query;
        var q = query.TrimStart('?');
        var parts = q.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            var at = pair.IndexOf('=');
            if (at < 0) return pair;
            var key = Uri.UnescapeDataString(pair[..at].Replace('+', ' '));
            return IsSensitiveName(key) || IsPersonalName(key) ? pair[..at] + "=" + Mask : pair[..at] + "=" + MaskText(pair[(at + 1)..]);
        });
        return string.Join('&', parts);
    }

    /// <summary>Masks a page address or URL: the path as text, the query string by key.</summary>
    public string? MaskUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        var at = url.IndexOf('?');
        return at < 0 ? MaskText(url) : MaskText(url[..at]) + "?" + MaskQuery(url[(at + 1)..]);
    }

    /// <summary>Masks a JSON body by field name (and secrets inside string values). Text that is not JSON is masked as text.</summary>
    public string? MaskJson(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return body;
        try
        {
            var node = JsonNode.Parse(body);
            if (node is null) return body;
            MaskNode(node);
            return node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException)
        {
            return MaskText(body);
        }
    }

    private void MaskNode(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (IsSensitiveName(key) || IsPersonalName(key)) obj[key] = Mask;
                    else if (value is JsonValue v && v.TryGetValue<string>(out var s)) obj[key] = MaskText(s);
                    else if (value is not null) MaskNode(value);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    if (array[i] is { } item)
                    {
                        if (item is JsonValue v && v.TryGetValue<string>(out var s)) array[i] = MaskText(s);
                        else MaskNode(item);
                    }
                break;
        }
    }

    /// <summary>The entry as it may be stored: every text masked and cut to its column's length.</summary>
    public ErrorEntry Sanitize(ErrorEntry e) => e with
    {
        CorrelationId = Cut(e.CorrelationId, 64),
        ErrorCode = Cut(MaskText(e.ErrorCode), 50),
        UserMessage = Cut(MaskText(e.UserMessage), 500),
        ErrorMessage = Cut(MaskText(e.ErrorMessage), 32_000) ?? "",
        ExceptionType = Cut(e.ExceptionType, 300),
        InnerException = Cut(MaskText(e.InnerException), 16_000),
        StackTrace = Cut(MaskText(e.StackTrace), 64_000),
        Module = Cut(e.Module, 50),
        ClassName = Cut(e.ClassName, 200),
        MethodName = Cut(e.MethodName, 200),
        PageUrl = Cut(MaskUrl(e.PageUrl), 500),
        HttpMethod = Cut(e.HttpMethod, 10),
        Endpoint = Cut(MaskText(e.Endpoint), 300),
        QueryParams = Cut(MaskQuery(e.QueryParams), 2000),
        RequestBody = Cut(MaskJson(e.RequestBody), 4096),
        UserRole = Cut(e.UserRole, 100),
        IpAddress = Cut(e.IpAddress, 45),
        UserAgent = Cut(MaskText(e.UserAgent), 500),
        Environment = Cut(e.Environment, 30) ?? "",
        AppVersion = Cut(e.AppVersion, 50),
    };

    public const string Truncated = "…[truncated]";

    public static string? Cut(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..(max - Truncated.Length)] + Truncated;

    private static bool Luhn(string candidate)
    {
        var digits = candidate.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1 && (d *= 2) > 9) d -= 9;
            sum += d;
        }
        return sum % 10 == 0;
    }
}
