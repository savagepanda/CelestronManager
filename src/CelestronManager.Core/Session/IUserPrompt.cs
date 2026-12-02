namespace CelestronManager.Core.Session;

public enum PromptStyle
{
    Question,
    Warning,
    Information,
}

/// <summary>
/// How the session asks the person at the screen a question or tells them something that needs
/// attention (a message box on the desktop, a dialog in the browser).
/// </summary>
public interface IUserPrompt
{
    /// <summary>Asks a yes/no question; the safe answer (no) is the default.</summary>
    Task<bool> ConfirmAsync(string title, string message, PromptStyle style);

    /// <summary>Tells the user something (no answer needed).</summary>
    void Notify(string title, string message, PromptStyle style);
}

/// <summary>A prompt that never asks: every question is answered with a fixed answer (screenshot runs, tests).</summary>
public sealed class FixedAnswerPrompt(bool answer) : IUserPrompt
{
    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmAsync(string title, string message, PromptStyle style)
    {
        Asked.Add(message);
        return Task.FromResult(answer);
    }

    public void Notify(string title, string message, PromptStyle style) => Asked.Add(message);
}
