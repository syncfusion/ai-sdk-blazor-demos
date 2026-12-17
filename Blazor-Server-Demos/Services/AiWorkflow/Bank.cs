using static Blazor.SampleBrowser.Services.AiWorkflow.Money;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

public sealed record ContactChange(bool Ok, string? ErrorCode = null, string? Message = null, Contact? Contact = null);
public sealed record TransferCheck(bool Allowed, DailyLimitStatus Limit, string? ErrorCode = null, string? Message = null);
public sealed record TransferRequest(string? ContactId, string RecipientName, string RecipientAccount, long Amount, string? Note, string IdempotencyKey);
public sealed record TransferResult(bool Ok, long BalanceAfter, DailyLimitStatus Limit, string? ErrorCode = null, string? Message = null, string? TransactionId = null);

/// <summary>In-memory bank for one browser session. Nothing leaves the server's memory and no real funds move.</summary>
public sealed class Bank(Func<DateTime>? clock = null)
{
    private const int HistoryDays = 90;
    private const int ProcessingMs = 600;
    private readonly Func<DateTime> clock = clock ?? (() => DateTime.Now);
    private readonly object gate = new();
    private readonly Dictionary<string, Task<TransferResult>> transfers = [];
    private int nextTransaction = 100;
    private int nextContact;
    private string seedDay = "";
    private List<Transaction> seeded = [];

    private static readonly (string Merchant, string Category, long Amount, string Status)[] HistoryExamples =
    [
        ("Whole Foods Market", "Groceries", -8420, "Settled"), ("Uber Technologies", "Ride share", -2450, "Pending"),
        ("ACME Corp", "Payroll Direct Deposit", 345000, "Settled"), ("Coffee Roasters", "Coffee", -675, "Settled"),
        ("Michael S.", "Transfer from Michael S.", 12000, "Settled"), ("Netflix Digital", "Netflix Subscription", -1999, "Settled"),
        ("Shell Gasoline", "Fuel", -4500, "Settled")
    ];

    public Account Account { get; } = new();
    public List<Contact> Contacts { get; private set; } = [];
    /// <summary>Newest first.</summary>
    public List<Transaction> Transactions { get; } = [];
    public DateTime Now => clock();

    private void Init()
    {
        Contacts = SeedContacts(clock());
        nextContact = Contacts.Count + 1;
        RefreshHistory();
    }

    public static Bank Create(Func<DateTime>? clock = null)
    {
        var bank = new Bank(clock);
        bank.Init();
        return bank;
    }

    private static string ContactId(int n) => $"c-{n:000}";
    private static string TransactionId(int n) => $"t-{n:0000}";

    private static List<Contact> SeedContacts(DateTime now)
    {
        var longAgo = now.AddDays(-90);
        Contact C(int n, string name, string account, DateTime? added = null, string status = "ready") =>
            new(ContactId(n), name, account, status, added ?? longAgo);
        return
        [
            C(1, "Sarah Jenkins", "5521009087"), C(16, "Sarah Lee", "5521006632"),
            C(2, "David Chen", "5521003312", longAgo, "blocked"), C(3, "Emma Walker", "5521005541", longAgo, "bankUnavailable"),
            C(4, "Michael Stevens", "5521002046", now.AddHours(-2)), C(5, "Olivia Bennett", "5521001180", longAgo, "accountClosed"),
            C(6, "Liam Kowalski", "5521007721", longAgo, "verificationRequired"), C(7, "Sophia Rivera", "5521004093"),
            C(8, "Noah Patel", "5521005527", longAgo, "blocked"), C(9, "Ava Thompson", "5521008812", longAgo, "bankUnavailable"),
            C(10, "Ethan Hughes", "5521003305"), C(11, "Mia Lopez", "5521009940"),
            C(12, "Lucas M.", "5098 3371 6642 2718"), C(13, "Isabella D.", "3829 7714 0095 6603"),
            C(14, "James F.", "2210 9946 5583 7074"), C(15, "Charlotte G.", "8167 4402 3319 1259")
        ];
    }

