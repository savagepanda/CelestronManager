using CelestronManager.Core.Phone;

namespace CelestronManager.Core.Session;

/// <summary>
/// Asks in the browser: questions and messages wait in <see cref="Pending"/> (sent to the pages with
/// the state) until a page answers. A question nobody answers within <see cref="QuestionTimeout"/>
/// gets the safe answer, no; a message goes away after <see cref="MessageTimeout"/>.
/// </summary>
public sealed class WebPrompt : IUserPrompt
{
    private readonly Lock _gate = new();
    private readonly List<(PhonePrompt Prompt, TaskCompletionSource<bool> Answer)> _pending = [];
    private int _nextId;

    public TimeSpan QuestionTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan MessageTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Most messages kept waiting; older ones are dropped first.</summary>
    public int MaxPending { get; init; } = 10;

    /// <summary>Raised (on any thread) when a prompt is added or answered.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<PhonePrompt> Pending
    {
        get { lock (_gate) return _pending.Select(p => p.Prompt).ToList(); }
    }

    public Task<bool> ConfirmAsync(string title, string message, PromptStyle style) => Add(title, message, style, question: true, QuestionTimeout);

    public void Notify(string title, string message, PromptStyle style) => _ = Add(title, message, style, question: false, MessageTimeout);

    /// <summary>Answers a prompt; false when there is no such prompt (already answered, or timed out).</summary>
    public bool Answer(int id, bool yes)
    {
        TaskCompletionSource<bool>? answer;
        lock (_gate)
        {
            int i = _pending.FindIndex(p => p.Prompt.Id == id);
            if (i < 0) return false;
            answer = _pending[i].Answer;
            _pending.RemoveAt(i);
        }
        answer.TrySetResult(yes);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private Task<bool> Add(string title, string message, PromptStyle style, bool question, TimeSpan timeout)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        List<TaskCompletionSource<bool>> dropped = [];
        lock (_gate)
        {
            id = ++_nextId;
            _pending.Add((new PhonePrompt(id, title, message, style.ToString().ToLowerInvariant(), question), answer));
            while (_pending.Count > MaxPending)
            {
                dropped.Add(_pending[0].Answer);
                _pending.RemoveAt(0);
            }
        }
        foreach (var d in dropped) d.TrySetResult(false);
        Changed?.Invoke(this, EventArgs.Empty);
        _ = Task.Delay(timeout).ContinueWith(_ => Answer(id, false), TaskScheduler.Default);
        return answer.Task;
    }
}
