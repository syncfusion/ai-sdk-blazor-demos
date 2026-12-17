using System.Globalization;
using System.Text.Json;
using Syncfusion.AI.Contract;
using static Blazor.SampleBrowser.Services.AiWorkflow.Money;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>The read-only tools: transactions, spending, comparison, recurring payments, statement, account summary and receive details.</summary>
public sealed class TransactionTools(Bank bank)
{
    private const int MaxTransactionLimit = 50, DefaultTransactionLimit = 20, MaxGroups = 12;
    private const string BadDate = "Use either a period or dates written as YYYY-MM-DD, with the start date not after the end date.";
    private const string BadAmountRange = "Amounts must be zero or more, and the smallest amount cannot be above the largest.";
    private const string BadLimit = "The limit must be from 1 to 50.";
    private const string BadPeriod = "Choose a named period such as last_month.";

    private static readonly Dictionary<string, (int Min, int Max)> CadenceDays = new() { ["weekly"] = (6, 8), ["biweekly"] = (13, 16), ["monthly"] = (27, 32) };
    private static readonly Dictionary<string, double> MonthlyFactor = new() { ["weekly"] = 52.0 / 12, ["biweekly"] = 26.0 / 12, ["monthly"] = 1 };

    private static string Fail(string code, string message) => Envelope.Failure(code, message);
    private static double Round2(double v) => Math.Round(v * 100, MidpointRounding.AwayFromZero) / 100;