    private static List<Transaction> SeedTransactions(DateTime now)
    {
        var today = StartOfDay(now);
        var list = new List<Transaction>();
        for (var daysAgo = 0; daysAgo < HistoryDays; daysAgo++)
        {
            var ex = HistoryExamples[daysAgo % HistoryExamples.Length];
            // A subscription charges monthly, not every week.
            if (ex.Category == "Netflix Subscription" && daysAgo / 7 % 4 != 0) continue;
            var ts = AddDays(today, -daysAgo);
            if (daysAgo > 0) ts = new DateTime(ts.Year, ts.Month, ts.Day, 9 + daysAgo % 8, daysAgo * 13 % 60, 0);
            list.Add(new(TransactionId(daysAgo + 1), ex.Amount < 0 ? "purchase" : "credit", ex.Merchant, ex.Category, ts, ex.Amount, ex.Status));
        }
        // An earlier transfer today, so the daily limit shows used and remaining amounts on first launch.
        var earlier = now.AddHours(-1);
        list.Add(new("t-0031", "transfer", "Ethan Hughes", "Transfer", earlier < today ? today : earlier, -250_000, "Settled", "c-010"));
        return list;
    }

    /// <summary>Rebuilds the seeded history when the day changes; recorded transfers stay.</summary>
    public void RefreshHistory()
    {
        lock (gate)
        {
            var now = clock();
            var day = StartOfDay(now).ToString("d");
            if (day == seedDay) return;
            seedDay = day;
            Transactions.RemoveAll(seeded.Contains);
            seeded = SeedTransactions(now);
            Transactions.AddRange(seeded);
            Transactions.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        }
    }

    public Contact? FindContact(string id) { lock (gate) return Contacts.FirstOrDefault(c => c.Id == id); }
    private Contact? FindByAccount(string account, string? exceptId = null) =>
        Contacts.FirstOrDefault(c => c.Id != exceptId && ContactRules.AccountsMatch(c.AccountNumber, account));

    private long UsedToday(string? forContact = null)
    {
        var start = StartOfDay(clock());
        return Transactions.Where(t => t.Kind == "transfer" && t.Timestamp >= start && (forContact is null || t.ContactId == forContact)).Sum(t => -t.Amount);
    }

    public DailyLimitStatus DailyLimit()
    {
        lock (gate)
        {
            var used = UsedToday();
            return new(TransferRules.DailyLimit, used, Math.Max(0, TransferRules.DailyLimit - used), AddDays(StartOfDay(clock()), 1));
        }
    }

    private RuleViolation? Evaluate(long amount, Contact? contact) =>
        TransferRules.Evaluate(amount, Account.Balance, UsedToday(), contact, contact is null ? 0 : UsedToday(contact.Id), clock());

    private static ContactChange Refuse(RuleViolation v) => new(false, v.ErrorCode, v.Message);

    public ContactChange AddContact(string name, string accountNumber)
    {
        var trimmed = name.Trim();
        var digits = ContactRules.StripSeparators(accountNumber.Trim());
        var invalid = ContactRules.ValidateName(trimmed) ?? ContactRules.ValidateAccount(digits);
        if (invalid is not null) return Refuse(invalid);
        lock (gate)
        {
            if (FindByAccount(digits) is not null) return Refuse(new(ErrorCodes.DuplicateAccount, ContactRules.DuplicateAccountMessage));
            var contact = new Contact(ContactId(nextContact++), trimmed, digits, "ready", clock());
            Contacts.Insert(0, contact);
            return new(true, Contact: contact);
        }
    }

