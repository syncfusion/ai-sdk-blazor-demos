using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services;

public sealed record ApiEntry(string Name, string Package, string Kind, string Description, string Url);

/// <summary>
/// .NET AI SDK APIs a sample may use. As in the TypeScript browser, a sample's API tab lists the entries found in that
/// sample's own source, so the list follows the code. Entries hold names and links only.
/// </summary>
public static class ApiCatalog
{
    // The DocFX reference has one page per type, named <Namespace>.<Type>.html; members have no page, so a method links to its class page at the member anchor.
    private const string Reference = "https://help.syncfusion.com/cr/aisdk";

    private sealed record Rule(Regex Match, ApiEntry Entry);

    private static Rule R(string pattern, string name, string package, string kind, string description, string? owner = null, string? anchor = null) =>
        new(new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled),
            new(name, package, kind, description, $"{Reference}/{package}.{owner ?? name}.html{(anchor is null ? "" : "#" + anchor)}"));

    private const string RunnerAnchor = "Syncfusion_AI_Core_SfRunner_";
    private const string Opts = "_Syncfusion_AI_Core_RunOptions_System_Threading_CancellationToken_";

    private static readonly Rule[] Rules =
    [
        R(@"new SfRunner\(", "SfRunner", "Syncfusion.AI.Core", "Class", "Runs one agent turn: calls the model, runs tools, pauses for approval and records every step."),
        R(@"\.RunStreamingAsync\(", "RunStreamingAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Starts a run and yields RunUpdate events (text delta, tool call, approval requested, run completed).", "SfRunner", RunnerAnchor + "RunStreamingAsync_System_String" + Opts),
        R(@"\.RunAsync\(", "RunAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Runs a prompt to completion and returns the RunRecord.", "SfRunner", RunnerAnchor + "RunAsync_System_String" + Opts),
        R(@"\.Stream\(", "Stream", "Syncfusion.AI.Core", "Method (SfRunner)", "Starts a run and returns a RunStreamResult: the updates, the text, the partial output and the final result of one run.", "SfRunner", RunnerAnchor + "Stream_System_String" + Opts),
        R(@"\bRunStreamResult\b|\.FullStream\b", "RunStreamResult", "Syncfusion.AI.Core", "Class", "What SfRunner.Stream returns: the updates, the text, the elements, the partial output and the final result of one shared run. The run starts on the first read."),
        R(@"\.ResumeStreamingAsync\(", "ResumeStreamingAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Continues a paused run after an approval decision.", "SfRunner", RunnerAnchor + "ResumeStreamingAsync_System_String_System_String_Syncfusion_AI_Contract_ApprovalDecision" + Opts),
        R(@"\.ResumeStream\(", "ResumeStream", "Syncfusion.AI.Core", "Method (SfRunner)", "Continues a paused run from a ResumeRequest and returns a RunStreamResult.", "SfRunner", RunnerAnchor + "ResumeStream_Syncfusion_AI_Core_ResumeRequest" + Opts),
        R(@"\bResumeRequest\b", "ResumeRequest", "Syncfusion.AI.Core", "Type", "The decision on one tool call of a paused run, for ResumeAsync and ResumeStream."),
        R(@"\bnew RunOptions\b", "RunOptions", "Syncfusion.AI.Core", "Type", "Per-run options for SfRunner: run id, thread, output schema, tools and call settings. Set with an object initializer."),
        R(@"\bOutput\.(Object|Array|Json|Choice|Text)\b|\bnew OutputSchema\b", "OutputSchema", "Syncfusion.AI.Core", "Type", "What a run's final answer must be. Build one with Output."),
        R(@"\b(PartialOutput|Element)Event\b", "PartialOutputEvent", "Syncfusion.AI.Contract", "Type", "A snapshot of the structured answer so far, or one finished array item."),
        R(@"\bRunnerTool\b", "RunnerTool", "Syncfusion.AI.Contract", "Type", "A tool as the runner holds it: the declaration the model sees and the function that runs a call."),
        R(@"\bRunUpdate\b", "RunUpdate", "Syncfusion.AI.Contract", "Type", "One streamed event from a run."),
        R(@"\bRunRecord\b", "RunRecord", "Syncfusion.AI.Contract", "Type", "The complete record of one agent run: messages, trace, approvals and outcome."),
        R(@"\bRunSpan\b", "RunSpan", "Syncfusion.AI.Contract", "Type", "One timed step in a run, such as a model call or a tool call."),
        R(@"\bModelCallSettings\b", "ModelCallSettings", "Syncfusion.AI.Contract", "Type", "Per-call model settings shared by the runner, a run and a model call."),
        R(@"\bModelTurn\b", "ModelTurn", "Syncfusion.AI.Contract", "Type", "One model response: tool calls, text, token counts and diagnostic details."),
        R(@"\bModelChunk\b", "ModelChunk", "Syncfusion.AI.Contract", "Type", "One streamed piece of a model answer."),
        R(@"\bSfGuardrails\b", "SfGuardrails", "Syncfusion.AI.Governance", "Class", "The default guardrails pipeline: checks prompts, untrusted data and model answers, and masks personal data."),
        R(@"\bSfToolAuthorization\b", "SfToolAuthorization", "Syncfusion.AI.Governance", "Class", "Two-phase tool authorization: decides, per tool call, whether it is approved, denied or needs user approval."),
        R(@"\bComplianceAuditInMemorySink\b", "ComplianceAuditInMemorySink", "Syncfusion.AI.Governance", "Class", "An append-only, per-tenant, hash-chained compliance audit sink."),
        R(@"\bModelRetryOptions\b", "ModelRetryOptions", "Syncfusion.AI.Core", "Type", "How the runner retries a model call that fails with a rate-limit, server or timeout error, before it fails over to the next provider."),
        R(@"\bIAIProvider\b", "IAIProvider", "Syncfusion.AI.Contract", "Interface", "A model provider the runner can call: one of the built-in provider classes, or your own implementation."),
        R(@"\bnew OpenAIProvider\b", "OpenAIProvider", "Syncfusion.AI.Providers", "Class", "The OpenAI chat-completions provider (it also fits servers that speak that format). Name and ModelId are required."),
        R(@"\bnew AzureOpenAIProvider\b", "AzureOpenAIProvider", "Syncfusion.AI.Providers", "Class", "The Azure OpenAI provider. Name, Endpoint and DeploymentName are required."),
        R(@"\bnew AnthropicProvider\b", "AnthropicProvider", "Syncfusion.AI.Providers", "Class", "Talks to Anthropic. Settings are init properties."),
        R(@"\bnew GeminiProvider\b", "GeminiProvider", "Syncfusion.AI.Providers", "Class", "Talks to Google Gemini. Settings are init properties."),
        R(@"\bnew BedrockProvider\b", "BedrockProvider", "Syncfusion.AI.Providers", "Class", "Talks to Amazon Bedrock. Settings are init properties."),
        R(@"\bnew OllamaProvider\b", "OllamaProvider", "Syncfusion.AI.Providers", "Class", "Talks to an Ollama server. Settings are init properties."),
        R(@"\bnew DelegateProvider\b", "DelegateProvider", "Syncfusion.AI.Core", "Class", "A provider built from functions, for tests, scripted models and examples. It is not a network provider.")
    ];

    /// <summary>The entries whose pattern appears in <paramref name="source"/>.</summary>
    public static IReadOnlyList<ApiEntry> ForSource(string source) =>
        Rules.Where(r => r.Match.IsMatch(source)).Select(r => r.Entry).ToList();

    public static IReadOnlyList<ApiEntry> ForSample(IEnumerable<SourceFile> files) =>
        ForSource(string.Join("\n", files.Select(f => f.Content)));
}
