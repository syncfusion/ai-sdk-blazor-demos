using Syncfusion.AI.Contract;
using static Blazor.SampleBrowser.Services.AiWorkflow.Money;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>What the banking tools need besides the model's arguments: the bank, the contact ledger, the secure vault and the run context.</summary>
public sealed record ToolDeps(Bank Bank, ContactLedger Ledger, SecureInputVault Vault, RunContextSlot Context);

/// <summary>The thirteen banking tools. Every handler returns the `{ok, data, error}` envelope and never throws.</summary>
public static class BankingTools
{
    private const int MaxContacts = 20, MaxNote = 60;
    private const string NoMatch = "No saved contact matches.";
    private const string NotApproved = "The customer has not approved this transfer.";
    private const string NotResolved = "Confirm the contact first: use a contactId from a unique find_contact match, or call select_contact.";
    private const string SecureMissing = "The customer did not enter the account number on the review card.";
    private const string NoChange = "Give a new name or set changeAccount to true.";
    private const string NoChoice = "The customer has not chosen a contact on the card.";
    private const string BadChoice = "The chosen contact is not one of the candidates, or no longer exists.";
    private const string TransferFailed = "The transfer could not be completed. No money was sent.";
    private const string ChangeFailed = "The contact could not be changed.";

    /// <summary>Each call returns the tools by name; an agent picks the ones it may use.</summary>
    public static Dictionary<string, RunnerTool> Create(ToolDeps deps)
    {
        var (bank, ledger, vault, context) = deps;
        var reads = new TransactionTools(bank);
        var tools = new List<RunnerTool>();

        void Add(string name, string description, string schema, Func<string, CancellationToken, Task<string>> handler,
            ToolKind kind = ToolKind.General, string mutability = "ReadOnly", bool approval = false,
            ToolReversibilityKind? reversibility = null, string? compensating = null) =>
            tools.Add(new RunnerTool(new ToolDeclaration(name, description, schema, approval, kind, Mutability: mutability,
                Reversibility: reversibility, CompensatingToolName: compensating), handler));
        void Read(string name, string description, string schema, Func<string, string> run, ToolKind kind = ToolKind.KnowledgeRetrieval) =>
            Add(name, description, schema, (input, _) => Task.FromResult(run(input)), kind);

        Read(ToolNames.SearchTransactions,
            "Search the customer's transaction history by date, category, merchant, kind or amount. Newest first; totals cover every match.",
            ToolSchemas.SearchTransactions(), reads.Search);
        Read(ToolNames.SpendingSummary,
            "Total the customer's settled purchases over a period, grouped by category, merchant or day. Pass category or merchant to count only that, for example only Coffee. Transfers, credits and pending items are not counted.",
            ToolSchemas.SpendingSummary(), reads.SpendingSummary);
        Read(ToolNames.CompareSpending,
            "Compare what the customer spent in a period with the period before it (this_month is compared with the same days of last month). Pass category or merchant to compare only that. Use it when the customer asks if spending went up or down.",
            ToolSchemas.CompareSpending(), reads.CompareSpending);
        Read(ToolNames.ListRecurringPayments,
            "List payments that repeat on a steady schedule (subscriptions, regular bills, weekly shops), found in the settled purchase history: at least three charges at an even interval. Shows how often, the last amount, the next expected date and the estimated cost per month.",
            ToolSchemas.ListRecurringPayments(), reads.ListRecurringPayments);
        Read(ToolNames.GetStatement,
            "Summarise the customer's account activity over a period like a statement: money in, purchases, transfers sent, net change and pending items. Use it for questions about income, money in or out, or a statement.",
            ToolSchemas.GetStatement(), reads.GetStatement);

        bool Confirmed(string? contactId) =>
            context.Current is { } ctx && contactId is not null && ledger.IsConfirmed(ctx.ConversationId, contactId);
        string? TakeAccount(string? reference) =>
            reference is not null && reference.StartsWith(Reviews.AccountRefPrefix, StringComparison.Ordinal) ? vault.Take(reference) : null;
        static string CoolingOffEnds(DateTime since) => IsoDate(since + TransferRules.CoolingOff);

        Read(ToolNames.FindContact,
            "Find saved contacts by full or partial name. Call this before send_money, update_contact or delete_contact. If uniqueMatch is false and several contacts match, call select_contact.",
            ToolSchemas.FindContact(), input =>
            {
                var a = Args.Parse(input);
                var words = (a.Str("name") ?? "").Split(' ').Select(w => w.Trim()).Where(w => w.Length > 0).ToArray();
                var statusFilter = a.Str("status") is { } s && s != "any" ? s : null;
                List<Contact> byName;
                lock (bank.Contacts) byName = bank.Contacts.Where(c => words.Length == 0 || MatchesAllWords(c.Name, words)).ToList();
                var matches = byName.Where(c => statusFilter is null || c.Status == statusFilter)
                    .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
                if (matches.Count == 0) return Envelope.Failure(ErrorCodes.NotFound, NoMatch);
                // Unique means the name alone points to one contact: a status filter must not hide a second contact of the same name.
                var uniqueMatch = words.Length > 0 && byName.Count == 1;
                if (uniqueMatch && context.Current is { } ctx) ledger.Confirm(ctx.ConversationId, matches[0].Id);
                var now = bank.Now;
                return Envelope.Success(new
                {
                    truncated = matches.Count > MaxContacts, uniqueMatch,
                    matches = matches.Take(MaxContacts).Select(c => new
                    {
                        contactId = c.Id, name = c.Name, accountLast4 = LastFourDigits(c.AccountNumber), status = c.Status,
                        canReceive = c.Status == "ready", coolingOff = TransferRules.IsCoolingOff(c, now)
                    })
                });
            });

        Add(ToolNames.SelectContact,
            "Ask the customer to choose between two or more contacts that matched a name. The customer picks on a card in the app; leave selectedContactId empty.",
            ToolSchemas.SelectContact(), (input, _) =>
            {
                // The customer's choice arrives in selectedContactId through the approval's edited arguments.
                var a = Args.Parse(input);
                if (a.Blank("selectedContactId") is not { } chosen) return Task.FromResult(Envelope.Failure(ErrorCodes.InvalidInput, NoChoice));
                var contact = a.Strings("candidateIds").Contains(chosen) ? bank.FindContact(chosen) : null;
                if (contact is null) return Task.FromResult(Envelope.Failure(ErrorCodes.InvalidInput, BadChoice));
                if (context.Current is { } ctx) ledger.Confirm(ctx.ConversationId, contact.Id);
                // Some models read a bare contact as another lookup and ask again; say that the choice is final.
                return Task.FromResult(Envelope.Success(new
                {
                    contactId = contact.Id, name = contact.Name, accountLast4 = LastFourDigits(contact.AccountNumber), status = contact.Status,
                    chosenByCustomer = true,
                    next = "The customer chose this contact. Continue the original request with this contactId and do not call select_contact again."
                }));
            }, ToolKind.ControlAction, "ReadOnly", true);

        Add(ToolNames.SendMoney,
            "Send money to a saved contact. Use a contactId from a unique find_contact match or from select_contact. The customer reviews and confirms in the app.",
            ToolSchemas.SendMoney(), async (input, ct) =>
            {
                var a = Args.Parse(input);
                var ctx = context.Current;
                if (ctx is null || !Confirmed(a.Str("contactId"))) return Envelope.Failure(ErrorCodes.ContactNotResolved, NotResolved);
                if (a.Str("note") is { Length: > MaxNote }) return Envelope.Failure(ErrorCodes.InvalidInput, $"The note can be at most {MaxNote} characters.");
                // A transfer runs only when the run resumes after the customer approved this tool call.
                if (ctx.ApprovedToolCallId is null) return Envelope.Failure(ErrorCodes.DeniedByCustomer, NotApproved);
                var amount = ToCents(a.Num("amount") ?? double.NaN);
                // Everything is checked again now: the contact, the balance or the limits may have changed while the card was open.
                var contact = bank.FindContact(a.Str("contactId")!);
                if (contact is null) return Envelope.Failure(ErrorCodes.NotFound, ContactRules.NotFoundMessage);
                if (amount is null) return Envelope.Failure(ErrorCodes.AmountInvalid, "Enter an amount with at most 2 decimal places.");
                var check = bank.CheckTransfer(contact.Id, amount.Value);
                if (!check.Allowed) return Envelope.Failure(check.ErrorCode ?? ErrorCodes.TransferFailed, check.Message ?? TransferFailed);
                // The same run and tool call always make the same key, so a retried call never debits twice.
                var result = await bank.Transfer(new(contact.Id, contact.Name, contact.AccountNumber, amount.Value, a.Str("note"), $"{ctx.RunId}:{ctx.ApprovedToolCallId}"), ct);
                if (!result.Ok || result.TransactionId is null) return Envelope.Failure(result.ErrorCode ?? ErrorCodes.TransferFailed, result.Message ?? TransferFailed);
                return Envelope.Success(new
                {
                    status = "sent", transactionId = result.TransactionId, amount = ToDollars(amount.Value), recipientName = contact.Name,
                    accountLast4 = LastFourDigits(contact.AccountNumber), balanceAfter = ToDollars(result.BalanceAfter),
                    // The model repeats these text values; a bare 72600 has been read as cents and written as "$726.00".
                    amountText = Format(amount.Value), balanceAfterText = Format(result.BalanceAfter),
                    dailyLimit = new { limit = ToDollars(result.Limit.Limit), usedToday = ToDollars(result.Limit.UsedToday), remaining = ToDollars(result.Limit.Remaining) }
                });
            }, ToolKind.General, "DataMutation", true, ToolReversibilityKind.IrreversibleExternal);

        Add(ToolNames.AddContact,
            "Save a new contact. Give only the name; the customer types the account number twice on the review card and confirms.",
            ToolSchemas.AddContact(), (input, _) =>
            {
                var a = Args.Parse(input);
                if (TakeAccount(a.Str("accountRef")) is not { } account) return Task.FromResult(Envelope.Failure(ErrorCodes.SecureInputMissing, SecureMissing));
                var change = bank.AddContact(a.Str("name") ?? "", account);
                if (!change.Ok || change.Contact is not { } contact)
                    return Task.FromResult(Envelope.Failure(change.ErrorCode ?? ErrorCodes.InvalidInput, change.Message ?? ChangeFailed));
                // A new contact counts as confirmed, so "send her $20" right after adding her works without a second lookup.
                if (context.Current is { } ctx) ledger.Confirm(ctx.ConversationId, contact.Id);
                return Task.FromResult(Envelope.Success(new
                {
                    contactId = contact.Id, name = contact.Name, accountLast4 = LastFourDigits(contact.AccountNumber), coolingOffUntil = CoolingOffEnds(contact.AddedAt)
                }));
            }, ToolKind.General, "DataMutation", true, ToolReversibilityKind.Compensatable, ToolNames.DeleteContact);

        Add(ToolNames.UpdateContact,
            "Rename a saved contact or change its account number. Use a contactId from a unique find_contact match or from select_contact. Set changeAccount to true to change the number; the customer types it on the review card.",
            ToolSchemas.UpdateContact(), (input, _) =>
            {
                var a = Args.Parse(input);
                if (!Confirmed(a.Str("contactId"))) return Task.FromResult(Envelope.Failure(ErrorCodes.ContactNotResolved, NotResolved));
                var changeAccount = a.Bool("changeAccount") == true;
                var newName = a.Str("newName");
                if (!changeAccount && newName is null) return Task.FromResult(Envelope.Failure(ErrorCodes.InvalidInput, NoChange));
                string? account = null;
                if (changeAccount && (account = TakeAccount(a.Str("accountRef"))) is null)
                    return Task.FromResult(Envelope.Failure(ErrorCodes.SecureInputMissing, SecureMissing));
                var before = bank.FindContact(a.Str("contactId")!);
                var change = bank.UpdateContact(a.Str("contactId")!, newName, account);
                if (!change.Ok || change.Contact is not { } contact)
                    return Task.FromResult(Envelope.Failure(change.ErrorCode ?? ErrorCodes.InvalidInput, change.Message ?? ChangeFailed));
                // Typing the same number again is not a change and does not restart cooling-off.
                var since = contact.AccountChangedAt;
                var accountChanged = since is not null && since != before?.AccountChangedAt;
                var data = new Dictionary<string, object?>
                {
                    ["contactId"] = contact.Id, ["name"] = contact.Name, ["accountLast4"] = LastFourDigits(contact.AccountNumber), ["accountChanged"] = accountChanged
                };
                if (accountChanged && since is { } at) data["coolingOffUntil"] = CoolingOffEnds(at);
                return Task.FromResult(Envelope.Success(data));
            }, ToolKind.General, "DataMutation", true, ToolReversibilityKind.IrreversibleExternal);

        Add(ToolNames.DeleteContact,
            "Delete a saved contact. Use a contactId from a unique find_contact match or from select_contact. The customer confirms in the app; past transfers stay in history.",
            ToolSchemas.DeleteContact(), (input, _) =>
            {
                var a = Args.Parse(input);
                if (context.Current is not { } ctx || !Confirmed(a.Str("contactId"))) return Task.FromResult(Envelope.Failure(ErrorCodes.ContactNotResolved, NotResolved));
                var change = bank.DeleteContact(a.Str("contactId")!);
                if (!change.Ok || change.Contact is not { } contact)
                    return Task.FromResult(Envelope.Failure(change.ErrorCode ?? ErrorCodes.NotFound, change.Message ?? ChangeFailed));
                ledger.Remove(ctx.ConversationId, a.Str("contactId")!);
                return Task.FromResult(Envelope.Success(new { deleted = true, name = contact.Name, historyKept = true }));
            }, ToolKind.General, "DataMutation", true, ToolReversibilityKind.IrreversibleExternal);

        Read(ToolNames.GetAccountSummary, "Get the account holder, bank, masked account number, balance and today's transfer limit.",
            ToolSchemas.Empty(), _ => reads.GetAccountSummary());
        Read(ToolNames.GetReceiveDetails,
            "Get the customer's masked account number. Full bank details and the QR code are on the Receive money page.",
            ToolSchemas.Empty(), _ => reads.GetReceiveDetails(), ToolKind.General);

        return tools.ToDictionary(t => t.Declaration.Name);
    }

    /// <summary>Each word must start a word of the name: "sar je" matches "Sarah Jenkins".</summary>
    private static bool MatchesAllWords(string name, string[] words)
    {
        var parts = System.Text.RegularExpressions.Regex.Split(name, @"[^\p{L}\p{N}]+");
        return words.All(w => parts.Any(p => p.StartsWith(w, StringComparison.OrdinalIgnoreCase)));
    }
}