    public ContactChange UpdateContact(string id, string? newName, string? newAccount)
    {
        lock (gate)
        {
            var index = Contacts.FindIndex(c => c.Id == id);
            if (index < 0) return Refuse(new(ErrorCodes.NotFound, ContactRules.NotFoundMessage));
            var existing = Contacts[index];
            if (newName is null && newAccount is null)
                return Refuse(new(ErrorCodes.InvalidInput, "Enter a new name or a new account number."));
            var name = existing.Name;
            if (newName is not null)
            {
                name = newName.Trim();
                if (ContactRules.ValidateName(name) is { } bad) return Refuse(bad);
            }
            var accountNumber = existing.AccountNumber;
            var accountChanged = false;
            if (newAccount is not null)
            {
                var digits = ContactRules.StripSeparators(newAccount.Trim());
                if (ContactRules.ValidateAccount(digits) is { } bad) return Refuse(bad);
                if (FindByAccount(digits, existing.Id) is not null) return Refuse(new(ErrorCodes.DuplicateAccount, ContactRules.DuplicateAccountMessage));
                accountChanged = !ContactRules.AccountsMatch(existing.AccountNumber, digits);
                if (accountChanged) accountNumber = digits;
            }
            if (!accountChanged && name == existing.Name) return new(true, Contact: existing);
            // Status and AddedAt carry over: the bank owns the status, and only an account change restarts cooling-off.
            var updated = existing with { Name = name, AccountNumber = accountNumber, AccountChangedAt = accountChanged ? clock() : existing.AccountChangedAt };
            Contacts[index] = updated;
            return new(true, Contact: updated);
        }
    }

    public ContactChange DeleteContact(string id)
    {
        lock (gate)
        {
            var index = Contacts.FindIndex(c => c.Id == id);
            if (index < 0) return Refuse(new(ErrorCodes.NotFound, ContactRules.NotFoundMessage));
            var removed = Contacts[index];
            Contacts.RemoveAt(index);
            // History keeps the transfers and their contactId.
            return new(true, Contact: removed);
        }
    }

    public TransferCheck CheckTransfer(string id, long amount)
    {
        lock (gate)
        {
            var limit = DailyLimit();
            var contact = Contacts.FirstOrDefault(c => c.Id == id);
            if (contact is null) return new(false, limit, ErrorCodes.NotFound, ContactRules.NotFoundMessage);
            return Evaluate(amount, contact) is { } v ? new(false, limit, v.ErrorCode, v.Message) : new(true, limit);
        }
    }

    /// <summary>The same key shares one task, so a second tap during processing cannot debit twice.</summary>
    public Task<TransferResult> Transfer(TransferRequest request, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (transfers.TryGetValue(request.IdempotencyKey, out var first)) return first;
            return transfers[request.IdempotencyKey] = ExecuteTransfer(request, cancellationToken);
        }
    }

    private async Task<TransferResult> ExecuteTransfer(TransferRequest req, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(ProcessingMs, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Nothing was debited, so a retry with the same key must be allowed to run.
            lock (gate) transfers.Remove(req.IdempotencyKey);
            throw;
        }
        // Everything below runs under one lock, so the rules and the debit see the same data.
        lock (gate)
        {
            var contact = req.ContactId is not null ? Contacts.FirstOrDefault(c => c.Id == req.ContactId) : FindByAccount(req.RecipientAccount);
            if (req.ContactId is not null && contact is null)
                return new(false, Account.Balance, DailyLimit(), ErrorCodes.NotFound, ContactRules.NotFoundMessage);
            if (Evaluate(req.Amount, contact) is { } violation)
                return new(false, Account.Balance, DailyLimit(), violation.ErrorCode, violation.Message);
            var id = TransactionId(nextTransaction++);
            Account.Balance -= req.Amount;
            var note = req.Note?.Trim();
            Transactions.Insert(0, new(id, "transfer", req.RecipientName.Trim(), string.IsNullOrEmpty(note) ? "Transfer" : note, clock(), -req.Amount, "Settled", contact?.Id, req.IdempotencyKey));
            return new(true, Account.Balance, DailyLimit(), TransactionId: id);
        }
    }
}
