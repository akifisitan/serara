using System.Globalization;
using Hex1b.Input;
using Serara.Core.Authentication;
using Serara.Tui;

namespace Serara.Module.WinServer.Console;

internal sealed class CredentialWorkflow
{
    private readonly UiContext _ui;
    private readonly Lock _gate = new();
    private string _lastUsername = "";
    private string? _retryReason;

    public CredentialWorkflow(UiContext ui)
    {
        _ui = ui;
    }

    internal void Retry(string reason)
    {
        lock (_gate)
        {
            _retryReason = reason;
        }
    }

    internal void Reset()
    {
        lock (_gate)
        {
            _lastUsername = "";
            _retryReason = null;
        }
    }

    public async Task<BasicAuthCredential> Run(CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<BasicAuthCredential>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        string? retry;
        string initialUsername;
        lock (_gate)
        {
            retry = _retryReason;
            _retryReason = null;
            initialUsername = retry is null ? "" : _lastUsername;
        }
        var name = new TextBoxState(initialUsername);
        var password = new MaskedPassword();
        var error = retry ?? "";
        var ctx = new RootContext();

        void Cancel()
        {
            password.Clear();
            completion.TrySetCanceled(cancellationToken);
        }
        void Submit()
        {
            if (string.IsNullOrWhiteSpace(name.Text) || password.Value.Length == 0)
            {
                error = "Username and password are required.";
                _ui.FocusContent(TextInput(string.IsNullOrWhiteSpace(name.Text) ? 0 : 1));
                return;
            }
            lock (_gate)
            {
                _lastUsername = name.Text;
            }
            completion.TrySetResult(new(name.Text, password.Value));
            password.Clear();
            _ui.CloseModal();
        }
        Hex1bWidget Render()
        {
            return ctx.VStack(v =>
                [
                    v.Text("Authentication required"),
                    v.Text("Username"),
                    v.TextBox()
                        .State(name)
                        .OnSubmit(e => e.Context.FocusNext())
                        .WithEditing(name, _ui.Notify),
                    v.Text("Password"),
                    v.TextBox()
                        .State(password.Mask)
                        .InputBindings(password.BindTyping)
                        .OnTextChanged(e => password.Delete(e.OldText.Length - e.NewText.Length))
                        .OnPaste(async e =>
                        {
                            var text = await e
                                .Paste.ReadToEndAsync(ct: cancellationToken)
                                .ConfigureAwait(false);
                            _ui.Post(() =>
                            {
                                if (
                                    !completion.Task.IsCompleted
                                    && !cancellationToken.IsCancellationRequested
                                )
                                {
                                    password.Insert(text);
                                }
                            });
                        })
                        .OnSubmit(_ => Submit()),
                    v.Text(error),
                    v.HStack(h =>
                        [
                            h.Button("Authenticate").OnClick(_ => Submit()),
                            h.Button("Cancel")
                                .OnClick(_ =>
                                {
                                    Cancel();
                                    _ui.CloseModal();
                                }),
                        ]
                    ),
                ]
            );
        }
        var initialFocus = TextInput(retry is null ? 0 : 1);
        _ui.Post(() => _ui.RequestCredentials(Render, Cancel, initialFocus, cancellationToken));
        return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Func<Hex1bNode, bool> TextInput(int index) =>
        node =>
            node is TextBoxNode
            && node.Parent?.GetChildren().OfType<TextBoxNode>().ElementAtOrDefault(index) == node;
}

internal sealed class MaskedPassword
{
    public TextBoxState Mask { get; } = new();
    public string Value { get; private set; } = "";

    public void BindTyping(InputBindingsBuilder bindings)
    {
        // The textbox's default character binding would insert the raw password.
        var keys = bindings.Bindings.ToArray();
        var mouse = bindings.MouseBindings.ToArray();
        var drag = bindings.DragBindings.ToArray();
        bindings.RemoveAll();
        foreach (var binding in keys)
        {
            bindings.Add(binding);
        }
        foreach (var binding in mouse)
        {
            bindings.Add(binding);
        }
        foreach (var binding in drag)
        {
            bindings.Add(binding);
        }
        bindings.Remove(TextBoxWidget.DeleteBackward);
        bindings.Remove(TextBoxWidget.DeleteWordBackward);
        bindings.Ctrl().Key(Hex1bKey.Backspace).Action(DeleteWordBackward);
        bindings.Add(new CharacterBinding(text => text == "\b", _ => DeleteWordBackward()));
        bindings.Add(new CharacterBinding(text => text == "\u007f", _ => DeleteBackward()));
        bindings
            .AnyCharacter()
            .Action(text =>
            {
                if (!text.Any(char.IsControl))
                {
                    Insert(text);
                }
            });
    }

    private void DeleteBackward()
    {
        if (Mask.HasSelection || Mask.CursorPosition > 0)
        {
            var start = Mask.HasSelection ? Mask.SelectionStart : Mask.CursorPosition - 1;
            Replace(start, Mask.SelectionEnd, "");
        }
    }

    public void DeleteWordBackward()
    {
        if (Mask.HasSelection)
        {
            Replace(Mask.SelectionStart, Mask.SelectionEnd, "");
            return;
        }
        if (Mask.CursorPosition <= 0)
        {
            return;
        }
        var offsets = StringInfo.ParseCombiningCharacters(Value);
        var index = Math.Min(Mask.CursorPosition, offsets.Length);
        bool IsWhitespace(int elementIndex) => char.IsWhiteSpace(Value, offsets[elementIndex]);
        bool IsWord(int elementIndex) =>
            char.IsLetterOrDigit(Value, offsets[elementIndex])
            || Value[offsets[elementIndex]] == '_';
        while (index > 0 && IsWhitespace(index - 1))
        {
            index--;
        }
        if (index > 0)
        {
            var word = IsWord(index - 1);
            while (index > 0 && !IsWhitespace(index - 1) && IsWord(index - 1) == word)
            {
                index--;
            }
        }
        Replace(index, Mask.CursorPosition, "");
    }

    public void Insert(string text)
    {
        if (text.Length == 0)
        {
            return;
        }
        Replace(Mask.SelectionStart, Mask.SelectionEnd, text);
    }

    public void Delete(int count)
    {
        if (count > 0)
        {
            var start = Mask.CursorPosition;
            Replace(start, start + count, "");
        }
    }

    public void Clear()
    {
        Value = "";
        Mask.Text = "";
        Mask.ClearSelection();
    }

    private void Replace(int start, int end, string text)
    {
        var offsets = StringInfo.ParseCombiningCharacters(Value);
        var first = start == offsets.Length ? Value.Length : offsets[start];
        var last = end == offsets.Length ? Value.Length : offsets[end];
        Value = string.Concat(Value.AsSpan(0, first), text, Value.AsSpan(last));

        offsets = StringInfo.ParseCombiningCharacters(Value);
        var cursor = Array.BinarySearch(offsets, first + text.Length);
        Mask.Text = new string('•', offsets.Length);
        Mask.CursorPosition = cursor >= 0 ? cursor : ~cursor;
        Mask.ClearSelection();
    }
}
