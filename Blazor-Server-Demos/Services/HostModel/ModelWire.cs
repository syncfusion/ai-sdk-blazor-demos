using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services.HostModel;

// The wire contract between the WebAssembly app and its host. The SDK runs in the browser; each model call is sent to the host,
// which holds the provider credentials, calls the real provider and sends the answer back as one JSON object per line.
// Both ends serialize with <see cref="JsonWireFormat.Options"/>, so enums are kebab-case and null values are left out.

/// <summary>The tool a model may call, reduced to what a provider reads. The callbacks of <see cref="ToolDeclaration"/> never leave the browser.</summary>
public sealed record WireTool(string Name, string Description, string InputSchemaJson, bool RequiresApproval, ToolKind Kind, bool? IsInputStrict);

/// <summary>One model call: the conversation, the tools and the values <see cref="ModelCallScopes"/> carried to the provider in the browser.</summary>
public sealed record WireCall(
    string Role, bool Stream, IReadOnlyList<RunMessage> Messages, IReadOnlyList<WireTool> Tools,
    string? Instructions, string? OutputSchemaJson, bool IsJson, string? OutputName, string? OutputDescription, bool IsStrict,
    ModelCallSettings? Settings,
    // RunMessage.ToolInputJson (the arguments of a call) is [JsonIgnore], so it travels beside the messages, one entry per message.
    IReadOnlyList<string?>? ToolInputs = null);

public sealed record WireError(string Code, string Message, int? StatusCode, bool IsRetryable, int? RetryAfterSeconds);

/// <summary>A line of the answer: <c>turn</c> (the whole answer), <c>chunk</c>, <c>warning</c> or <c>error</c>.</summary>
public sealed record WireLine(string T, ModelTurn? Turn = null, ModelChunk? Chunk = null, string? Warning = null, WireError? Error = null);

/// <summary>What the browser needs to describe a provider to the SDK (spans record these). No credential is part of it.</summary>
public sealed record WireProvider(string Kind, string ModelId, bool IsLocalOrOnPrem);

public sealed record WireConnection(SessionInfo Info, WireProvider Primary, WireProvider? Fallback, string? FallbackModelId, bool RejectsTemperature);

public sealed record WireCatalogEntry(string Id, string Label, bool Configured);

public sealed record WireServerProvider(string Id, string Label, string Model, string? Kind);

public sealed record WireState(IReadOnlyList<WireCatalogEntry> Catalog, IReadOnlyList<WireServerProvider> Servers, WireConnection? Connection, bool Online = false, string? OnlineModel = null);

public sealed record WireConnectResult(WireConnection? Connection, IReadOnlyList<FieldError>? Errors);