    private static DateTime? ParseDate(string? text) =>
        text is not null && text.Length == 10 && DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>The first and last day of a named period, in the customer's calendar. Weeks run Monday to Sunday.</summary>
    private static (DateTime From, DateTime To) PeriodRange(string name, DateTime now)
    {
        var today = StartOfDay(now);
        var monday = AddDays(today, -(((int)today.DayOfWeek + 6) % 7));
        var firstOfMonth = new DateTime(today.Year, today.Month, 1);
        return name switch
        {
            "today" => (today, today),
            "yesterday" => (AddDays(today, -1), AddDays(today, -1)),
            "this_week" => (monday, today),
            "last_week" => (AddDays(monday, -7), AddDays(monday, -1)),
            "last_7_days" => (AddDays(today, -6), today),
            "last_30_days" => (AddDays(today, -29), today),
            "this_month" => (firstOfMonth, today),
            "last_month" => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1)),
            _ => (new DateTime(today.Year, 1, 1), today)
        };
    }

    /// <summary>The window to compare against: the month before for month periods (this month against the same days), else the same length just before.</summary>
    private static (DateTime From, DateTime To) PreviousRange(string name, DateTime now)
    {
        var cur = PeriodRange(name, now);
        var monthStart = new DateTime(cur.From.Year, cur.From.Month, 1);
        if (name == "last_month") return (monthStart.AddMonths(-1), monthStart.AddDays(-1));
        if (name == "this_month")
        {
            var from = monthStart.AddMonths(-1);
            var monthEnd = monthStart.AddDays(-1);
            var sameDays = AddDays(from, (int)Math.Round((cur.To - cur.From).TotalDays));
            return (from, sameDays < monthEnd ? sameDays : monthEnd);
        }
        var days = (int)Math.Round((cur.To - cur.From).TotalDays) + 1;
        return (AddDays(cur.From, -days), AddDays(cur.From, -1));
    }

    /// <summary>`period` or explicit dates (default: the last 30 days). Null when the dates are wrong or both are given.</summary>
    private (DateTime From, DateTime To)? RangeOf(Args a)
    {
        var today = StartOfDay(bank.Now);
        if (a.Has("period"))
            return a.Has("fromDate") || a.Has("toDate") || !ToolSchemas.Periods.Contains(a.Str("period")) ? null : PeriodRange(a.Str("period")!, bank.Now);
        var from = a.Has("fromDate") ? ParseDate(a.Str("fromDate")) : AddDays(today, -30);
        var to = a.Has("toDate") ? ParseDate(a.Str("toDate")) : today;
        return from is { } f && to is { } t && f <= t ? (f, t) : null;
    }

    /// <summary>Settled purchases only, so transfers, credits, refunds and pending items never inflate spending.</summary>
    private List<Transaction> Spent(DateTime from, DateTime to, string? category, string? merchant)
    {
        var end = AddDays(to, 1);
        return bank.Transactions.Where(t => t.Kind == "purchase" && t.Amount < 0 && t.Status != "Pending" && t.Timestamp >= from && t.Timestamp < end
            && (category is null || t.Category.Contains(category, StringComparison.OrdinalIgnoreCase))
            && (merchant is null || t.Merchant.Contains(merchant, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static Dictionary<string, object?> WithWhat(Dictionary<string, object?> result, Args a)
    {
        if (a.Blank("category") is { } c) result["category"] = c;
        if (a.Blank("merchant") is { } m) result["merchant"] = m;
        return result;
    }

    public string Search(string input)
    {
        bank.RefreshHistory();
        var a = Args.Parse(input);
        if (RangeOf(a) is not { } range) return Fail(ErrorCodes.InvalidInput, BadDate);
        var (from, to) = range;
        var limit = a.Num("limit") is { } l ? (int)l : DefaultTransactionLimit;
        if (limit < 1 || limit > MaxTransactionLimit) return Fail(ErrorCodes.InvalidInput, BadLimit);
        long? min = a.Num("minAmount") is { } mn ? ToCents(mn) ?? (long)Math.Round(mn * 100) : null;
        long? max = a.Num("maxAmount") is { } mx ? ToCents(mx) ?? (long)Math.Round(mx * 100) : null;
        if ((min ?? 0) < 0 || (max ?? 0) < 0 || (min is not null && max is not null && min > max)) return Fail(ErrorCodes.InvalidInput, BadAmountRange);
        var category = a.Blank("category"); var merchant = a.Blank("merchant");
        var kind = a.Str("kind") is "purchase" or "transfer" or "credit" or "refund" ? a.Str("kind") : null;
        var status = a.Str("status") == "settled" ? "Settled" : a.Str("status") == "pending" ? "Pending" : null;
        var end = AddDays(to, 1);
        var matches = bank.Transactions.Where(t =>
            t.Timestamp >= from && t.Timestamp < end && (kind is null || t.Kind == kind) && (status is null || t.Status == status)
            && (category is null || t.Category.Contains(category, StringComparison.OrdinalIgnoreCase))
            && (merchant is null || t.Merchant.Contains(merchant, StringComparison.OrdinalIgnoreCase))
            && (min is null || Math.Abs(t.Amount) >= min) && (max is null || Math.Abs(t.Amount) <= max)).ToList();
        var byAmount = a.Str("sortBy") == "amount";
        matches.Sort((x, y) =>
        {
            var c = byAmount ? Math.Abs(y.Amount).CompareTo(Math.Abs(x.Amount)) : 0;
            if (c == 0) c = y.Timestamp.CompareTo(x.Timestamp);
            return c != 0 ? c : string.CompareOrdinal(y.Id, x.Id);
        });
        var shown = matches.Take(limit).ToList();
        return Envelope.Success(new
        {
            fromDate = IsoDate(from), toDate = IsoDate(to), count = matches.Count,
            totalDebit = ToDollars(matches.Where(t => t.Amount < 0).Sum(t => t.Amount)),
            totalCredit = ToDollars(matches.Where(t => t.Amount >= 0).Sum(t => t.Amount)),
            truncated = matches.Count > shown.Count,
            items = shown.Select(t => new
            {
                id = t.Id, date = IsoDate(t.Timestamp), merchant = t.Merchant, category = t.Category, kind = t.Kind,
                amount = ToDollars(t.Amount), status = t.Status == "Pending" ? "pending" : "settled"
            })
        });
    }

    public string SpendingSummary(string input)
    {
        bank.RefreshHistory();
        var a = Args.Parse(input);
        if (RangeOf(a) is not { } range) return Fail(ErrorCodes.InvalidInput, BadDate);
        var (from, to) = range;
        var category = a.Blank("category"); var merchant = a.Blank("merchant");
        var groupBy = a.Str("groupBy") is "merchant" or "day" ? a.Str("groupBy")! : "category";
        var groups = new Dictionary<string, (string Key, long Amount, int Count)>();
        long total = 0; var count = 0;
        foreach (var t in Spent(from, to, category, merchant))
        {
            count++;
            var key = groupBy == "merchant" ? t.Merchant : groupBy == "day" ? IsoDate(t.Timestamp) : t.Category;
            var g = groups.TryGetValue(key.ToLowerInvariant(), out var found) ? found : (key, 0, 0);
            groups[key.ToLowerInvariant()] = (g.Key, g.Amount + t.Amount, g.Count + 1);
            total += t.Amount;
        }
        var ordered = groups.Values.OrderBy(g => g.Amount).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var keep = ordered.Count > MaxGroups ? MaxGroups - 1 : ordered.Count;
        var items = ordered.Take(keep).ToList();
        if (keep < ordered.Count)
        {
            var rest = ordered.Skip(keep).ToList();
            items.Add(("Other", rest.Sum(g => g.Amount), rest.Sum(g => g.Count)));
        }
        return Envelope.Success(WithWhat(new()
        {
            ["fromDate"] = IsoDate(from), ["toDate"] = IsoDate(to), ["groupBy"] = groupBy, ["currency"] = "USD", ["basis"] = "settled purchases",
            ["total"] = ToDollars(total), ["count"] = count,
            ["groups"] = items.Select(g => new { key = g.Key, amount = ToDollars(g.Amount), count = g.Count }).ToList()
        }, a));
    }

    public string CompareSpending(string input)
    {
        bank.RefreshHistory();
        var a = Args.Parse(input);
        var period = a.Str("period");
        if (period is null || !ToolSchemas.Periods.Contains(period)) return Fail(ErrorCodes.InvalidInput, BadPeriod);
        var category = a.Blank("category"); var merchant = a.Blank("merchant");
        object Window((DateTime From, DateTime To) r, out double spent)
        {
            var rows = Spent(r.From, r.To, category, merchant);
            spent = ToDollars(-rows.Sum(t => t.Amount));
            return new { fromDate = IsoDate(r.From), toDate = IsoDate(r.To), spent, count = rows.Count };
        }
        var current = Window(PeriodRange(period, bank.Now), out var currentSpent);
        var previous = Window(PreviousRange(period, bank.Now), out var previousSpent);
        var change = Round2(currentSpent - previousSpent);
        return Envelope.Success(WithWhat(new()
        {
            ["period"] = period, ["currency"] = "USD", ["basis"] = "settled purchases", ["current"] = current, ["previous"] = previous, ["change"] = change,
            ["changePercent"] = previousSpent > 0 ? Math.Round(change / previousSpent * 1000, MidpointRounding.AwayFromZero) / 10 : null,
            ["direction"] = change > 0 ? "up" : change < 0 ? "down" : "same"
        }, a));
    }

    public string ListRecurringPayments(string input)
    {
        bank.RefreshHistory();
        var a = Args.Parse(input);
        var merchant = a.Blank("merchant");
        var wanted = a.Str("cadence") is "weekly" or "biweekly" or "monthly" ? a.Str("cadence") : null;
        var items = new List<(string Merchant, string Category, string Cadence, int Charges, double Amount, string Last, string Next, double Monthly)>();
        foreach (var rows in Spent(new DateTime(1970, 1, 1), StartOfDay(bank.Now), null, merchant).GroupBy(t => t.Merchant.ToLowerInvariant()).Select(g => g.OrderBy(t => t.Timestamp).ToList()))
        {
            if (rows.Count < 3) continue;
            var gaps = rows.Skip(1).Select((t, i) => (int)Math.Round((StartOfDay(t.Timestamp) - StartOfDay(rows[i].Timestamp)).TotalDays)).OrderBy(g => g).ToList();
            var typical = gaps[gaps.Count / 2];
            var cadence = CadenceDays.FirstOrDefault(c => typical >= c.Value.Min && typical <= c.Value.Max).Key;
            // Every gap must be close to the typical one, or the charges are just frequent, not scheduled.
            if (cadence is null || gaps.Any(g => Math.Abs(g - typical) > 2) || (wanted is not null && cadence != wanted)) continue;
            var last = rows[^1];
            var amount = ToDollars(-last.Amount);
            items.Add((last.Merchant, last.Category, cadence, rows.Count, amount, IsoDate(last.Timestamp), IsoDate(AddDays(StartOfDay(last.Timestamp), typical)), Round2(amount * MonthlyFactor[cadence])));
        }
        var shown = items.OrderByDescending(i => i.Monthly).ThenBy(i => i.Merchant, StringComparer.OrdinalIgnoreCase).Take(MaxGroups).ToList();
        var result = new Dictionary<string, object?>
        {
            ["currency"] = "USD", ["basis"] = "settled purchases", ["count"] = shown.Count, ["estimatedMonthlyTotal"] = Round2(shown.Sum(i => i.Monthly))
        };
        if (wanted is not null) result["cadence"] = wanted;
        if (merchant is not null) result["merchant"] = merchant;
        result["items"] = shown.Select(i => new
        {
            merchant = i.Merchant, category = i.Category, cadence = i.Cadence, charges = i.Charges, amount = i.Amount,
            lastCharged = i.Last, nextExpected = i.Next, estimatedMonthly = i.Monthly
        }).ToList();
        return Envelope.Success(result);
    }

    public string GetStatement(string input)
    {
        bank.RefreshHistory();
        if (RangeOf(Args.Parse(input)) is not { } range) return Fail(ErrorCodes.InvalidInput, BadDate);
        var end = AddDays(range.To, 1);
        var inRange = bank.Transactions.Where(t => t.Timestamp >= range.From && t.Timestamp < end).ToList();
        var settled = inRange.Where(t => t.Status != "Pending").ToList();
        double Sum(IEnumerable<Transaction> rows) => ToDollars(rows.Sum(t => Math.Abs(t.Amount)));
        var moneyIn = settled.Where(t => t.Amount > 0).ToList();
        var purchases = settled.Where(t => t.Kind == "purchase" && t.Amount < 0).ToList();
        var transfers = settled.Where(t => t.Kind == "transfer" && t.Amount < 0).ToList();
        var pending = inRange.Where(t => t.Status == "Pending").ToList();
        var inTotal = Sum(moneyIn);
        var outTotal = Round2(Sum(purchases) + Sum(transfers));
        return Envelope.Success(new
        {
            fromDate = IsoDate(range.From), toDate = IsoDate(range.To), currency = "USD", basis = "settled activity",
            moneyIn = new { amount = inTotal, count = moneyIn.Count },
            purchases = new { amount = Sum(purchases), count = purchases.Count },
            transfersSent = new { amount = Sum(transfers), count = transfers.Count },
            moneyOut = outTotal, net = Round2(inTotal - outTotal),
            pending = new { count = pending.Count, amount = ToDollars(pending.Sum(t => t.Amount)) }
        });
    }

    public string GetAccountSummary()
    {
        var limit = bank.DailyLimit();
        var account = bank.Account;
        return Envelope.Success(new
        {
            holderName = account.HolderName, bankName = account.BankName, maskedNumber = Last4(ContactRules.StripSeparators(account.AccountNumber)),
            balance = ToDollars(account.Balance), balanceText = Format(account.Balance), currency = "USD",
            dailyLimit = new { limit = ToDollars(limit.Limit), usedToday = ToDollars(limit.UsedToday), remaining = ToDollars(limit.Remaining), resetsAt = IsoDate(limit.ResetsAt) }
        });
    }

    public string GetReceiveDetails() => Envelope.Success(new { maskedNumber = Last4(ContactRules.StripSeparators(bank.Account.AccountNumber)) });
}
