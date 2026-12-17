namespace Blazor.SampleBrowser.Services;

public sealed record SourceFile(string Path, string Content);

/// <summary>Where the Code tab gets its files: read from disk by the server app, fetched from the host by the WebAssembly app.</summary>
public interface ISourceFileStore
{
    Task<IReadOnlyList<SourceFile>> LoadAsync(string sampleId, CancellationToken cancellationToken = default);
}

public sealed class DiskSourceFileStore : ISourceFileStore
{
    public Task<IReadOnlyList<SourceFile>> LoadAsync(string sampleId, CancellationToken cancellationToken = default) =>
        Task.FromResult(SourceFiles.Load(sampleId));
}

/// <summary>
/// The real Blazor source shown in a sample's Code tab. Only the listed files are served (copied next to the app at
/// build time under <c>SourceView/</c>); they hold code, never configuration values or keys.
/// </summary>
public static class SourceFiles
{
    private static readonly string[] Shared = ["Components/Layout/ProviderDialog.razor", "Services/ProviderSession.cs", "Services/ModelOptions.cs"];

    private static readonly Dictionary<string, string[]> BySample = new()
    {
        ["ai-workflow"] =
        [
            "Components/Samples/WorkflowAssistant.razor", "Components/Samples/BankingApp.razor", "Components/Samples/ReviewCard.razor",
            "Components/Samples/ResultCard.razor", "Components/Samples/ExecutionSummary.razor", "Components/Samples/RunTimeline.razor",
            "Components/Samples/WorkflowOptions.razor", "Components/Layout/AiAssistHost.razor", "Services/AssistResponse.cs",
            "Services/AiWorkflow/WorkflowOrchestrator.cs", "Services/AiWorkflow/WorkflowRunner.cs", "Services/AiWorkflow/WorkflowRunState.cs",
            "Services/AiWorkflow/WorkflowHost.cs", "Services/AiWorkflow/WorkflowAgents.cs", "Services/AiWorkflow/WorkflowGovernance.cs",
            "Services/AiWorkflow/BankingTools.cs", "Services/AiWorkflow/TransactionTools.cs", "Services/AiWorkflow/Bank.cs", .. Shared
        ],
        ["generation"] = ["Components/Samples/GenerationDemo.razor", "Services/GenerationService.cs", .. Shared],
        ["tools-approval"] =
        [
            "Components/Samples/ToolsApprovalDemo.razor", "Services/ToolsApproval/ToolsApprovalService.cs",
            "Services/ToolsApproval/ToolsCatalog.cs", "Services/ToolsApproval/ToolsData.cs", .. Shared
        ],
        ["structured-output"] =
        [
            "Components/Samples/StructuredDemo.razor", "Components/Samples/StructuredResultCard.razor", "Components/Samples/StructuredOptions.razor",
            "Services/StructuredOutput/StructuredService.cs", "Services/StructuredOutput/StructuredModel.cs", .. Shared
        ],
        ["diagnostics"] =
        [
            "Components/Samples/DiagnosticsDemo.razor", "Components/Samples/DiagMetrics.razor", "Components/Samples/DiagEval.razor",
            "Components/Samples/DiagTrace.razor", "Components/Samples/DiagSummary.razor", "Components/Samples/DiagnosticsOptions.razor",
            "Components/Layout/AiAssistHost.razor", "Services/Diagnostics/DiagnosticsRunService.cs", "Services/Diagnostics/DiagnosticsEval.cs",
            "Services/ObsCost.cs", .. Shared
        ],
        ["models-fallback"] =
        [
            "Components/Samples/FallbackDemo.razor", "Components/Samples/FallbackOptions.razor",
            "Services/ModelsFallback/FallbackRunService.cs", "Services/ModelsFallback/FallbackPolicy.cs", .. Shared
        ]
    };

    /// <summary>Paths listed for a sample; samples not migrated yet list only the shared files.</summary>
    public static IReadOnlyList<string> Paths(string sampleId) => BySample.TryGetValue(sampleId, out var p) ? p : Shared;

    public static IReadOnlyList<SourceFile> Load(string sampleId, string? root = null)
    {
        root ??= Path.Combine(AppContext.BaseDirectory, "SourceView");
        var files = new List<SourceFile>();
        foreach (var path in Paths(sampleId))
        {
            var full = Path.GetFullPath(Path.Combine(root, path));
            if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full)) continue;
            files.Add(new(path, File.ReadAllText(full)));
        }
        return files;
    }
}
