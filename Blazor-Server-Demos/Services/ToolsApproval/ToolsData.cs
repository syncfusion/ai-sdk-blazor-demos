namespace Blazor.SampleBrowser.Services.ToolsApproval;

public sealed class Address
{
    public required string Line1 { get; set; }
    public string? Line2 { get; set; }
    public required string City { get; set; }
    public required string Region { get; set; }
    public required string Postal { get; set; }
}

public sealed class Order
{
    public required string Id { get; init; }
    public required string Tenant { get; init; }
    public required string Customer { get; init; }
    public required string Service { get; init; }
    public required string Status { get; init; }
    public required int Items { get; init; }
    public required string DeliveryDate { get; init; }
    public required Address Address { get; set; }
    public required string Hub { get; init; }
}

/// <summary>A paid order the refund tool can credit. Amounts are whole or fractional US dollars.</summary>
public sealed class BillingOrder
{
    public required string Id { get; init; }
    public required string Tenant { get; init; }
    public required string Customer { get; init; }
    public required decimal PaidUsd { get; init; }
    public decimal RefundedUsd { get; set; }
}

public sealed record Ticket(string Id, string Priority, string Owner, string Status, string Summary);

public sealed record Employee(string Id, string Name, string Department, string Manager, string Location, string[] Projects);

public sealed record Tenant(string Id, string Label);

/// <summary>
/// The sample's in-memory records, one set per browser. Tenant-scoped orders and one paid billing order; the
/// ticket and employee directories are read-only. A revisit of the sample starts from a fresh set.
/// </summary>
public sealed class ToolsData
{
    public static readonly Tenant[] Tenants = [new("acme-logistics", "Acme Logistics"), new("globex", "Globex")];

    public static readonly Ticket[] Tickets = [new("SR-4567", "Medium", "Support Team", "Waiting for Customer", "VPN drops every hour")];

    public static readonly Employee[] Employees =
        [new("E1042", "Dana Whitfield", "Finance", "Robert Smith", "London", ["Q3 Budget Review", "ERP Migration"])];

    public Dictionary<string, Order> Orders { get; } = new()
    {
        ["84920"] = new()
        {
            Id = "84920", Tenant = "acme-logistics", Customer = "Marcus Vance", Service = "Standard Ground", Status = "In transit",
            Items = 3, DeliveryDate = "Tomorrow", Hub = "SEA-04 (Pacific Hub)",
            Address = new() { Line1 = "1042 Industrial Parkway", Line2 = "Ste 400", City = "Seattle", Region = "WA", Postal = "98101" }
        },
        ["55120"] = new()
        {
            Id = "55120", Tenant = "globex", Customer = "R. Patel", Service = "Express", Status = "Packed",
            Items = 1, DeliveryDate = "Friday", Hub = "NYC-02",
            Address = new() { Line1 = "9 Mill Lane", City = "York", Region = "NY", Postal = "10001" }
        }
    };

    public Dictionary<string, BillingOrder> Billing { get; } = new()
    {
        ["ORD-88421"] = new() { Id = "ORD-88421", Tenant = "acme-logistics", Customer = "Marcus Vance", PaidUsd = 90 }
    };
}
