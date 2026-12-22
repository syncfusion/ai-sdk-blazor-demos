using Syncfusion.Blazor.InteractiveChat;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// The assistant message of one turn, built in the order things happen: text streams into the last text block, a tool card
/// (review, result) is a block of its own, and the next text starts a new block after it. Every change is one call to
/// <see cref="Changed"/>, so the AssistView always receives the whole message once, in order, never a block twice.
/// </summary>
public sealed class AssistResponse
{
    private readonly List<IResponseBlock> blocks = [];
    private TextBlock? streaming;

    // "Worked for" blocks join when the turn ends: in a live turn over a slow link the AssistView drops the cards that follow one.
    public IReadOnlyList<IResponseBlock> Blocks => Finished ? blocks : blocks.Where(x => x is not ThinkingBlock).ToList();

    public bool Finished { get; set; }

    /// <summary>Raised after each change; the host awaits it so updates reach the AssistView one at a time.</summary>
    public Func<AssistResponse, Task>? Changed { get; set; }

    public string Text => string.Concat(blocks.OfType<TextBlock>().Select(b => b.Content));

    public bool IsEmpty => Blocks.Count == 0;

    public Task AppendTextAsync(string text)
    {
        if (text.Length == 0) return Task.CompletedTask;
        if (blocks.Count > 0 && ReferenceEquals(blocks[^1], streaming)) streaming!.Content += text;
        else
        {
            streaming = new TextBlock { BlockType = BlockType.Text, Content = text };
            blocks.Add(streaming);
        }
        return NotifyAsync();
    }

    /// <summary>Text that stands apart from the streamed answer (a notice, an error): always its own block.</summary>
    public Task AddNoticeAsync(string text)
    {
        blocks.Add(new TextBlock { BlockType = BlockType.Text, Content = text });
        return NotifyAsync();
    }

    public Task AddToolAsync(string toolName, object props)
    {
        blocks.Add(new ToolBlock { BlockType = BlockType.Tool, ToolName = toolName, Props = props });
        return NotifyAsync();
    }

    /// <summary>The "Worked for" block of one agent: the caller adds a stage per tool call, then calls <see cref="NotifyAsync"/>.</summary>
    public ThinkingBlock AddActivity()
    {
        var block = new ThinkingBlock
        {
            BlockType = BlockType.Thinking, ID = $"activity-{blocks.Count}", Title = "Working…", IsActive = true,
            Collapsible = true, Collapsed = true, Stages = []
        };
        blocks.Add(block);
        return block;
    }

    public Task NotifyAsync() => Changed?.Invoke(this) ?? Task.CompletedTask;
}
