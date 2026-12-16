using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services;

public sealed record ApiEntry(string Name, string Package, string Kind, string Description, string Url);

/// <summary>
/// .NET AI SDK APIs a sample may use. As in the TypeScript browser, a sample's API tab lists the entries found in that
/// sample's own source, so the list follows the code. Entries hold names and links only.
/// </summary>
public static class ApiCatalog
{
    private const string Reference = "https://sf-ai-sdk-ug-docs.pages.dev/dotnet/api";

    private sealed record Rule(Regex Match, ApiEntry Entry);

    private static Rule R(string pattern, string name, string package, string kind, string description) =>
        new(new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled), new(name, package, kind, description, $"{Reference}/{package}/{name}/"));

    private static readonly Rule[] Rules =
    [
        R(@"new SfRunner\(", "SfRunner", "Syncfusion.AI.Core", "Class", "Runs one agent turn: calls the model, runs tools, pauses for approval and records every step."),
        R(@"\.RunStreamingAsync\(", "RunStreamingAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Starts a run and yields RunUpdate events (text delta, tool call, approval requested, run completed)."),
        R(@"\.RunAsync\(", "RunAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Runs a prompt to completion and returns the RunRecord."),
        R(@"\.Stream\(", "Stream", "Syncfusion.AI.Core", "Method (SfRunner)", "Starts a run and returns a RunStreamResult: the updates, the text, the partial output and the final result of one run."),
        R(@"\bRunStreamResult\b|\.FullStream\b", "RunStreamResult", "Syncfusion.AI.Core", "Class", "The views of one streaming run: updates, typed events, text, partial output and the final result."),
        R(@"\.ResumeStreamingAsync\(", "ResumeStreamingAsync", "Syncfusion.AI.Core", "Method (SfRunner)", "Continues a paused run after an approval decision."),
        R(@"\.ResumeStream\(", "ResumeStream", "Syncfusion.AI.Core", "Method (SfRunner)", "Continues a paused run from a ResumeRequest and returns a RunStreamResult."),
        R(@"\bResumeRequest\b", "ResumeRequest", "Syncfusion.AI.Core", "Type", "The decision on a paused tool call: approved or denied, who decided and an edited input."),
        R(@"\bnew RunOptions\b", "RunOptions", "Syncfusion.AI.Core", "Type", "Per-run settings: run id, thread, schema, tools and call settings. Set with an object initializer."),
        R(@"\bOutput\.(Object|Array|Json|Choice|Text)\b|\bnew OutputSchema\b", "OutputSchema", "Syncfusion.AI.Core", "Type", "The shape a run must answer in. The runner validates it and repairs it once."),
        R(@"\b(PartialOutput|Element)Event\b", "PartialOutputEvent", "Syncfusion.AI.Contract", "Type", "A snapshot of the structured answer so far, or one finished array item."),
        R(@"\bRunnerTool\b", "RunnerTool", "Syncfusion.AI.Contract", "Type", "Declares a tool the model may call, with its schema, scopes and approval rule."),
        R(@"\bRunUpdate\b", "RunUpdate", "Syncfusion.AI.Contract", "Type", "One event of a streamed run."),
        R(@"\bRunRecord\b", "RunRecord", "Syncfusion.AI.Contract", "Type", "The finished record of a run: status, steps, usage and spans."),
        R(@"\bRunSpan\b", "RunSpan", "Syncfusion.AI.Contract", "Type", "One timed step of a run."),
        R(@"\bModelCallSettings\b", "ModelCallSettings", "Syncfusion.AI.Contract", "Type", "Temperature and output-token settings applied to each model request."),
        R(@"\bModelTurn\b", "ModelTurn", "Syncfusion.AI.Contract", "Type", "One answer of a model: text and tool calls."),
        R(@"\bModelChunk\b", "ModelChunk", "Syncfusion.AI.Contract", "Type", "One streamed piece of a model answer."),
        R(@"\bSfGuardrails\b", "SfGuardrails", "Syncfusion.AI.Governance", "Class", "Inspects input and output: masks sensitive values and blocks prompt injection."),
        R(@"\bSfToolAuthorization\b", "SfToolAuthorization", "Syncfusion.AI.Governance", "Class", "Decides, per tool call, whether the caller's tenant and scopes allow it."),
        R(@"\bComplianceAuditInMemorySink\b", "ComplianceAuditInMemorySink", "Syncfusion.AI.Governance", "Class", "Keeps a hash-chained audit record of tool decisions."),
        R(@"\bModelRetryOptions\b", "ModelRetryOptions", "Syncfusion.AI.Contract", "Type", "How often a failed model call is retried."),
        R(@"\bIAIProvider\b", "IAIProvider", "Syncfusion.AI.Contract", "Interface", "A model the runner can call: one provider class, or your own implementation."),
        R(@"\bnew OpenAIProvider\b", "OpenAIProvider", "Syncfusion.AI.Providers", "Class", "Talks to OpenAI, or any server that speaks its chat-completions format. Settings are init properties."),
        R(@"\bnew AzureOpenAIProvider\b", "AzureOpenAIProvider", "Syncfusion.AI.Providers", "Class", "Talks to Azure OpenAI. Settings are init properties."),
        R(@"\bnew AnthropicProvider\b", "AnthropicProvider", "Syncfusion.AI.Providers", "Class", "Talks to Anthropic. Settings are init properties."),
        R(@"\bnew GeminiProvider\b", "GeminiProvider", "Syncfusion.AI.Providers", "Class", "Talks to Google Gemini. Settings are init properties."),
        R(@"\bnew BedrockProvider\b", "BedrockProvider", "Syncfusion.AI.Providers", "Class", "Talks to Amazon Bedrock. Settings are init properties."),
        R(@"\bnew OllamaProvider\b", "OllamaProvider", "Syncfusion.AI.Providers", "Class", "Talks to an Ollama server. Settings are init properties."),
        R(@"\bnew DelegateProvider\b", "DelegateProvider", "Syncfusion.AI.Core", "Class", "A provider made from two functions, for simulated or wrapped models.")
    ];

    /// <summary>The entries whose pattern appears in <paramref name="source"/>.</summary>
    public static IReadOnlyList<ApiEntry> ForSource(string source) =>
        Rules.Where(r => r.Match.IsMatch(source)).Select(r => r.Entry).ToList();

    public static IReadOnlyList<ApiEntry> ForSample(IEnumerable<SourceFile> files) =>
        ForSource(string.Join("\n", files.Select(f => f.Content)));
}
