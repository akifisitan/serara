using System.Diagnostics;
using System.Runtime.InteropServices;
using Hex1b;
using Hex1b.Automation;
using Hex1b.Input;

namespace Serara.Verification;

internal sealed class TerminalSession : IAsyncDisposable
{
    private readonly Hex1bTerminal _terminal;
    private readonly HeadlessPresentationAdapter _presentation;
    private readonly Hex1bTerminalAutomator _keys;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<int> _run;
    private readonly Task _sample;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();

    public List<Frame> Frames { get; } = [];
    public long Milliseconds => _elapsed.ElapsedMilliseconds;

    public TerminalSession(
        Fixture fixture,
        string evidenceDirectory,
        int width = 160,
        int height = 45,
        bool shell = false,
        string term = "xterm-256color",
        bool directoryContract = false
    )
    {
        var profile = Directory.CreateDirectory(Path.Combine(fixture.DirectoryPath, "profile"));
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["TEMP"] = profile.FullName,
            ["TMP"] = profile.FullName,
            ["USERPROFILE"] = profile.FullName,
            ["APPDATA"] = profile.FullName,
            ["LOCALAPPDATA"] = profile.FullName,
            ["TERM"] = term,
        };
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnet))
        {
            environment["DOTNET_ROOT"] = dotnet;
        }
        if (shell)
        {
            var executableName = Path.GetFileName(fixture.Executable);
            if (executableName.Contains('%'))
            {
                throw new ArgumentException(
                    "The executable filename must avoid percent signs when launched through cmd.exe."
                );
            }
            File.WriteAllText(
                Path.Combine(fixture.DirectoryPath, "verify-shell.cmd"),
                "@echo off\r\necho SERARA-SHELL-BEFORE\r\nset /p start=Launch Serara: \r\n"
                    + $"\"app\\{executableName}\"\r\n"
                    + "echo SERARA-SHELL-READY-%ERRORLEVEL%\r\n"
                    + "set /p probe=Probe: \r\necho SERARA-SHELL-REPLY-%probe%\r\nexit /b 0\r\n"
            );
        }

        var contract = Path.Combine(
            Path.GetDirectoryName(fixture.Executable)!,
            "Serara.Verification.dll"
        );
        if (directoryContract)
        {
            File.Copy(typeof(DirectoryLoadHost).Assembly.Location, contract);
        }
        _presentation = new HeadlessPresentationAdapter(width, height);
        _terminal = Hex1bTerminal
            .CreateBuilder()
            .WithPtyProcess(options =>
            {
                options.FileName = shell
                    ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
                    : fixture.Executable;
                if (shell)
                {
                    options.Arguments = ["/d", "/q", "/c", "verify-shell.cmd"];
                }
                if (directoryContract)
                {
                    options.FileName = Path.GetFullPath(
                        Path.Combine(
                            RuntimeEnvironment.GetRuntimeDirectory(),
                            "..",
                            "..",
                            "..",
                            "dotnet.exe"
                        )
                    );
                    options.Arguments =
                    [
                        "exec",
                        "--runtimeconfig",
                        Path.ChangeExtension(fixture.Executable, ".runtimeconfig.json"),
                        "--depsfile",
                        Path.ChangeExtension(fixture.Executable, ".deps.json"),
                        contract,
                        "directory-contract-host",
                    ];
                }
                options.WorkingDirectory = fixture.DirectoryPath;
                options.InheritEnvironment = false;
                options.Environment = environment;
            })
            .WithPresentation(_presentation)
            .WithDimensions(width, height)
            .WithAsciinemaRecording(
                Path.Combine(evidenceDirectory, "terminal.cast"),
                new AsciinemaRecorderOptions { CaptureInput = false, CaptureEnvironment = false }
            )
            .Build();
        _keys = new Hex1bTerminalAutomator(_terminal, TimeSpan.FromSeconds(10));
        _run = _terminal.RunAsync(_stop.Token);
        _sample = Sample();
    }

    public Task Key(Hex1bKey key, Hex1bModifiers modifiers = Hex1bModifiers.None) =>
        _keys.KeyAsync(key, modifiers, _stop.Token);

    // Plain Backspace is DEL (0x7F); Ctrl+Backspace is BS (0x08).
    public Task Backspaces(int count) =>
        _terminal.SendInputAsync(
            System.Text.Encoding.ASCII.GetBytes(new string('\u007f', count)),
            _stop.Token
        );

    public Task CtrlBackspaces(int count) =>
        _terminal.SendInputAsync(
            System.Text.Encoding.ASCII.GetBytes(new string('\b', count)),
            _stop.Token
        );

    public Task Type(string text) => _keys.TypeAsync(text, _stop.Token);

    public Task Click(int column, int row) =>
        _keys.ClickAtAsync(column, row, MouseButton.Left, _stop.Token);

    public Task Paste(string text) =>
        _terminal.SendInputAsync(
            System.Text.Encoding.UTF8.GetBytes($"\u001b[200~{text}\u001b[201~"),
            _stop.Token
        );

    public void Resize(int width, int height) => _presentation.TriggerResize(width, height);

    public Hex1bTerminalSnapshot Snapshot() => _terminal.CreateSnapshot();

    public async Task<Frame> WaitFor(
        string expected,
        Func<string, bool> matches,
        TimeSpan? timeout = null
    )
    {
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        try
        {
            do
            {
                var frame = Capture();
                if (matches(frame.Text))
                {
                    return frame;
                }
                if (_run.IsCompleted)
                {
                    var code = await _run;
                    throw new InvalidOperationException(
                        $"Process exited ({code}) while waiting for {expected}."
                    );
                }
            } while (await timer.WaitForNextTickAsync(deadline.Token));
            throw new TimeoutException($"Timed out waiting for {expected}.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out waiting for {expected}.");
        }
    }

    public Task<Frame> WaitForText(string text) =>
        WaitFor(text, screen => screen.Contains(text, StringComparison.Ordinal));

    public async Task<int> WaitForExit()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            return await _run.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException(
                "Timed out waiting for Serara to exit and drain terminal output."
            );
        }
    }

    public Frame Capture()
    {
        using var snapshot = Snapshot();
        return new Frame(Milliseconds, snapshot.Width, snapshot.Height, snapshot.GetScreenText());
    }

    private async Task Sample()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        Frame? previous = null;
        try
        {
            do
            {
                var frame = Capture();
                if (
                    previous is null
                    || (previous.Width, previous.Height, previous.Text)
                        != (frame.Width, frame.Height, frame.Text)
                )
                {
                    Frames.Add(frame);
                    previous = frame;
                }
            } while (!_run.IsCompleted && await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _stop.CancelAsync();
            await _sample;
        }
        finally
        {
            try
            {
                await _terminal.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                _stop.Dispose();
            }
        }
    }
}
