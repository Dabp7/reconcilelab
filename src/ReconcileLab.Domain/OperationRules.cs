using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReconcileLab.Domain;

public static class OperationRules
{
    public static readonly string[] Scenarios = ["accept", "accept_then_timeout", "delayed_lookup", "reject", "transient_error", "no_idempotency", "duplicate_callback"];
    public static readonly string[] Terminal = ["accepted", "rejected", "manual_review"];
    public static void Validate(long amountMinor, string currency, string reference)
    {
        if (amountMinor is < 1 or > 100_000_000) throw new ArgumentException("El importe debe ser entero entre 1 y 100000000 unidades mínimas.");
        if (currency is not ("GTQ" or "USD" or "MXN")) throw new ArgumentException("Moneda no admitida: GTQ, USD o MXN.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 100) throw new ArgumentException("Referencia requerida de hasta 100 caracteres.");
    }

    public static string Hash(long amountMinor, string currency, string reference, string scenario) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { amountMinor, currency, reference, scenario }))));
    public static bool CanTransition(string from, string to) => from == to || (from, to) switch
    {
        ("created", "submitting") => true,
        ("submitting", "uncertain" or "accepted" or "rejected" or "manual_review") => true,
        ("uncertain", "accepted" or "rejected" or "manual_review" or "submitting") => true,
        _ => false
    };
    public static long DiscountedMinor(long amountMinor, decimal discountPercent) => amountMinor < 0 || discountPercent is < 0 or > 100
        ? throw new ArgumentOutOfRangeException(nameof(discountPercent))
        : checked((long)decimal.Round(amountMinor * (1 - discountPercent / 100m), 0, MidpointRounding.AwayFromZero));
}
