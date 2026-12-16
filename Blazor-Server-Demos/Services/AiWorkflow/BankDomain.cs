using System.Globalization;
using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>A saved recipient. The bank owns <see cref="Status"/>: neither the customer nor the assistant can change it.</summary>
public sealed record Contact(string Id, string Name, string AccountNumber, string Status, DateTime AddedAt, DateTime? AccountChangedAt = null);

public sealed class Account
{
    public string HolderName { get; init; } = "Alex Morgan";
    public string AccountNumber { get; init; } = "4582991038217740";
    public string BankName { get; init; } = "Syncfusion Bank";
    public string RoutingNumber { get; init; } = "021000089";
    public string Ifsc { get; init; } = "ANC0098241";
    public string AccountType { get; init; } = "Personal Checking";
    /// <summary>Money is held in integer cents everywhere, so totals never meet floating-point rounding.</summary>
    public long Balance { get; set; } = 7_265_000;
}

/// <summary>`Kind` is purchase, transfer, credit or refund; amounts are signed (debits are negative).</summary>
public sealed record Transaction(string Id, string Kind, string Merchant, string Category, DateTime Timestamp, long Amount, string Status,
    string? ContactId = null, string? IdempotencyKey = null);

public sealed record DailyLimitStatus(long Limit, long UsedToday, long Remaining, DateTime ResetsAt);

public sealed record RuleViolation(string ErrorCode, string Message);

public static class Money
{
    public static readonly Dictionary<string, string> StatusText = new()
    {
        ["ready"] = "Ready", ["blocked"] = "Blocked", ["bankUnavailable"] = "Bank unavailable",
        ["accountClosed"] = "Account closed", ["verificationRequired"] = "Verification required"
    };

    /// <summary>`**** 7740`: only the last four characters are ever shown.</summary>
    public static string Last4(string accountNumber) => $"**** {(accountNumber.Length > 4 ? accountNumber[^4..] : accountNumber)}";

    public static string LastFourDigits(string accountNumber)
    {
        var digits = new string(accountNumber.Where(char.IsAsciiDigit).ToArray());
        return digits.Length > 4 ? digits[^4..] : digits;
    }

    /// <summary>`$1,234.50`, `-$5.00`, or `+$5.00` when `signed`.</summary>
    public static string Format(long cents, bool signed = false)
    {
        var text = "$" + (Math.Abs(cents) / 100m).ToString("N2", CultureInfo.InvariantCulture);
        return cents < 0 ? $"-{text}" : signed ? $"+{text}" : text;
    }

    /// <summary>Dollars from a model or a form to cents. Null when the value has more than two decimals or is not a number.</summary>
    public static long? ToCents(double dollars)
    {
        if (!double.IsFinite(dollars)) return null;
        var cents = Math.Round(dollars * 100, MidpointRounding.AwayFromZero);
        return Math.Abs(cents - dollars * 100) < 1e-6 ? (long)cents : null;
    }

    /// <summary>Cents to a JSON number with two decimals of precision, for tool results.</summary>
    public static double ToDollars(long cents) => cents / 100.0;

    public static string IsoDate(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateTime StartOfDay(DateTime d) => d.Date;
    public static DateTime AddDays(DateTime d, int days) => new DateTime(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Kind).AddDays(days);
}

public static class ErrorCodes
{
    public const string AmountInvalid = "amount_invalid", DailyLimitExceeded = "daily_limit_exceeded", InsufficientFunds = "insufficient_funds",
        RecipientBlocked = "recipient_blocked", RecipientBankUnavailable = "recipient_bank_unavailable", RecipientAccountClosed = "recipient_account_closed",
        RecipientVerificationRequired = "recipient_verification_required", CoolingOffLimit = "cooling_off_limit", InvalidInput = "invalid_input",
        DuplicateAccount = "duplicate_account", NotFound = "not_found", ContactNotResolved = "contact_not_resolved",
        SecureInputMissing = "secure_input_missing", DeniedByCustomer = "denied_by_customer", ReviewExpired = "review_expired", TransferFailed = "transfer_failed";
}

public static class ContactRules
{
    public const int MinName = 2, MaxName = 80, MinAccount = 6, MaxAccount = 19;
    public const string InvalidNameMessage = "Enter a name of 2 to 80 characters using letters, spaces, periods, apostrophes or hyphens.";
    public const string InvalidAccountMessage = "Enter an account number of 6 to 19 digits.";
    public const string DuplicateAccountMessage = "This account number is already saved as a contact.";
    public const string NotFoundMessage = "That contact could not be found.";

    private static readonly Regex Separator = new(@"[\s\-()]", RegexOptions.Compiled);
    private static readonly Regex NameChars = new(@"^[\p{L} .'-]+$", RegexOptions.Compiled);

    public static string StripSeparators(string value) => Separator.Replace(value, "");

    /// <summary>Same number, ignoring spaces, hyphens and brackets.</summary>
    public static bool AccountsMatch(string a, string b) =>
        string.Equals(StripSeparators(a), StripSeparators(b), StringComparison.OrdinalIgnoreCase);

    public static bool IsValidName(string name) => name.Length is >= MinName and <= MaxName && NameChars.IsMatch(name);
    public static bool IsValidAccount(string digits) => digits.Length is >= MinAccount and <= MaxAccount && digits.All(char.IsAsciiDigit);

    public static RuleViolation? ValidateName(string name) => IsValidName(name) ? null : new(ErrorCodes.InvalidInput, InvalidNameMessage);
    public static RuleViolation? ValidateAccount(string digits) => IsValidAccount(digits) ? null : new(ErrorCodes.InvalidInput, InvalidAccountMessage);
}

public static class TransferRules
{
    public const long MinAmount = 1, MaxAmount = 1_000_000, DailyLimit = 1_000_000, CoolingOffDailyLimit = 100_000;
    public static readonly TimeSpan CoolingOff = TimeSpan.FromHours(24);

    public static readonly string AmountInvalidMessage =
        $"Enter an amount from {Money.Format(MinAmount)} to {Money.Format(MaxAmount)} with at most 2 decimal places.";

    public static bool IsValidAmount(long amount) => amount is >= MinAmount and <= MaxAmount;

    /// <summary>A contact can receive only the cooling-off limit for 24 hours after it was added or its account changed.</summary>
    public static bool IsCoolingOff(Contact contact, DateTime now)
    {
        var since = contact.AccountChangedAt is { } changed && changed > contact.AddedAt ? changed : contact.AddedAt;
        return now < since + CoolingOff;
    }

    private static readonly Dictionary<string, RuleViolation> StatusViolations = new()
    {
        ["blocked"] = new(ErrorCodes.RecipientBlocked, "This recipient is blocked. No money was sent."),
        ["bankUnavailable"] = new(ErrorCodes.RecipientBankUnavailable, "The recipient’s bank is temporarily unavailable. Try again later."),
        ["accountClosed"] = new(ErrorCodes.RecipientAccountClosed, "The recipient’s account is closed. Ask for updated bank details."),
        ["verificationRequired"] = new(ErrorCodes.RecipientVerificationRequired, "Verify this recipient’s bank details before sending money.")
    };

    /// <summary>Checked in this order: amount, daily limit, balance, recipient status, cooling-off.</summary>
    public static RuleViolation? Evaluate(long amount, long balance, long usedToday, Contact? recipient, long recipientUsedToday, DateTime now)
    {
        if (!IsValidAmount(amount)) return new(ErrorCodes.AmountInvalid, AmountInvalidMessage);
        var remainingToday = Math.Max(0, DailyLimit - usedToday);
        if (amount > remainingToday)
            return new(ErrorCodes.DailyLimitExceeded,
                $"This transfer would go over your {Money.Format(DailyLimit)} daily limit. You can send up to {Money.Format(remainingToday)} more today.");
        if (amount > balance)
            return new(ErrorCodes.InsufficientFunds, $"Amount exceeds your available balance of {Money.Format(balance)}.");
        if (recipient is null) return null;
        if (StatusViolations.TryGetValue(recipient.Status, out var status)) return status;
        if (IsCoolingOff(recipient, now))
        {
            var remaining = Math.Max(0, CoolingOffDailyLimit - recipientUsedToday);
            if (amount > remaining)
                return new(ErrorCodes.CoolingOffLimit,
                    $"{recipient.Name} is a new or recently changed contact, so you can send up to {Money.Format(CoolingOffDailyLimit)} a day to them for the first 24 hours. You can send up to {Money.Format(remaining)} more today.");
        }
        return null;
    }
}
